namespace Tabi.Core;

/// <summary>Owns the list of downloads: queue, schedule, pause/resume and persistence.</summary>
public sealed class DownloadManager : IDisposable
{
    private sealed record Job(CancellationTokenSource Cancel, Task Task);

    private readonly Store _store;
    private readonly DownloadEngine _engine;
    private readonly Lock _gate = new();
    private readonly List<DownloadItem> _items;
    private readonly Dictionary<Guid, Job> _jobs = [];
    private readonly Timer _timer;
    private bool _closing;

    public AppSettings Settings { get; }

    public DownloadManager(Store store)
    {
        _store = store;
        Settings = store.LoadSettings();
        _engine = new DownloadEngine(new RateLimiter(() => Settings.GlobalSpeedLimit));
        _items = store.LoadDownloads();
        // Anything still "Downloading" was cut off by a crash or power loss.
        foreach (var item in _items.Where(i => i.Status == DownloadStatus.Downloading))
            item.Status = DownloadStatus.Paused;
        _timer = new Timer(_ => Pump(), null, TimeSpan.Zero, TimeSpan.FromSeconds(1));
    }

    public IReadOnlyList<DownloadItem> Snapshot() { lock (_gate) return _items.ToList(); }

    public void Add(DownloadItem item, bool startNow = true)
    {
        lock (_gate)
        {
            var taken = _items.Where(i => i.Status != DownloadStatus.Completed)
                .Select(i => i.FullPath).ToHashSet(StringComparer.OrdinalIgnoreCase);
            item.FileName = FileNames.MakeUnique(item.Folder, FileNames.Sanitize(item.FileName), taken);
            item.Category = FileNames.Category(item.FileName);
            item.Status = item.StartAt > DateTime.Now ? DownloadStatus.Scheduled
                : startNow ? DownloadStatus.Queued : DownloadStatus.Paused;
            _items.Insert(0, item);
            _store.Save(item);
        }
        Pump();
    }

    public void Resume(DownloadItem item)
    {
        lock (_gate)
        {
            if (!_items.Contains(item) || item.Status is DownloadStatus.Completed or DownloadStatus.Downloading) return;
            item.Status = DownloadStatus.Queued;
            item.Error = null;
            _store.Save(item);
        }
        Pump();
    }

    public async Task PauseAsync(DownloadItem item)
    {
        Job? job;
        lock (_gate)
        {
            if (item.Status == DownloadStatus.Completed) return;
            _jobs.TryGetValue(item.Id, out job);
            if (job is null && item.Status != DownloadStatus.Failed)
            {
                item.Status = DownloadStatus.Paused;
                _store.Save(item);
            }
        }
        if (job is null) return;
        job.Cancel.Cancel();
        await job.Task;
    }

    public Task PauseAllAsync() => Task.WhenAll(Snapshot().Select(PauseAsync));

    public void ResumeAll()
    {
        foreach (var item in Snapshot().Where(i => i.Status is DownloadStatus.Paused or DownloadStatus.Failed))
            Resume(item);
    }

    /// <summary>Discards partial data (or downloads a fresh copy of a finished file).</summary>
    public async Task RestartAsync(DownloadItem item)
    {
        await PauseAsync(item);
        lock (_gate)
        {
            DeletePartial(item);
            if (item.Status == DownloadStatus.Completed)
                item.FileName = FileNames.MakeUnique(item.Folder, item.FileName, new HashSet<string>());
            item.Status = DownloadStatus.Paused;
            item.DownloadedBytes = 0;
            item.CompletedAt = null;
        }
        Resume(item);
    }

    /// <summary>Removes the entry and any partial data. Finished files are deleted only if asked.</summary>
    public async Task RemoveAsync(DownloadItem item, bool deleteFile)
    {
        await PauseAsync(item);
        lock (_gate)
        {
            _items.Remove(item);
            _store.Delete(item.Id);
            DeletePartial(item);
            if (deleteFile && item.Status == DownloadStatus.Completed) File.Delete(item.FullPath);
        }
    }

    public void SaveSettings() => _store.SaveSettings(Settings);

    private static void DeletePartial(DownloadItem item)
    {
        File.Delete(item.PartPath);
        File.Delete(item.StatePath);
        if (Directory.Exists(MediaService.TempFolder(item))) Directory.Delete(MediaService.TempFolder(item), true);
    }

    private void Pump()
    {
        lock (_gate)
        {
            if (_closing) return;
            foreach (var due in _items.Where(i => i.Status == DownloadStatus.Scheduled && !(i.StartAt > DateTime.Now)))
                due.Status = DownloadStatus.Queued;

            foreach (var item in _items.Where(i => i.Status == DownloadStatus.Queued).OrderBy(i => i.Added).ToList())
            {
                if (_jobs.Count >= Math.Max(1, Settings.MaxConcurrent)) break;
                var cancel = new CancellationTokenSource();
                item.Status = DownloadStatus.Downloading;
                _store.Save(item);
                _jobs[item.Id] = new Job(cancel, Task.Run(() => RunAsync(item, cancel.Token)));
            }
        }
    }

    private async Task RunAsync(DownloadItem item, CancellationToken ct)
    {
        var status = DownloadStatus.Completed;
        string? error = null;
        try
        {
            if (item.MediaFormat is null) await _engine.RunAsync(item, ct);
            else await MediaService.DownloadAsync(item, Settings.GlobalSpeedLimit, ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { status = DownloadStatus.Paused; }
        catch (Exception e) { status = DownloadStatus.Failed; error = e.Message; }

        lock (_gate)
        {
            item.Status = status;
            item.Error = error;
            item.BytesPerSecond = 0;
            item.ActiveConnections = 0;
            if (status == DownloadStatus.Completed) item.CompletedAt = DateTime.Now;
            _store.Save(item);
            _jobs.Remove(item.Id);
        }
        Pump();
    }

    public void Dispose()
    {
        Job[] jobs;
        lock (_gate) { _closing = true; jobs = [.. _jobs.Values]; }
        _timer.Dispose();
        foreach (var job in jobs) job.Cancel.Cancel();
        Task.WaitAll(jobs.Select(j => j.Task).ToArray(), TimeSpan.FromSeconds(10));
        _store.Dispose();
    }
}
