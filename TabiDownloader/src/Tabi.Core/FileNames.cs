namespace Tabi.Core;

public static class FileNames
{
    // Windows rules are applied on every OS so behaviour is predictable.
    private const string Illegal = "<>:\"/\\|?*";
    private static readonly string[] Reserved =
        ["CON", "PRN", "AUX", "NUL", "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
         "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9"];

    public static string Sanitize(string? name)
    {
        var chars = (name ?? "").Select(c => c < 32 || Illegal.Contains(c) ? '_' : c).ToArray();
        var clean = new string(chars).Trim().TrimEnd('.', ' ');
        if (clean.Length == 0 || clean is "." or "..") return "download";
        if (Reserved.Contains(clean.Split('.')[0].TrimEnd(), StringComparer.OrdinalIgnoreCase)) clean = "_" + clean;
        if (clean.Length > 180)
        {
            var ext = Path.GetExtension(clean);
            if (ext.Length > 20) ext = "";
            clean = clean[..(180 - ext.Length)] + ext;
        }
        return clean;
    }

    public static string FromUrl(Uri uri) => Sanitize(Uri.UnescapeDataString(uri.Segments[^1].Trim('/')));

    /// <summary>Returns "name (2).ext" and so on until neither a file nor a reserved name collides.</summary>
    public static string MakeUnique(string folder, string name, ISet<string> taken)
    {
        var stem = Path.GetFileNameWithoutExtension(name);
        var ext = Path.GetExtension(name);
        var candidate = name;
        for (var i = 2; File.Exists(Path.Combine(folder, candidate)) || taken.Contains(Path.Combine(folder, candidate)); i++)
            candidate = $"{stem} ({i}){ext}";
        return candidate;
    }

    public static string Category(string name) => Path.GetExtension(name).ToLowerInvariant() switch
    {
        ".mp4" or ".webm" or ".mkv" or ".avi" or ".mov" => "Videos",
        ".mp3" or ".flac" or ".wav" or ".m4a" or ".ogg" => "Music",
        ".exe" or ".msi" or ".apk" or ".msix" => "Applications",
        ".pdf" or ".doc" or ".docx" or ".xls" or ".xlsx" or ".ppt" or ".pptx" or ".txt" => "Documents",
        ".zip" or ".rar" or ".7z" or ".tar" or ".gz" or ".iso" => "Compressed",
        ".jpg" or ".jpeg" or ".png" or ".gif" or ".webp" or ".svg" => "Images",
        _ => "Other"
    };
}
