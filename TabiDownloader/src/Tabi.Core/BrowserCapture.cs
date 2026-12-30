using System.Net.Http.Headers;

namespace Tabi.Core;

/// <summary>A link handed over by the browser extension.</summary>
public sealed record BrowserRequest(string Url, string? FileName = null, string? UserAgent = null, string? Referrer = null, bool Capture = false);

public static class BrowserCapture
{
    /// <summary>
    /// Checks that the app can fetch a browser download without the browser's cookies.
    /// If it cannot (login needed, one-time link), the browser should keep the download.
    /// </summary>
    public static async Task<(bool Ok, string? FileName)> ProbeAsync(BrowserRequest request, CancellationToken ct)
    {
        if (!Uri.TryCreate(request.Url, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https"))
            return (false, null);
        try
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(12) };
            using var message = new HttpRequestMessage(HttpMethod.Get, uri);
            message.Headers.Range = new RangeHeaderValue(0, 0);
            message.Headers.TryAddWithoutValidation("User-Agent", request.UserAgent ?? "TabiDownloader/0.3");
            if (request.Referrer is { Length: > 0 }) message.Headers.TryAddWithoutValidation("Referer", request.Referrer);
            using var response = await http.SendAsync(message, HttpCompletionOption.ResponseHeadersRead, ct);
            var disposition = response.Content.Headers.ContentDisposition;
            var attachment = disposition?.DispositionType == "attachment";
            // A web page where a file was expected usually means a login screen.
            var ok = response.IsSuccessStatusCode
                     && (attachment || response.Content.Headers.ContentType?.MediaType != "text/html");
            var name = disposition?.FileNameStar ?? disposition?.FileName?.Trim('"');
            return (ok, name is { Length: > 0 } ? FileNames.Sanitize(name) : null);
        }
        catch (Exception e) when (e is HttpRequestException or OperationCanceledException or FormatException)
        {
            return (false, null);
        }
    }
}
