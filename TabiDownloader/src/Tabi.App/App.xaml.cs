using System.IO;
using System.IO.Pipes;
using System.Text.Json;
using System.Windows;
using Microsoft.Win32;
using Tabi.Core;

namespace Tabi.App;

public partial class App : Application
{
    private Mutex? _single;
    private DownloadManager? _manager;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        // Started by the browser extension: pass the link on and exit without a window.
        if (e.Args.Any(x => x.StartsWith("chrome-extension://")))
        {
            Task.Run(NativeHost.RunAsync).GetAwaiter().GetResult();
            Shutdown();
            return;
        }

        // Two copies would write to the same database and part files.
        _single = new Mutex(true, @"Local\TabiDownloader", out var first);
        if (!first)
        {
            var link0 = LinkFrom(e.Args);
            var line = link0.Length > 0 ? JsonSerializer.Serialize(new BrowserRequest(link0)) : "";
            if (!Task.Run(() => NativeHost.SendAsync(line, 3000)).GetAwaiter().GetResult())
                MessageBox.Show("Tabi Downloader is already running.", "Tabi Downloader");
            Shutdown();
            return;
        }

        DispatcherUnhandledException += (_, args) =>
        {
            MessageBox.Show(args.Exception.Message, "Tabi Downloader", MessageBoxButton.OK, MessageBoxImage.Error);
            args.Handled = true;
        };

        // Composition root: every dependency is created and passed in here.
        var data = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "TabiDownloader", "tabi.db");
        _manager = new DownloadManager(new Store(data));
        Themes.Apply(_manager.Settings.LightTheme);
        var model = new MainViewModel(_manager);
        var window = new MainWindow(model);
        MainWindow = window;
        ShutdownMode = ShutdownMode.OnMainWindowClose;   // popups must not keep the app alive
        window.Show();
        NativeHost.Register(Path.GetDirectoryName(data)!);
        RegisterLinkProtocol();
        _ = ListenAsync(window, model);
        if (LinkFrom(e.Args) is { Length: > 0 } link) Dispatcher.BeginInvoke(() => model.AddFromBrowser(new BrowserRequest(link)));
    }

    /// <summary>Reads tabi://add?url=... and accepts only web links.</summary>
    private static string LinkFrom(string[] args)
    {
        const string prefix = "?url=";
        var arg = args.FirstOrDefault(a => a.StartsWith("tabi:", StringComparison.OrdinalIgnoreCase));
        var at = arg?.IndexOf(prefix, StringComparison.Ordinal) ?? -1;
        if (at < 0) return "";
        var url = Uri.UnescapeDataString(arg![(at + prefix.Length)..]);
        return Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https" ? uri.AbsoluteUri : "";
    }

    private async Task ListenAsync(Window window, MainViewModel model)
    {
        while (true)
        {
            try
            {
                using var pipe = new NamedPipeServerStream(NativeHost.PipeName, PipeDirection.In, 1,
                    PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                await pipe.WaitForConnectionAsync();
                using var reader = new StreamReader(pipe);
                var line = await reader.ReadLineAsync();
                if (string.IsNullOrEmpty(line))
                {
                    if (window.WindowState == WindowState.Minimized) window.WindowState = WindowState.Normal;
                    window.Activate();
                }
                // Not awaited, so the pipe keeps listening while the dialog is open.
                else if (JsonSerializer.Deserialize<BrowserRequest>(line) is { } request)
                    _ = Dispatcher.BeginInvoke(() => model.AddFromBrowser(request));
            }
            catch (Exception e) when (e is IOException or JsonException) { await Task.Delay(500); }
        }
    }

    private static void RegisterLinkProtocol()
    {
        using var key = Registry.CurrentUser.CreateSubKey(@"Software\Classes\tabi");
        key.SetValue("", "URL:Tabi Downloader");
        key.SetValue("URL Protocol", "");
        using var command = key.CreateSubKey(@"shell\open\command");
        command.SetValue("", $"\"{Environment.ProcessPath}\" \"%1\"");
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _manager?.Dispose();
        base.OnExit(e);
    }
}
