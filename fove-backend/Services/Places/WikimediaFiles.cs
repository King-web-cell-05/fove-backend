using System.Net;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace fove_backend.Services.Places;

/// <summary>A photo we may show, with the credit its licence asks for.</summary>
internal sealed record CreditedFile(
    string ImageUrl,
    string SourceUrl,
    string Author,
    string License,
    string? LicenseUrl);

/// <summary>What Wikipedia and Wikimedia Commons have in common.</summary>
internal static partial class WikimediaFiles
{
    public const string ImageInfoQuery =
        "iiprop=url%7Cextmetadata&iiurlwidth=640"
        + "&iiextmetadatafilter=Artist%7CLicenseShortName%7CLicenseUrl";

    public static async Task<Page[]> QueryAsync(
        HttpClient http,
        string query,
        CancellationToken cancellationToken)
    {
        var answer = await http.GetFromJsonAsync<Answer>(
            $"w/api.php?action=query&format=json&formatversion=2&{query}",
            JsonSerializerOptions.Web,
            cancellationToken);

        // Without any results there is no "query" at all
        return answer?.Error is null
            ? answer?.Query?.Pages ?? []
            : throw new JsonException("The photo service refused the question.");
    }

    /// <summary>Returns null without a licence, because then we may not show it.</summary>
    public static CreditedFile? Credit(ImageInfo file)
    {
        if (file.Extmetadata?.LicenseShortName?.Value is not { Length: > 0 } license
            || !IsWikimedia(file.Thumburl)
            || !IsWikimedia(file.Descriptionurl))
        {
            return null;
        }

        var author = PlainText(file.Extmetadata.Artist?.Value);
        var licenseUrl = file.Extmetadata.LicenseUrl?.Value;
        return new CreditedFile(
            file.Thumburl!,
            file.Descriptionurl!,
            author.Length > 0 ? author : "Unknown author",
            license,
            IsHttps(licenseUrl) ? licenseUrl : null);
    }

    public static bool IsPhoto(string file) =>
        Path.GetExtension(file).ToLowerInvariant() is ".jpg" or ".jpeg"
        && !NotAPlace().IsMatch(file);

    private static bool IsHttps(string? url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps;

    private static bool IsWikimedia(string? url) =>
        IsHttps(url) && new Uri(url!).Host.EndsWith(".wikimedia.org", StringComparison.Ordinal);

    // The author is sent as HTML. Only the text of it leaves this class.
    private static string PlainText(string? html)
    {
        var text = WebUtility.HtmlDecode(Tag().Replace(html ?? "", "")).Trim();
        return text.Length > 80 ? $"{text[..80]}…" : text;
    }

    [GeneratedRegex("<[^>]*>")]
    private static partial Regex Tag();

    [GeneratedRegex(
        @"(^|[^a-z])(map|logo|emblem|seal|flag|coat|crest|badge|plaque|portrait)([^a-z]|$)",
        RegexOptions.IgnoreCase)]
    private static partial Regex NotAPlace();

    private sealed record Answer(Result? Query, JsonElement? Error);

    private sealed record Result(Page[]? Pages);

    public sealed record Page(
        string Title,
        int Index,
        string? Pageimage,
        Coordinate[]? Coordinates,
        ImageInfo[]? Imageinfo);

    public sealed record Coordinate(double Lat, double Lon);

    public sealed record ImageInfo(
        string? Thumburl,
        string? Descriptionurl,
        Metadata? Extmetadata);

    public sealed record Metadata(
        [property: JsonPropertyName("Artist")] Text? Artist,
        [property: JsonPropertyName("LicenseShortName")] Text? LicenseShortName,
        [property: JsonPropertyName("LicenseUrl")] Text? LicenseUrl);

    public sealed record Text(string? Value);
}
