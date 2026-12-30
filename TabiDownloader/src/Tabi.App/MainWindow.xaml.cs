using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;

namespace Tabi.App;

public partial class MainWindow : Window
{
    private readonly MainViewModel _model;

    public MainWindow(MainViewModel model)
    {
        InitializeComponent();
        DataContext = _model = model;

        // The page can change from code (search, new download), so keep the sidebar in step.
        model.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(MainViewModel.Page) && model.Page == "Downloads") DownloadsNav.IsChecked = true;
        };

        DownloadsGrid.MouseDoubleClick += (_, e) =>
        {
            if (RowUnder(e.OriginalSource) is not null) _model.OpenFile.Execute(null);
        };
        // Right-click selects the row first, so the menu acts on what was clicked.
        DownloadsGrid.PreviewMouseRightButtonDown += (_, e) =>
        {
            if (RowUnder(e.OriginalSource) is { } row) row.IsSelected = true;
        };
    }

    private static DataGridRow? RowUnder(object source)
    {
        var node = source as DependencyObject;
        while (node is Visual && node is not DataGridRow) node = VisualTreeHelper.GetParent(node);
        return node as DataGridRow;
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        var dark = Themes.IsLight ? 0 : 1;   // DWMWA_USE_IMMERSIVE_DARK_MODE
        _ = DwmSetWindowAttribute(new WindowInteropHelper(this).Handle, 20, ref dark, sizeof(int));
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        if (_model.Running > 0 && MessageBox.Show("Downloads are running. Pause them and exit?", "Tabi Downloader",
                MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
            e.Cancel = true;
        base.OnClosing(e);
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(nint window, int attribute, ref int value, int size);
}
