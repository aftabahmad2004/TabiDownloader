// Dependency-free tests against a local HTTP server. Run: dotnet run --project tests/Tabi.Core.Tests
using System.Net;
using System.Security.Cryptography;
using Tabi.Core;

var data = new byte[12 * 1024 * 1024 + 123];
new Random(7).NextBytes(data);
var hash = Convert.ToHexString(SHA256.HashData(data));
var rangeRequests = 0;
var drops = 0;

var probe = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0);
probe.Start();
var port = ((IPEndPoint)probe.LocalEndpoint).Port;
probe.Stop();
var root = $"http://127.0.0.1:{port}/";
using var server = new HttpListener();
server.Prefixes.Add(root);
server.Start();

_ = Task.Run(async () =>
{
    while (server.IsListening)
    {
        var ctx = await server.GetContextAsync();
        _ = Task.Run(async () =>
        {
            try
            {
                var path = ctx.Request.Url!.AbsolutePath;
                var res = ctx.Response;
                if (path == "/missing") { res.StatusCode = 404; res.Close(); return; }
                if (path == "/redirect") { res.Redirect(root + "file"); res.Close(); return; }
                long from = 0, to = data.Length - 1;
                var range = ctx.Request.Headers["Range"];
                if (range is not null && path != "/noranges")
                {
                    var parts = range["bytes=".Length..].Split('-');
                    from = long.Parse(parts[0]);
                    to = Math.Min(long.Parse(parts[1]), to);
                    res.StatusCode = 206;
                    res.AddHeader("Content-Range", $"bytes {from}-{to}/{data.Length}");
                    if (to > from) Interlocked.Increment(ref rangeRequests);
                }
                res.AddHeader("ETag", "\"v1\"");
                res.ContentLength64 = to - from + 1;
                // "/flaky" cuts the first three large responses half way.
                var cut = path == "/flaky" && to - from > 100_000 && Interlocked.Increment(ref drops) <= 3;
                var end = cut ? from + (to - from) / 2 : to + 1;
                for (var p = from; p < end; p += 65536)
                {
                    await res.OutputStream.WriteAsync(data.AsMemory((int)p, (int)Math.Min(65536, end - p)));
                    if (path == "/slow") await Task.Delay(150);
                }
                if (cut) res.Abort(); else res.Close();
            }
            catch { /* client went away */ }
        });
    }
});

var dir = Directory.CreateTempSubdirectory("tabi").FullName;
var failed = 0;
void Check(bool ok, string name) { Console.WriteLine($"{(ok ? "PASS" : "FAIL")}  {name}"); if (!ok) failed++; }
string HashFile(string p) => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(p)));
var engine = new DownloadEngine(new RateLimiter(() => 0));
DownloadItem Item(string path, string name) => new() { Url = root + path, Folder = dir, FileName = name, Threads = 6 };

var a = Item("file", "a.bin");
await engine.RunAsync(a, default);
Check(HashFile(a.FullPath) == hash && rangeRequests >= 6, "multi-connection download is byte-exact");
Check(!File.Exists(a.PartPath) && !File.Exists(a.StatePath), "temporary files are cleaned up");

var b = Item("slow", "b.bin");
using (var cts = new CancellationTokenSource(700))
{
    try { await engine.RunAsync(b, cts.Token); } catch (OperationCanceledException) { }
}
var partial = b.DownloadedBytes;
Check(partial > 0 && partial < data.Length && File.Exists(b.StatePath), "pause keeps progress");
b.Url = root + "file";
await engine.RunAsync(b, default);
Check(HashFile(b.FullPath) == hash && b.DownloadedBytes == data.Length, "resume completes byte-exact");

var c = Item("flaky", "c.bin");
await engine.RunAsync(c, default);
Check(drops >= 3 && HashFile(c.FullPath) == hash, "dropped connections are retried");

var d = Item("noranges", "d.bin");
await engine.RunAsync(d, default);
Check(HashFile(d.FullPath) == hash, "server without range support");

var e = Item("redirect", "e.bin");
e.Sha256 = hash.ToLowerInvariant();
await engine.RunAsync(e, default);
Check(File.Exists(e.FullPath), "redirect plus correct checksum");

var f = Item("file", "f.bin");
f.Sha256 = new string('0', 64);
try { await engine.RunAsync(f, default); Check(false, "bad checksum rejected"); }
catch (InvalidDataException) { Check(!File.Exists(f.FullPath), "bad checksum rejected"); }

try { await engine.RunAsync(Item("missing", "g.bin"), default); Check(false, "404 fails fast"); }
catch (Exception ex) { Check(ex.Message.Contains("404"), "404 fails fast"); }

var limited = Item("file", "h.bin");
limited.SpeedLimit = 4 * 1024 * 1024;
var clock = System.Diagnostics.Stopwatch.StartNew();
await engine.RunAsync(limited, default);
Check(clock.Elapsed.TotalSeconds > 2.5 && HashFile(limited.FullPath) == hash, "speed limit is applied");

