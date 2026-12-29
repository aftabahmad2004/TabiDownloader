using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;

namespace Tabi.Core;

public sealed record MediaOption(string Label, string Selector, string? AudioFormat, string Extension)
{
    public override string ToString() => Label;
}

public sealed record MediaInfo(string Title, string? Uploader, TimeSpan? Duration, string? Thumbnail, List<MediaOption> Options);

/// <summary>Video and audio sites, handled by the yt-dlp program (with ffmpeg for merging).</summary>
public static class MediaService
{
    public static string ToolFolder { get; } = Path.Combine(AppContext.BaseDirectory, "tools");

    private static string Exe(string name) => Path.Combine(ToolFolder, OperatingSystem.IsWindows() ? name + ".exe" : name);
    private static string YtDlp => File.Exists(Exe("yt-dlp")) ? Exe("yt-dlp") : "yt-dlp";

    public static string TempFolder(DownloadItem item) => item.PartPath + ".media";

    private static ProcessStartInfo Start(IEnumerable<string> extra)
    {
        var start = new ProcessStartInfo(YtDlp)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        start.Environment["PYTHONIOENCODING"] = "utf-8";
        foreach (var arg in (string[])["--ignore-config", "--no-playlist", "--encoding", "utf-8"]) start.ArgumentList.Add(arg);
        if (File.Exists(Exe("deno"))) { start.ArgumentList.Add("--js-runtimes"); start.ArgumentList.Add("deno:" + Exe("deno")); }
        if (File.Exists(Exe("ffmpeg"))) { start.ArgumentList.Add("--ffmpeg-location"); start.ArgumentList.Add(ToolFolder); }
        foreach (var arg in extra) start.ArgumentList.Add(arg);
        return start;
    }

    /// <summary>Runs yt-dlp, passing each output line on. Cancelling kills it and its ffmpeg children.</summary>
    private static async Task RunAsync(IEnumerable<string> args, Action<string> onLine, CancellationToken ct)
    {
        using var process = new Process { StartInfo = Start(args) };
        var error = "";
        process.OutputDataReceived += (_, e) => { if (e.Data is not null) onLine(e.Data); };
        process.ErrorDataReceived += (_, e) => { if (e.Data?.StartsWith("ERROR:") == true) error = e.Data[6..].Trim(); };
        try { process.Start(); }
        catch (System.ComponentModel.Win32Exception) { throw new FileNotFoundException("Video engine (yt-dlp) was not found. Reinstall the app."); }
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        try { await process.WaitForExitAsync(ct); }
        catch (OperationCanceledException)
        {
            process.Kill(entireProcessTree: true);
            await process.WaitForExitAsync(CancellationToken.None);
            throw;
        }
        if (process.ExitCode != 0) throw new IOException(error.Length > 0 ? error : $"yt-dlp failed with code {process.ExitCode}.");
    }

    public static async Task<MediaInfo> GetInfoAsync(string url, CancellationToken ct)
    {
        var json = new StringBuilder();
        await RunAsync(["-J", "--", url], line => json.AppendLine(line), ct);
        return Parse(json.ToString());
    }

    public static MediaInfo Parse(string json)
    {
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;

        static string? Text(JsonElement e, string name) =>
            e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
        static double? Number(JsonElement e, string name) =>
            e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDouble() : null;

        var formats = root.TryGetProperty("formats", out var list) ? list.EnumerateArray().ToList() : [];
        var heights = formats.Where(f => Text(f, "vcodec") != "none" && Number(f, "height") > 0)
            .Select(f => (int)Number(f, "height")!.Value).Distinct().OrderDescending();

        var options = new List<MediaOption> { new("Best quality (MP4)", "bv*+ba/b", null, ".mp4") };
        options.AddRange(heights.Select(h => new MediaOption($"{h}p (MP4)", $"bv*[height<={h}]+ba/b[height<={h}]", null, ".mp4")));
        options.Add(new("Audio only (MP3)", "ba/b", "mp3", ".mp3"));
        options.Add(new("Audio only (M4A)", "ba/b", "m4a", ".m4a"));

        // Prefer a JPEG thumbnail: WPF cannot always show WebP.
        var thumbnail = Text(root, "thumbnail");
        if (root.TryGetProperty("thumbnails", out var thumbs))
            thumbnail = thumbs.EnumerateArray().Select(t => Text(t, "url"))
                .LastOrDefault(u => u is not null && u.Split('?')[0].EndsWith(".jpg", StringComparison.OrdinalIgnoreCase))
                ?? thumbnail;

        var seconds = Number(root, "duration");
        return new MediaInfo(Text(root, "title") ?? "video", Text(root, "uploader"),
            seconds is null ? null : TimeSpan.FromSeconds(seconds.Value), thumbnail, options);
    }

