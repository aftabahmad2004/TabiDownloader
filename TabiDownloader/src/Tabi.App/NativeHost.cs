using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Text.Json;
using Microsoft.Win32;
using Tabi.Core;

namespace Tabi.App;

/// <summary>The browser extension starts this program briefly to hand a link to the running app.</summary>
public static class NativeHost
{
    private const string Name = "com.tabi.downloader";
    private const string ExtensionId = "pchonefmiehpbmifhhmkdafmdgffgnkf";

    public static string PipeName => "TabiDownloader-" + Environment.UserName;

    public static void Register(string dataFolder)
    {
        var manifest = Path.Combine(dataFolder, Name + ".json");
        File.WriteAllText(manifest, JsonSerializer.Serialize(new
        {
            name = Name, description = "Tabi Downloader", path = Environment.ProcessPath, type = "stdio",
            allowed_origins = new[] { $"chrome-extension://{ExtensionId}/" },
        }));
        foreach (var browser in new[] { @"Google\Chrome", @"Microsoft\Edge", @"BraveSoftware\Brave-Browser" })
        {
            using var key = Registry.CurrentUser.CreateSubKey($@"Software\{browser}\NativeMessagingHosts\{Name}");
            key.SetValue("", manifest);
        }
    }

    /// <summary>Reads one message (4-byte length, then JSON), forwards it and writes the reply.</summary>
    public static async Task RunAsync()
    {
        var ok = false;
        try
        {
            await using var input = Console.OpenStandardInput();
            var header = new byte[4];
            await input.ReadExactlyAsync(header);
            var length = BitConverter.ToInt32(header);
            if (length is > 0 and < 1_000_000)
            {
                var body = new byte[length];
                await input.ReadExactlyAsync(body);
                var request = JsonSerializer.Deserialize<BrowserRequest>(body,
                    new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
                if (request.Capture)
                {
                    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
                    var probe = await BrowserCapture.ProbeAsync(request, timeout.Token);
                    if (probe.Ok) ok = await ForwardAsync(request with { FileName = probe.FileName ?? request.FileName });
                }
                else ok = await ForwardAsync(request);
            }
        }
        catch (Exception e) when (e is IOException or JsonException) { /* reply with failure */ }

        var reply = JsonSerializer.SerializeToUtf8Bytes(new { ok });
        await using var output = Console.OpenStandardOutput();
        await output.WriteAsync(BitConverter.GetBytes(reply.Length));
        await output.WriteAsync(reply);
    }

    private static async Task<bool> ForwardAsync(BrowserRequest request)
    {
        if (!Mutex.TryOpenExisting(@"Local\TabiDownloader", out var running))
            // Started through Explorer so the browser does not close the app with this helper.
            Process.Start("explorer.exe", "tabi:");
        running?.Dispose();
        return await SendAsync(JsonSerializer.Serialize(request), 15000);
    }

    public static async Task<bool> SendAsync(string line, int timeout)
    {
        try
        {
            await using var pipe = new NamedPipeClientStream(".", PipeName, PipeDirection.Out, PipeOptions.CurrentUserOnly);
            await pipe.ConnectAsync(timeout);
            await using var writer = new StreamWriter(pipe);
            await writer.WriteLineAsync(line);
            return true;
        }
        catch (Exception e) when (e is IOException or TimeoutException or UnauthorizedAccessException) { return false; }
    }
}
