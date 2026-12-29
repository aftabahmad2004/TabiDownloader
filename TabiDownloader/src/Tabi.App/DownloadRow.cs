using Tabi.Core;

namespace Tabi.App;

public static class Format
{
    public static string Bytes(long value)
    {
        if (value < 0) return "Unknown";
        string[] units = ["B", "KB", "MB", "GB", "TB"];
        double size = value;
        var unit = 0;
        while (size >= 1024 && unit < units.Length - 1) { size /= 1024; unit++; }
        return unit == 0 ? $"{value} B" : $"{size:0.0} {units[unit]}";
    }

    public static string Duration(long s) =>
        s >= 3600 ? $"{s / 3600}h {s % 3600 / 60}m"
        : s >= 60 ? $"{s / 60}m {s % 60}s"
        : $"{s}s";
}

public sealed class DownloadRow(DownloadItem item) : ObservableObject
{
    public DownloadItem Item { get; } = item;
    public string FileName => Item.FileName;
    public string Category => Item.Category;
    public string Size => Format.Bytes(Item.TotalBytes);
    public string Downloaded => Format.Bytes(Item.DownloadedBytes);
    public double Progress => Item.Status == DownloadStatus.Completed ? 100
        : Item.TotalBytes > 0 ? 100.0 * Item.DownloadedBytes / Item.TotalBytes : 0;
    public string Percent => $"{Progress:0}%";
    public string Speed => Item.BytesPerSecond > 0 ? Format.Bytes(Item.BytesPerSecond) + "/s" : "";
    public string Eta => Item.BytesPerSecond > 0 && Item.TotalBytes > 0
        ? Format.Duration(Math.Max(0, Item.TotalBytes - Item.DownloadedBytes) / Item.BytesPerSecond)
        : "";
    public int Connections => Item.ActiveConnections;
    public string Status => Item.Status switch
    {
        DownloadStatus.Failed => "Failed: " + Item.Error,
        DownloadStatus.Scheduled => $"Starts {Item.StartAt:dd MMM HH:mm}",
        var s => s.ToString()
    };
    public string Date => Item.Added.ToString("dd MMM HH:mm");
}
