using System.ComponentModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Threading;
using Tabi.Core;

namespace Tabi.App;

/// <summary>Small status box for one download. Closing it does not stop the download.</summary>
public partial class ProgressWindow : Window
{
    private readonly DownloadManager _manager;
    private readonly DownloadRow _row;
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(500) };

    public ProgressWindow(DownloadManager manager, DownloadItem item)
    {
        InitializeComponent();
        _manager = manager;
        DataContext = _row = new DownloadRow(item);
        _timer.Tick += (_, _) => Refresh();
        _timer.Start();
        Closed += (_, _) => _timer.Stop();
        Refresh();
    }

    private void Refresh()
    {
        var item = _row.Item;
        var done = item.Status == DownloadStatus.Completed;
        _row.RaiseAll();
        Heading.Text = done ? "Download complete" : item.Status == DownloadStatus.Failed ? "Download failed" : item.Status.ToString();
        Title = done ? Heading.Text : $"{_row.Percent} {item.FileName}";
        Detail.Text = done ? $"{_row.Size}\n{item.FullPath}"
            : item.Status == DownloadStatus.Failed ? item.Error
            : $"{_row.Downloaded} of {_row.Size}   {_row.Speed}   {_row.Eta}";
        ToggleButton.Content = item.Status is DownloadStatus.Downloading or DownloadStatus.Queued ? "Pause"
            : item.Status == DownloadStatus.Failed ? "Retry" : "Resume";
        ToggleButton.Visibility = CancelButton.Visibility = done ? Visibility.Collapsed : Visibility.Visible;
        OpenButton.Visibility = FolderButton.Visibility = done ? Visibility.Visible : Visibility.Collapsed;
    }

    private async void ToggleClick(object sender, RoutedEventArgs e)
    {
        if (_row.Item.Status is DownloadStatus.Downloading or DownloadStatus.Queued) await _manager.PauseAsync(_row.Item);
        else _manager.Resume(_row.Item);
        Refresh();
    }

    private async void CancelClick(object sender, RoutedEventArgs e)
    {
        if (MessageBox.Show(this, "Cancel and remove this download?", "Tabi Downloader",
                MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        await _manager.RemoveAsync(_row.Item, deleteFile: false);
        Close();
    }

    private void OpenClick(object sender, RoutedEventArgs e) => Launch(_row.Item.FullPath);
    private void FolderClick(object sender, RoutedEventArgs e) => Launch(_row.Item.Folder);
    private void CloseClick(object sender, RoutedEventArgs e) => Close();

    private void Launch(string path)
    {
        try { Process.Start(new ProcessStartInfo(path) { UseShellExecute = true }); Close(); }
        catch (Win32Exception error) { MessageBox.Show(this, error.Message, "Tabi Downloader"); }
    }
}
