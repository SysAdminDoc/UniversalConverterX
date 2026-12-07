using System.Text.Json;

namespace UniversalConverterX.Core.Services;

/// <summary>
/// One file of a model pack that can be fetched on another device.
/// </summary>
/// <param name="Name">File name the pack expects.</param>
/// <param name="Url">Exact download address.</param>
/// <param name="SizeBytes">Pinned size, when the sidecar reports one.</param>
/// <param name="Sha256">Pinned checksum, lower case, when the sidecar reports one.</param>
public sealed record ModelPackFile(string Name, string Url, long? SizeBytes, string? Sha256);

/// <summary>
/// What a sidecar's <c>model_source</c> event says about a model pack: the files
/// to fetch, the license an import accepts and anything to know before
/// downloading (a gated repository, say). Reading it never touches the network.
/// </summary>
public sealed record ModelPackSource(
    string? Model,
    string? License,
    bool Installed,
    IReadOnlyList<ModelPackFile> Files,
    string? Message = null,
    string? TermsUrl = null)
{
    /// <summary>NDJSON event name sidecars use for this record.</summary>
    public const string EventName = "model_source";

    /// <summary>Sum of the pinned sizes, or null when any file has none.</summary>
    public long? TotalBytes =>
        Files.Count > 0 && Files.All(file => file.SizeBytes is not null)
            ? Files.Sum(file => file.SizeBytes!.Value)
            : null;

    /// <summary>
    /// Reads a <c>model_source</c> event. Entries without an absolute http or
    /// https link are dropped, since nothing can fetch them. Returns null when
    /// the payload is not that event or lists no usable file.
    /// </summary>
    public static ModelPackSource? Parse(JsonElement payload)
    {
        if (payload.ValueKind != JsonValueKind.Object
            || !payload.TryGetProperty("event", out var name)
            || name.ValueKind != JsonValueKind.String
            || name.GetString() != EventName
            || !payload.TryGetProperty("files", out var files)
            || files.ValueKind != JsonValueKind.Array)
        {
            return null;
        }

        var parsed = new List<ModelPackFile>();
        foreach (var file in files.EnumerateArray())
        {
            if (file.ValueKind != JsonValueKind.Object)
                continue;

            var url = ReadString(file, "url");
            if (url is null
                || !Uri.TryCreate(url, UriKind.Absolute, out var uri)
                || (uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp))
            {
                continue;
            }

            var fileName = ReadString(file, "name") ?? LastSegment(uri);
            if (string.IsNullOrWhiteSpace(fileName))
                continue;

            long? size = file.TryGetProperty("size_bytes", out var sizeValue)
                && sizeValue.ValueKind == JsonValueKind.Number
                && sizeValue.TryGetInt64(out var bytes)
                && bytes > 0
                    ? bytes
                    : null;

            parsed.Add(new ModelPackFile(fileName, url, size, ReadString(file, "sha256")?.ToLowerInvariant()));
        }

        if (parsed.Count == 0)
            return null;

        var terms = ReadString(payload, "terms_url");
        if (terms is not null
            && (!Uri.TryCreate(terms, UriKind.Absolute, out var termsUri) || termsUri.Scheme != Uri.UriSchemeHttps))
        {
            terms = null;
        }

        return new ModelPackSource(
            ReadString(payload, "model"),
            ReadString(payload, "license"),
            payload.TryGetProperty("installed", out var installed) && installed.ValueKind == JsonValueKind.True,
            parsed,
            ReadString(payload, "message"),
            terms);
    }

    private static string? ReadString(JsonElement element, string property) =>
        element.TryGetProperty(property, out var value)
        && value.ValueKind == JsonValueKind.String
        && !string.IsNullOrWhiteSpace(value.GetString())
            ? value.GetString()
            : null;

    private static string LastSegment(Uri uri) =>
        Uri.UnescapeDataString(uri.AbsolutePath.TrimEnd('/').Split('/')[^1]);
}
