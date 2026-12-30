using System.Text.Json.Serialization;

namespace Tabi.Core;

public enum DownloadStatus { Queued, Scheduled, Downloading, Paused, Completed, Failed }

public sealed class DownloadItem
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Url { get; set; } = "";
    public string Folder { get; set; } = "";
    public string FileName { get; set; } = "";
    public string Category { get; set; } = "Other";
    public int Threads { get; set; } = 8;
    /// <summary>Per-download limit in bytes/second. 0 means unlimited.</summary>
    public long SpeedLimit { get; set; }
    public DateTime Added { get; set; } = DateTime.Now;
    public DateTime? StartAt { get; set; }
    public DateTime? CompletedAt { get; set; }
    public DownloadStatus Status { get; set; } = DownloadStatus.Queued;
    public long TotalBytes { get; set; } = -1;
    public long DownloadedBytes { get; set; }
    public string? Error { get; set; }
    public string? Sha256 { get; set; }
    public string? UserAgent { get; set; }
    public string? Referrer { get; set; }
    /// <summary>yt-dlp format selector. Null means a plain file download.</summary>
    public string? MediaFormat { get; set; }
    public string? AudioFormat { get; set; }

    // Secrets stay in memory only and are never written to the database.
    [JsonIgnore] public string? UserName { get; set; }
    [JsonIgnore] public string? Password { get; set; }
    [JsonIgnore] public string? Cookies { get; set; }

    [JsonIgnore] public long BytesPerSecond { get; set; }
    [JsonIgnore] public int ActiveConnections { get; set; }

    [JsonIgnore] public string FullPath => Path.Combine(Folder, FileName);
    [JsonIgnore] public string PartPath => FullPath + "." + Id.ToString("N")[..8] + ".tabipart";
    [JsonIgnore] public string StatePath => PartPath + ".json";
}

public sealed class AppSettings
{
    public string DefaultFolder { get; set; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
    public int MaxConcurrent { get; set; } = 3;
    public int DefaultThreads { get; set; } = 8;
    /// <summary>Total limit across all downloads, bytes/second. 0 means unlimited.</summary>
    public long GlobalSpeedLimit { get; set; }
    public bool LightTheme { get; set; }
    public bool ShowPopups { get; set; } = true;
}