    public static async Task DownloadAsync(DownloadItem item, long globalLimit, CancellationToken ct)
    {
        Directory.CreateDirectory(item.Folder);
        var stem = Path.GetFileNameWithoutExtension(item.FileName).Replace("%", "%%");
        List<string> args =
        [
            "--no-simulate", "--progress", "--newline", "--no-mtime",
            "--progress-template", "download:TABI|%(info.format_id)s|%(progress.downloaded_bytes)s|%(progress.total_bytes)s|%(progress.total_bytes_estimate)s|%(progress.speed)s",
            "--print", "after_move:TABIFILE|%(filepath)s",
            "-P", "home:" + item.Folder, "-P", "temp:" + TempFolder(item), "-o", stem + ".%(ext)s",
            "-f", item.MediaFormat!, "--concurrent-fragments", Math.Clamp(item.Threads, 1, 16).ToString(),
        ];
        if (item.AudioFormat is not null) args.AddRange(["-x", "--audio-format", item.AudioFormat]);
        else args.AddRange(["-S", "res,vcodec:h264,ext", "--merge-output-format", "mp4", "--remux-video", "mp4"]);

        // A running yt-dlp cannot be re-limited, so the limit in force at start applies.
        var limit = new[] { item.SpeedLimit, globalLimit }.Where(v => v > 0).DefaultIfEmpty(0).Min();
        if (limit > 0) args.AddRange(["--limit-rate", limit.ToString()]);
        if (!string.IsNullOrWhiteSpace(item.UserAgent)) args.AddRange(["--user-agent", item.UserAgent]);
        args.AddRange(["--", item.Url]);

        // Video and audio arrive as separate streams, so progress is summed per stream.
        var streams = new Dictionary<string, (long Done, long Total)>();
        string? output = null;
        item.ActiveConnections = 1;
        try
        {
            await RunAsync(args, line =>
            {
                if (line.StartsWith("TABIFILE|")) { output = line[9..]; return; }
                var p = line.Split('|');
                if (p.Length != 6 || p[0] != "TABI") return;
                static long Value(string s) => double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var d) ? (long)d : 0;
                var total = Value(p[3]) > 0 ? Value(p[3]) : Value(p[4]);
                streams[p[1]] = (Value(p[2]), Math.Max(total, Value(p[2])));
                item.DownloadedBytes = streams.Values.Sum(s => s.Done);
                item.TotalBytes = streams.Values.Sum(s => s.Total);
                item.BytesPerSecond = Value(p[5]);
            }, ct);
        }
        finally { item.ActiveConnections = 0; item.BytesPerSecond = 0; }

        if (output is null || !File.Exists(output)) throw new IOException("The video engine did not produce a file.");
        item.FileName = Path.GetFileName(output);
        item.TotalBytes = item.DownloadedBytes = new FileInfo(output).Length;
        if (Directory.Exists(TempFolder(item))) Directory.Delete(TempFolder(item), true);
        DownloadEngine.MarkFromInternet(output);
    }

    public static async Task<string> UpdateAsync()
    {
        var last = "";
        await RunAsync(["-U"], line => last = line, CancellationToken.None);
        return last;
    }
}
