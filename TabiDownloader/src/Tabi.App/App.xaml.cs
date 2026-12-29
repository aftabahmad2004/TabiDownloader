using System.IO;
using System.Windows;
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
        new MainWindow(new MainViewModel(_manager)).Show();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _manager?.Dispose();
        base.OnExit(e);
    }
}
