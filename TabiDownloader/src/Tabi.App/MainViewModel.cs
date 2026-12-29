using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Threading;
using Microsoft.Win32;
using Tabi.Core;

namespace Tabi.App;

public sealed class MainViewModel : ObservableObject
{
    private readonly DownloadManager _manager;
    private readonly Dictionary<Guid, DownloadRow> _rows = [];
    private readonly HashSet<Guid> _finished;
    private string _page = "Dashboard";
    private string _search = "";
    private string _signature = "";
    private bool _expanded = true;

    public ObservableCollection<DownloadRow> Rows { get; } = [];
    public ObservableCollection<DownloadRow> Recent { get; } = [];
    public ICollectionView View { get; }
    public DownloadRow? Selected { get; set; }

    public MainViewModel(DownloadManager manager)
    {
        _manager = manager;
        _finished = manager.Snapshot().Where(i => i.Status == DownloadStatus.Completed).Select(i => i.Id).ToHashSet();
        View = CollectionViewSource.GetDefaultView(Rows);
        View.Filter = o => Matches((DownloadRow)o);

        var settings = manager.Settings;
        DefaultFolder = settings.DefaultFolder;
        MaxConcurrent = settings.MaxConcurrent;
        DefaultThreads = settings.DefaultThreads;
        SpeedLimitKb = settings.GlobalSpeedLimit / 1024;

        Navigate = new Command(p => Page = (string)p!);
        ToggleSidebar = new Command(_ => { _expanded = !_expanded; Raise(nameof(SidebarWidth)); });
        NewDownload = new Command(_ => ShowAdd(""));
        PasteUrl = new Command(_ => ShowAdd(Clipboard.ContainsText() ? Clipboard.GetText().Trim() : ""));
        Resume = new Command(_ => { if (Selected is { } r) _manager.Resume(r.Item); });
        Pause = new Command(async _ => { if (Selected is { } r) await _manager.PauseAsync(r.Item); });
        Restart = new Command(async _ =>
        {
            if (Selected is { } r && Confirm($"Download \"{r.FileName}\" again from the beginning?"))
                await _manager.RestartAsync(r.Item);
        });
        Remove = new Command(async _ =>
        {
            if (Selected is { } r && Confirm($"Remove \"{r.FileName}\" from the list?\nA finished file stays on disk."))
                await _manager.RemoveAsync(r.Item, deleteFile: false);
        });
        DeleteFile = new Command(async _ =>
        {
            if (Selected is { } r && Confirm($"Permanently delete \"{r.FileName}\" from disk?"))
                await _manager.RemoveAsync(r.Item, deleteFile: true);
        });
        ResumeAll = new Command(_ => _manager.ResumeAll());
        PauseAll = new Command(async _ => await _manager.PauseAllAsync());
        CopyUrl = new Command(_ => { if (Selected is { } r) Clipboard.SetText(r.Item.Url); });
        OpenFile = new Command(_ =>
        {
            if (Selected is { Item.Status: DownloadStatus.Completed } r) Open(r.Item.FullPath);
        });
        OpenFolder = new Command(_ => Open(Selected?.Item.Folder ?? _manager.Settings.DefaultFolder));
        Properties = new Command(_ =>
        {
            if (Selected is not { Item: var i }) return;
            MessageBox.Show($"File: {i.FullPath}\nURL: {i.Url}\nCategory: {i.Category}\n" +
                $"Size: {Format.Bytes(i.TotalBytes)}\nStatus: {i.Status}\n{i.Error}", "Properties");
        });
        Browse = new Command(_ =>
        {
            var dialog = new OpenFolderDialog { InitialDirectory = DefaultFolder };
            if (dialog.ShowDialog() == true) { DefaultFolder = dialog.FolderName; Raise(nameof(DefaultFolder)); }
        });
        SaveSettings = new Command(_ => Save());
        UpdateEngine = new Command(async _ => MessageBox.Show(await MediaService.UpdateAsync(), "Video engine"));
        OpenExtension = new Command(_ => Open(Path.Combine(AppContext.BaseDirectory, "extension")));

        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
        timer.Tick += (_, _) => Refresh();
        timer.Start();
        Refresh();
    }

    public ICommand Navigate { get; }
    public ICommand ToggleSidebar { get; }
    public ICommand NewDownload { get; }
    public ICommand PasteUrl { get; }
    public ICommand Resume { get; }
    public ICommand Pause { get; }
    public ICommand Restart { get; }
    public ICommand Remove { get; }
    public ICommand DeleteFile { get; }
    public ICommand ResumeAll { get; }
    public ICommand PauseAll { get; }
    public ICommand CopyUrl { get; }
    public ICommand OpenFile { get; }
    public ICommand OpenFolder { get; }
    public ICommand Properties { get; }
    public ICommand Browse { get; }
    public ICommand SaveSettings { get; }
    public ICommand UpdateEngine { get; }
    public ICommand OpenExtension { get; }
    private bool _adding;

    /// <summary>A link sent by the browser extension. The user still confirms it in the dialog.</summary>
    public void AddFromBrowser(string url)
    {
        if (!_adding) ShowAdd(url);
    }

    public string Page
    {
        get => _page;
        set
        {
            _page = value;
            Raise(); Raise(nameof(IsDashboard)); Raise(nameof(IsList)); Raise(nameof(IsSettings)); Raise(nameof(IsAbout));
            View.Refresh();
        }
    }

