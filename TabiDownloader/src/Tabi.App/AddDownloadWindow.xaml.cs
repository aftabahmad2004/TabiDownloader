using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Imaging;
using Microsoft.Win32;
using Tabi.Core;

namespace Tabi.App;

public partial class AddDownloadWindow : Window
{
    private string _suggested = "";
    private MediaInfo? _info;
    private bool _infoFailed;
    private CancellationTokenSource? _lookup;

    private readonly BrowserRequest? _browser;
    private CancellationTokenSource? _tools;

    /// <summary>One item, or many for a playlist.</summary>
    public List<DownloadItem> Results { get; } = [];
    public bool StartImmediately => StartNowBox.IsChecked == true;

    public AddDownloadWindow(AppSettings settings, string url, BrowserRequest? browser = null)
    {
        InitializeComponent();
        _browser = browser;
        FolderBox.Text = settings.DefaultFolder;
        ThreadsBox.Text = settings.DefaultThreads.ToString();
        if (TryParse(url, out _)) UrlBox.Text = url;
        if (browser?.FileName is { Length: > 0 } suggested) NameBox.Text = FileNames.Sanitize(suggested);
        UrlBox.Focus();
        Loaded += async (_, _) => { if (browser?.Capture != true && TryParse(UrlBox.Text, out var u) && !LooksLikeFile(u)) await AnalyzeAsync(); };
        Closed += (_, _) => { _lookup?.Cancel(); _tools?.Cancel(); };
    }

    private static bool TryParse(string text, out Uri uri) =>
        Uri.TryCreate(text.Trim(), UriKind.Absolute, out uri!) && uri.Scheme is "http" or "https";

    private static bool LooksLikeFile(Uri uri) => FileNames.Category(uri.AbsolutePath) != "Other"
        || Path.GetExtension(uri.AbsolutePath).ToLowerInvariant() is ".bin" or ".dat" or ".img";

    private async void InfoClick(object sender, RoutedEventArgs e) => await AnalyzeAsync();

    private async Task AnalyzeAsync()
    {
        if (!TryParse(UrlBox.Text, out var uri)) { Warn("Enter a valid http or https URL."); return; }
        _lookup?.Cancel();
        var lookup = _lookup = new CancellationTokenSource();
        InfoButton.IsEnabled = false;
        try
        {
            // First use downloads the video tools; that can take a few minutes.
            _tools ??= new CancellationTokenSource();
            var progress = new Progress<string>(text => { if (lookup == _lookup) InfoStatus.Text = "Setting up, first time only. " + text; });
            await MediaService.EnsureToolsAsync(((IProgress<string>)progress).Report, _tools.Token);
            if (lookup != _lookup) return;
            lookup.CancelAfter(TimeSpan.FromSeconds(90));
            InfoStatus.Text = "Getting video info...";
            var info = await MediaService.GetInfoAsync(uri.AbsoluteUri, lookup.Token);
            if (lookup != _lookup) return;
            _info = info;
            TitleText.Text = info.Title;
            DetailText.Text = $"{info.Uploader}  {(info.Duration is { } d ? Format.Duration((long)d.TotalSeconds) : "")}";
            Thumb.Source = info.Thumbnail is { } t && TryParse(t, out var image) ? new BitmapImage(image) : null;
            QualityBox.ItemsSource = info.Options;
            QualityBox.SelectedIndex = 0;
            MediaPanel.Visibility = Visibility.Visible;
            InfoStatus.Text = info.Entries.Count > 0 ? $"Playlist: all {info.Entries.Count} videos will be downloaded." : "";
        }
        catch (OperationCanceledException)
        {
            if (lookup == _lookup) InfoStatus.Text = "Timed out. Try again.";
        }
        catch (Exception error)
        {
            if (lookup != _lookup) return;
            _infoFailed = true;
            InfoStatus.Text = $"No video info: {error.Message}\nPress Start again to download it as a plain file.";
        }
        finally { if (lookup == _lookup) InfoButton.IsEnabled = true; }
    }

    private void QualityChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_info is null || QualityBox.SelectedItem is not MediaOption option) return;
        var title = FileNames.Sanitize(_info.Title);
        NameBox.Text = title[..Math.Min(title.Length, 150)] + option.Extension;
    }

    private void UrlChanged(object sender, TextChangedEventArgs e)
    {
        // A new link makes the old video details wrong.
        _lookup?.Cancel();
        _lookup = null;
        InfoButton.IsEnabled = true;
        InfoStatus.Text = "";
        _infoFailed = false;
        if (_info is not null)
        {
            _info = null;
            MediaPanel.Visibility = Visibility.Collapsed;
            NameBox.Text = _suggested = "";
        }
        // Follow the URL only while the user has not typed their own name.
        if (_browser?.FileName is not null && NameBox.Text.Length > 0) return;
        if (NameBox.Text != _suggested || !TryParse(UrlBox.Text, out var uri)) return;
        NameBox.Text = _suggested = FileNames.FromUrl(uri);
    }

    private void BrowseClick(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog { InitialDirectory = FolderBox.Text };
        if (dialog.ShowDialog() == true) FolderBox.Text = dialog.FolderName;
    }

    private async void StartClick(object sender, RoutedEventArgs e)
    {
        if (!TryParse(UrlBox.Text, out var uri)) { Warn("Enter a valid http or https URL."); return; }
        if (!Path.IsPathFullyQualified(FolderBox.Text)) { Warn("Enter a full folder path."); return; }
        if (!int.TryParse(ThreadsBox.Text, out var threads) || threads is < 1 or > 32) { Warn("Connections must be 1 to 32."); return; }
        if (!long.TryParse(LimitBox.Text, out var limit) || limit < 0) { Warn("Speed limit must be 0 or more."); return; }

        // A web page needs its quality chosen first.
        if (_info is null && !_infoFailed && !LooksLikeFile(uri) && _browser?.Capture != true) { await AnalyzeAsync(); return; }
        var option = _info is null ? null : (MediaOption)QualityBox.SelectedItem;

        DateTime? start = null;
        if (!string.IsNullOrWhiteSpace(StartBox.Text))
        {
            if (!DateTime.TryParse(StartBox.Text, out var parsed)) { Warn("Start time was not understood."); return; }
            start = parsed;
        }

        DownloadItem Make(string url, string name) => new()
        {
            Url = url,
            MediaFormat = option?.Selector,
            AudioFormat = option?.AudioFormat,
            Folder = FolderBox.Text,
            FileName = name,
            Threads = threads,
            SpeedLimit = limit * 1024,
            StartAt = start,
            Referrer = _browser?.Referrer,
            UserName = UserBox.Text,
            Password = PasswordBox.Password,
            Cookies = CookieBox.Text,
            UserAgent = string.IsNullOrWhiteSpace(AgentBox.Text) ? _browser?.UserAgent : AgentBox.Text,
            Sha256 = HashBox.Text.Trim(),
        };

        if (_info is { Entries.Count: > 0 })
            Results.AddRange(_info.Entries.Select(entry =>
            {
                var title = FileNames.Sanitize(entry.Title);
                return Make(entry.Url, title[..Math.Min(title.Length, 150)] + option!.Extension);
            }));
        else
            Results.Add(Make(uri.AbsoluteUri, string.IsNullOrWhiteSpace(NameBox.Text) ? FileNames.FromUrl(uri) : NameBox.Text));
        DialogResult = true;
    }

    private void Warn(string text) => MessageBox.Show(this, text, "New download");
}
