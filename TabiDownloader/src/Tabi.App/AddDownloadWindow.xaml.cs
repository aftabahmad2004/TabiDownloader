using System.IO;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using Tabi.Core;

namespace Tabi.App;

public partial class AddDownloadWindow : Window
{
    private string _suggested = "";

    public DownloadItem? Result { get; private set; }
    public bool StartImmediately => StartNowBox.IsChecked == true;

    public AddDownloadWindow(AppSettings settings, string url)
    {
        InitializeComponent();
        FolderBox.Text = settings.DefaultFolder;
        ThreadsBox.Text = settings.DefaultThreads.ToString();
        if (TryParse(url, out _)) UrlBox.Text = url;
        UrlBox.Focus();
    }

    private static bool TryParse(string text, out Uri uri) =>
        Uri.TryCreate(text.Trim(), UriKind.Absolute, out uri!) && uri.Scheme is "http" or "https";

    private void UrlChanged(object sender, TextChangedEventArgs e)
    {
        // Follow the URL only while the user has not typed their own name.
        if (NameBox.Text != _suggested || !TryParse(UrlBox.Text, out var uri)) return;
        NameBox.Text = _suggested = FileNames.FromUrl(uri);
    }

    private void BrowseClick(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog { InitialDirectory = FolderBox.Text };
        if (dialog.ShowDialog() == true) FolderBox.Text = dialog.FolderName;
    }

    private void StartClick(object sender, RoutedEventArgs e)
    {
        if (!TryParse(UrlBox.Text, out var uri)) { Warn("Enter a valid http or https URL."); return; }
        if (!Path.IsPathFullyQualified(FolderBox.Text)) { Warn("Enter a full folder path."); return; }
        if (!int.TryParse(ThreadsBox.Text, out var threads) || threads is < 1 or > 32) { Warn("Connections must be 1 to 32."); return; }
        if (!long.TryParse(LimitBox.Text, out var limit) || limit < 0) { Warn("Speed limit must be 0 or more."); return; }

        DateTime? start = null;
        if (!string.IsNullOrWhiteSpace(StartBox.Text))
        {
            if (!DateTime.TryParse(StartBox.Text, out var parsed)) { Warn("Start time was not understood."); return; }
            start = parsed;
        }

        Result = new DownloadItem
        {
            Url = uri.AbsoluteUri,
            Folder = FolderBox.Text,
            FileName = string.IsNullOrWhiteSpace(NameBox.Text) ? FileNames.FromUrl(uri) : NameBox.Text,
            Threads = threads,
            SpeedLimit = limit * 1024,
            StartAt = start,
            UserName = UserBox.Text,
            Password = PasswordBox.Password,
            Cookies = CookieBox.Text,
            UserAgent = AgentBox.Text,
            Sha256 = HashBox.Text.Trim(),
        };
        DialogResult = true;
    }

    private void Warn(string text) => MessageBox.Show(this, text, "New download");
}
