namespace Odyssey.Dtos.Internet;

/// <summary>
/// The numbers bounding a news feed's uploaded image (issue #647 §6), plus what the crop writes. The same values as
/// <see cref="Journal.ContactAvatarLimits"/> by decision: a feed image is the same file type and size as a contact image.
///
/// <para>
/// They live in <c>Odyssey.Dtos</c> so the server and the WASM crop dialog name the same symbols. <b>Never write one of
/// these numbers as a literal at a call site</b> (<c>UploadCapSourceTests</c>). The effective byte cap is
/// <c>min(global upload cap, <see cref="MaxImageBytes"/>)</c>: a surface may tighten the instance-wide cap, never loosen it.
/// </para>
///
/// <para>
/// <b>Boundedness is what licenses the <c>news-feeds.update</c> gate</b> (§7.2): ≤ 2 MiB, three still image types,
/// magic-checked, ≤ 1024², non-animated, metadata-stripped and re-validated, a server-generated name, one row per feed.
/// Widening any of these re-opens the claim question.
/// </para>
/// </summary>
public static class NewsFeedCustomImageLimits
{
    /// <summary>The stored image's own byte cap, before it is tightened against the global upload cap.</summary>
    public const long MaxImageBytes = 2 * 1024 * 1024;

    /// <summary>The same cap in whole megabytes, for <c>TightenTo</c> and the dialog's hint.</summary>
    public const int MaxImageMegabytes = (int)(MaxImageBytes / (1024 * 1024));

    /// <summary>The stored image's pixel-dimension cap, on both axes. Authoritative, server-side.</summary>
    public const int MaxImageDimension = 1024;

    /// <summary>What the crop dialog will open, in the browser only.</summary>
    public const long MaxSourceBytes = 20 * 1024 * 1024;

    /// <summary>The source's pixel-dimension cap, in the browser only.</summary>
    public const int MaxSourceDimension = 8192;

    /// <summary>The square canvas the crop renders to, on both axes.</summary>
    public const int OutputDimension = 512;

    /// <summary>
    /// The MIME allow-list. No GIF (animation) and no SVG (active content): these bytes are served <i>inline</i>.
    /// </summary>
    public static readonly IReadOnlyList<string> AllowedContentTypes = ["image/png", "image/jpeg", "image/webp"];

    /// <summary>How the accepted types are named in user-visible text.</summary>
    public const string TypeLabel = "PNG, JPEG or WebP";

    /// <summary>Whether a declared or stored content type is legal here. The read path asks this before any <c>304</c>.</summary>
    public static bool IsAllowedContentType(string? contentType) =>
        contentType is not null && AllowedContentTypes.Contains(contentType);

    /// <summary>
    /// The allow-list member equal to <paramref name="contentType"/>, so a response's <c>Content-Type</c> is always a
    /// constant and never the stored column echoed back; <c>null</c> when it is not on the list.
    /// </summary>
    public static string? CanonicalContentType(string? contentType) =>
        AllowedContentTypes.FirstOrDefault(t => string.Equals(t, contentType, StringComparison.Ordinal));

    /// <summary>The file extension for a <b>validated</b> content type.</summary>
    public static string ExtensionFor(string contentType) => contentType switch
    {
        "image/png" => ".png",
        "image/webp" => ".webp",
        _ => ".jpg",
    };
}
