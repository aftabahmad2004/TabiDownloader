using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.RegularExpressions;

namespace Tabi.Core;

/// <summary>Fetches yt-dlp, Deno and ffmpeg from their official GitHub releases the first time they are needed.</summary>
public static class ToolInstaller
{
    private const string YtDlp = "https://github.com/yt-dlp/yt-dlp/releases/latest/download/";
    private const string Ffmpeg = "https://github.com/yt-dlp/FFmpeg-Builds/releases/latest/download/";
    private const string Deno = "https://github.com/denoland/deno/releases/latest/download/";

    private static readonly SemaphoreSlim Gate = new(1, 1);

    public static async Task InstallAsync(string folder, Func<string, bool> present, Action<string>? report, CancellationToken ct)
    {
        await Gate.WaitAsync(ct);
        try
        {
            if (!present("yt-dlp"))
                await FetchAsync(folder, YtDlp, "yt-dlp.exe", "SHA2-256SUMS", "Video engine (1 of 3)", report, ct);
            if (!present("deno"))
                await FetchAsync(folder, Deno, "deno-x86_64-pc-windows-msvc.zip",
                    "deno-x86_64-pc-windows-msvc.zip.sha256sum", "JavaScript runtime (2 of 3)", report, ct);
            if (!present("ffmpeg"))
                await FetchAsync(folder, Ffmpeg, "ffmpeg-master-latest-win64-gpl-shared.zip",
                    "checksums.sha256", "Video converter (3 of 3)", report, ct);
        }
        finally { Gate.Release(); }
    }

    /// <summary>Finds the SHA-256 for a file in a checksum listing.</summary>
    public static string FindHash(string listing, string file)
    {
        var lines = listing.Split('\n').Select(l => l.Trim()).ToList();
        var line = lines.FirstOrDefault(l => l.EndsWith(" " + file) || l.EndsWith("*" + file))
                   // Single-file listings may not repeat the exact name.
                   ?? (lines.Count(l => Regex.IsMatch(l, "[0-9A-Fa-f]{64}")) == 1
                       ? lines.First(l => Regex.IsMatch(l, "[0-9A-Fa-f]{64}")) : null);
        var match = Regex.Match(line ?? "", "[0-9A-Fa-f]{64}");
        return match.Success ? match.Value : throw new InvalidDataException($"No checksum published for {file}.");
    }

    private static async Task FetchAsync(string folder, string baseUrl, string file, string sums, string label,
        Action<string>? report, CancellationToken ct)
    {
        Directory.CreateDirectory(folder);
        using var http = new HttpClient();
        http.DefaultRequestHeaders.UserAgent.ParseAdd("TabiDownloader/0.3");
        var hash = FindHash(await http.GetStringAsync(baseUrl + sums, ct), file);

        // A fixed Id per tool means an interrupted download resumes next time.
        var item = new DownloadItem
        {
            Id = new Guid(MD5.HashData(System.Text.Encoding.UTF8.GetBytes(file))),
            Url = baseUrl + file, Folder = folder, FileName = file, Sha256 = hash,
        };
        File.Delete(item.FullPath);
        var run = new DownloadEngine(new RateLimiter(() => 0)).RunAsync(item, ct);
        while (await Task.WhenAny(run, Task.Delay(400, ct)) != run)
            report?.Invoke(item.TotalBytes > 0 ? $"{label}: {100 * item.DownloadedBytes / item.TotalBytes}%" : label);
        try { await run; }
        catch (InvalidDataException)
        {
            File.Delete(item.PartPath);
            File.Delete(item.StatePath);
            throw new InvalidDataException($"{file} failed its checksum. Try again.");
        }

        if (!file.EndsWith(".zip")) return;
        report?.Invoke($"{label}: unpacking");
        using (var zip = ZipFile.OpenRead(item.FullPath))
        {
            // Only the programs and their libraries; Name drops any folder path inside the zip.
            foreach (var entry in zip.Entries.Where(e => e.Name.EndsWith(".exe") || e.Name.EndsWith(".dll")))
                if (entry.Name != "ffplay.exe")
                    entry.ExtractToFile(Path.Combine(folder, entry.Name), overwrite: true);
        }
        File.Delete(item.FullPath);
    }
}