    public bool IsDashboard => Page == "Dashboard";
    public bool IsList => Page is "Downloads" or "Completed" or "Scheduled";
    public bool IsSettings => Page == "Settings";
    public bool IsAbout => Page == "About";
    public double SidebarWidth => _expanded ? 200 : 56;

    public string Search
    {
        get => _search;
        set
        {
            _search = value;
            if (value.Length > 0 && !IsList) Page = "Downloads";
            View.Refresh();
        }
    }

    public string TotalSpeed { get; private set; } = "";
    public int TodayCount { get; private set; }
    public string TodayBytes { get; private set; } = "";
    public int Running { get; private set; }
    public int CompletedCount { get; private set; }
    public string StorageUsed { get; private set; } = "";

    public string DefaultFolder { get; set; }
    public int MaxConcurrent { get; set; }
    public int DefaultThreads { get; set; }
    public long SpeedLimitKb { get; set; }

    // Deliberately not saved: a restart must never shut the PC down by surprise.
    public bool DoNothingWhenDone { get; set; } = true;
    public bool SleepWhenDone { get; set; }
    public bool ShutdownWhenDone { get; set; }

    private bool Matches(DownloadRow row) =>
        (Page != "Completed" || row.Item.Status == DownloadStatus.Completed) &&
        (Page != "Scheduled" || row.Item.Status == DownloadStatus.Scheduled) &&
        row.FileName.Contains(_search, StringComparison.OrdinalIgnoreCase);

    private void Refresh()
    {
        var items = _manager.Snapshot();
        var live = items.Select(i => i.Id).ToHashSet();
        foreach (var gone in _rows.Keys.Where(id => !live.Contains(id)).ToList())
        {
            Rows.Remove(_rows[gone]);
            _rows.Remove(gone);
        }
        for (var i = 0; i < items.Count; i++)
        {
            if (!_rows.TryGetValue(items[i].Id, out var row))
            {
                _rows[items[i].Id] = row = new DownloadRow(items[i]);
                Rows.Insert(Math.Min(i, Rows.Count), row);
            }
            row.RaiseAll();
        }

        // Re-filtering is only needed when something changed state.
        var signature = string.Join(',', items.Select(i => $"{i.Id}:{i.Status}"));
        if (signature != _signature)
        {
            _signature = signature;
            View.Refresh();
            Recent.Clear();
            foreach (var row in Rows.Take(5)) Recent.Add(row);
        }

        var today = DateTime.Today;
        var done = items.Where(i => i.Status == DownloadStatus.Completed).ToList();
        TotalSpeed = Format.Bytes(items.Sum(i => i.BytesPerSecond)) + "/s";
        TodayCount = items.Count(i => i.Added >= today);
        TodayBytes = Format.Bytes(done.Where(i => i.CompletedAt >= today).Sum(i => Math.Max(0, i.TotalBytes)));
        Running = items.Count(i => i.Status == DownloadStatus.Downloading);
        CompletedCount = done.Count;
        StorageUsed = Format.Bytes(done.Sum(i => Math.Max(0, i.TotalBytes)));
        foreach (var name in new[] { nameof(TotalSpeed), nameof(TodayCount), nameof(TodayBytes),
                     nameof(Running), nameof(CompletedCount), nameof(StorageUsed) })
            Raise(name);

        var justFinished = done.Count(i => _finished.Add(i.Id)) > 0;
        var idle = !items.Any(i => i.Status is DownloadStatus.Downloading or DownloadStatus.Queued or DownloadStatus.Scheduled);
        if (justFinished && idle) WhenAllDone();
    }

    private void WhenAllDone()
    {
        if (ShutdownWhenDone)
        {
            Process.Start(new ProcessStartInfo("shutdown.exe",
                "/s /t 60 /c \"Tabi Downloader finished. Run 'shutdown /a' to cancel.\"") { CreateNoWindow = true });
        }
        else if (SleepWhenDone)
        {
            SetSuspendState(false, false, false);
        }
    }

    private void Save()
    {
        if (!Path.IsPathFullyQualified(DefaultFolder)) throw new ArgumentException("Enter a full folder path.");
        var settings = _manager.Settings;
        settings.DefaultFolder = DefaultFolder;
        settings.MaxConcurrent = Math.Clamp(MaxConcurrent, 1, 10);
        settings.DefaultThreads = Math.Clamp(DefaultThreads, 1, 32);
        settings.GlobalSpeedLimit = Math.Max(0, SpeedLimitKb) * 1024;
        _manager.SaveSettings();
        MaxConcurrent = settings.MaxConcurrent;
        DefaultThreads = settings.DefaultThreads;
        RaiseAll();
        MessageBox.Show("Settings saved.", "Tabi Downloader");
    }

    private void ShowAdd(string url)
    {
        var window = new AddDownloadWindow(_manager.Settings, url) { Owner = Application.Current.MainWindow };
        _adding = true;
        bool? accepted;
        try { accepted = window.ShowDialog(); }
        finally { _adding = false; }
        if (accepted == true && window.Result is { } item)
        {
            _manager.Add(item, window.StartImmediately);
            Page = "Downloads";
            Refresh();
        }
    }

    private static bool Confirm(string text) =>
        MessageBox.Show(text, "Tabi Downloader", MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes;

    private static void Open(string path) => Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });

    [DllImport("powrprof.dll")]
    private static extern bool SetSuspendState(bool hibernate, bool force, bool disableWakeEvents);
}
