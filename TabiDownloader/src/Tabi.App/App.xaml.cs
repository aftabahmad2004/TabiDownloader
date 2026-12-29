using System.IO;
using System.IO.Pipes;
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

        // Two copies would write to the same database and part files.
        _single = new Mutex(true, @"Local\TabiDownloader", out var first);
        if (!first)
        {
            SendToRunningApp(LinkFrom(e.Args));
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
        var model = new MainViewModel(_manager);
        var window = new MainWindow(model);
        window.Show();
        RegisterLinkProtocol();
        _ = ListenAsync(window, model);
        if (LinkFrom(e.Args) is { Length: > 0 } link) Dispatcher.BeginInvoke(() => model.AddFromBrowser(link));
    }

    private static string PipeName => "TabiDownloader-" + Environment.UserName;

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

    private static void SendToRunningApp(string link)
    {
        try
        {
            using var pipe = new NamedPipeClientStream(".", PipeName, PipeDirection.Out, PipeOptions.CurrentUserOnly);
            pipe.Connect(3000);
            using var writer = new StreamWriter(pipe);
            writer.WriteLine(link);
        }
        catch (Exception e) when (e is IOException or TimeoutException or UnauthorizedAccessException)
        {
            MessageBox.Show("Tabi Downloader is already running.", "Tabi Downloader");
        }
    }

    private async Task ListenAsync(Window window, MainViewModel model)
    {
        while (true)
        {
            try
            {
                using var pipe = new NamedPipeServerStream(PipeName, PipeDirection.In, 1,
                    PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                await pipe.WaitForConnectionAsync();
                using var reader = new StreamReader(pipe);
                var link = await reader.ReadLineAsync();
                if (window.WindowState == WindowState.Minimized) window.WindowState = WindowState.Normal;
                window.Activate();
                // Not awaited, so the pipe keeps listening while the dialog is open.
                if (!string.IsNullOrEmpty(link)) _ = Dispatcher.BeginInvoke(() => model.AddFromBrowser(link));
            }
            catch (IOException) { await Task.Delay(500); }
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
