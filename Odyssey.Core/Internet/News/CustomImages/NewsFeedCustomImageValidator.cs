using Odyssey.Core.Imaging;
using Odyssey.Core.Internet.News.Reading;
using Odyssey.Dtos.Internet;

namespace Odyssey.Core.Internet.News.CustomImages;

/// <summary>
/// The feed custom-image surface's policy over the shared still-image pipeline (issue #647 §6, §8). It supplies
/// <see cref="NewsFeedCustomImageLimits"/> and nothing else: the allow-list, magic bytes, container walk, animation
/// rejection, metadata strip and re-validation all live in <see cref="StillImageValidator"/>, where there is exactly one
/// copy of them. No minimum dimension, as for contact images.
/// </summary>
public static class NewsFeedCustomImageValidator
{
    public static readonly StillImagePolicy Policy = new(
        NewsFeedCustomImageLimits.AllowedContentTypes,
        NewsFeedCustomImageLimits.TypeLabel,
        NewsFeedCustomImageLimits.MaxImageDimension,
        "a feed image");

    /// <summary>
    /// Validates, strips and re-validates. A rejection is <c>400 news-feed-custom-image-invalid</c> with the pipeline's own
    /// message, which names the limit or the accepted types and never echoes a file name or any part of the image.
    /// </summary>
    public static ValidatedImage Validate(ReadOnlySpan<byte> bytes, string? declaredContentType, long effectiveMaxBytes)
    {
        try
        {
            return StillImageValidator.Validate(bytes, declaredContentType, effectiveMaxBytes, Policy);
        }
        catch (DomainValidationException ex)
        {
            throw NewsErrors.CustomImageInvalid(ex.Message);
        }
    }
}