Check(FileNames.Sanitize("../..\\CON.txt") is var s && !s.Contains('/') && !s.Contains('\\'), "path traversal blocked");
Check(FileNames.Sanitize("con.txt") == "_con.txt", "reserved Windows name escaped");

var db = Path.Combine(dir, "t.db");
using (var manager = new DownloadManager(new Store(db)))
{
    var one = Item("file", "m.bin");
    one.Password = "topsecret";
    one.UserName = "u";
    manager.Add(one);
    manager.Add(Item("file", "m.bin"));
    for (var i = 0; i < 100 && manager.Snapshot().Any(x => x.Status != DownloadStatus.Completed); i++) await Task.Delay(100);
    Check(manager.Snapshot().All(x => x.Status == DownloadStatus.Completed), "queue completes");
    Check(manager.Snapshot().Select(x => x.FileName).Distinct().Count() == 2, "duplicate names get a suffix");

    var slow = Item("slow", "r.bin");
    manager.Add(slow);
    await Task.Delay(600);
    await manager.PauseAsync(slow);
    Check(slow.Status == DownloadStatus.Paused, "manager pause");
    await manager.RemoveAsync(slow, false);
    Check(!File.Exists(slow.PartPath), "remove deletes partial data");
    manager.Resume(slow);
    Check(!manager.Snapshot().Contains(slow), "a removed download cannot be resumed");
}
using (var store = new Store(db))
{
    Check(store.LoadDownloads().Count == 2, "history survives restart");
    Check(store.LoadDownloads().All(x => x.Password is null), "passwords are not persisted");
}

var info = MediaService.Parse("""{"title":"T","duration":65,"thumbnail":"http://x/a.webp","thumbnails":[{"url":"http://x/a.jpg"}],"formats":[{"height":720,"vcodec":"h264"},{"height":1080,"vcodec":"vp9"},{"vcodec":"none"}]}""");
Check(info.Options.Select(o => o.Label).SequenceEqual(["Best quality (MP4)", "1080p (MP4)", "720p (MP4)", "Audio only (MP3)", "Audio only (M4A)"])
      && info.Thumbnail == "http://x/a.jpg", "video info is parsed into quality options");

var list = MediaService.Parse("""{"_type":"playlist","title":"P","entries":[{"title":"one","url":"https://x/1"},{"title":"two","url":"https://x/2"}]}""");
Check(list.Entries.Count == 2 && list.Options.Any(o => o.Label == "720p (MP4)"), "playlist is parsed");
Check(ToolInstaller.FindHash(new string('a', 64) + "  yt-dlp\n" + new string('b', 64) + "  yt-dlp.exe\n", "yt-dlp.exe")[0] == 'b'
      && ToolInstaller.FindHash("Algorithm : SHA256\r\nHash      : " + new string('C', 64) + "\r\nPath : C:\\x\\deno.zip\r\n", "deno.zip")[0] == 'C',
      "published checksums are read");
var probed = await BrowserCapture.ProbeAsync(new BrowserRequest(root + "file"), default);
Check(probed.Ok, "browser download the app can fetch is accepted");
Check(!(await BrowserCapture.ProbeAsync(new BrowserRequest(root + "missing"), default)).Ok, "browser keeps a download the app cannot fetch");

// Real download of the video tools from GitHub.
if (Environment.GetEnvironmentVariable("TABI_TOOLS_TEST") is { } toolDir)
{
    await ToolInstaller.InstallAsync(toolDir, n => File.Exists(Path.Combine(toolDir, n + ".exe")), null, default);
    Check(new[] { "yt-dlp.exe", "deno.exe", "ffmpeg.exe", "ffprobe.exe" }.All(n => File.Exists(Path.Combine(toolDir, n))), "video tools download and unpack");
}

// Needs yt-dlp and ffmpeg on PATH; skipped where they are missing.
if (Environment.GetEnvironmentVariable("TABI_MEDIA_TEST") is { } sample)
{
    data = File.ReadAllBytes(sample);
    var found = await MediaService.GetInfoAsync(root + "file.mp4", default);
    Check(found.Options.Count >= 3, "yt-dlp info from a real run");
    foreach (var (audio, name) in new (string?, string)[] { (null, "100% video.mp4"), ("mp3", "song.mp3") })
    {
        var clip = Item("file.mp4", name);
        clip.MediaFormat = audio is null ? "bv*+ba/b" : "ba/b";
        clip.AudioFormat = audio;
        await MediaService.DownloadAsync(clip, 0, default);
        Check(File.Exists(clip.FullPath) && clip.FileName == name && clip.TotalBytes > 0
              && !Directory.Exists(MediaService.TempFolder(clip)), $"yt-dlp download: {name}");
    }
}

server.Stop();
Directory.Delete(dir, true);
Console.WriteLine(failed == 0 ? "ALL PASSED" : $"{failed} FAILED");
return failed;
