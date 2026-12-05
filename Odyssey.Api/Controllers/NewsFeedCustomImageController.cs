using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Net.Http.Headers;
using Odyssey.Core.Internet.News.CustomImages;
using Odyssey.Core.Internet.News.Reading;
using Odyssey.Dtos.Authorization;
using Odyssey.Dtos.Internet;

namespace Odyssey.Api.Controllers;

/// <summary>
/// A news feed's one uploaded image (issue #647 §5), a sub-resource under <c>api/news-feeds</c> along the
/// <c>ContactAvatarController</c> split. The read is <c>news.read</c>; the writes are <c>news-feeds.update</c>, which the
/// image's BOUNDEDNESS licenses (≤ 2 MiB, three still types, magic-checked, ≤ 1024², non-animated, stripped and
/// re-validated, a server-generated name, one row per feed). That is an invariant: widening any of it re-opens the claim
/// question. The write takes BYTES, never a file id or stored-object id. An archived feed is accepted, as on
/// <c>PUT /api/news-feeds/{id}</c> and the contact image (§5.4a).
/// </summary>
[ApiController]
[Route("api/news-feeds")]
public sealed class NewsFeedCustomImageController(NewsFeedCustomImageService images, NewsFeedService feeds) : ControllerBase
{
    /// <summary>The one multipart part the upload reads.</summary>
    private const string FilePartName = "file";

    private bool CanManage => User.HasPermission(PermissionClaims.NewsFeedsUpdate);

    [HttpGet("{id:guid}/custom-image", Name = "GetNewsFeedCustomImage")]
    [Authorize(Policy = PermissionClaims.NewsRead)]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status304NotModified)]
    [ProducesResponseType(StatusCodes.Status404NotFound, Type = typeof(ProblemDetails))]
    [ProducesResponseType(StatusCodes.Status503ServiceUnavailable, Type = typeof(ProblemDetails))]
    [EndpointSummary("Stream a news feed's uploaded image.")]
    [EndpointDescription(@"404 when the feed does not exist or is being deleted, has no uploaded image, or its stored content
type is not a permitted feed image; the four are not told apart. Served inline with a strong ETag and no-cache, so a
replaced or removed image is never served from a stale cache. Never the fetched show artwork, which stays on
GET /api/podcast-artwork/{id}/content.")]
    public async Task<IActionResult> Get([FromRoute] Guid id, CancellationToken cancellationToken = default)
    {
        // Metadata only, and the allow-list is checked inside before any 304.
        if (await images.GetDescriptorAsync(id, cancellationToken) is not { } descriptor)
        {
            return NotFoundImage(id);
        }

        ApplyImageHeaders(descriptor.ContentType);
        var etag = new EntityTagHeaderValue($"\"{descriptor.Sha256Hex}\"");
        if (IfNoneMatches(etag))
        {
            // The same headers as the 200, and the stored object is never opened.
            Response.Headers.ETag = etag.ToString();
            return StatusCode(StatusCodes.Status304NotModified);
        }

        if (await images.OpenAsync(descriptor, cancellationToken) is not { } content)
        {
            return NotFoundImage(id);
        }

        return File(content.Content, descriptor.ContentType, lastModified: null, entityTag: etag, enableRangeProcessing: true);
    }

    [HttpPost("{id:guid}/custom-image", Name = "PostNewsFeedCustomImage")]
    [Authorize(Policy = PermissionClaims.NewsFeedsUpdate)]
    [EnableRateLimiting(FileUploadRateLimiting.UploadPolicy)]
    [Consumes("multipart/form-data")]
    // The transport gate resolves the GLOBAL cap (plus envelope headroom), not this surface's min: it is the coarse gate,
    // and the action's own check is the binding one. Not [UploadSizeLimit]: under it the multipart reader refuses a file
    // just over a LOWERED admin cap inside model binding, a 400 with no cap in it, where §5.2 promises a 413 naming the
    // cap in force (the photo upload's precedent, #428 §5.1).
    [UploadTransportLimit]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(ExistingNewsFeed))]
    [ProducesResponseType(StatusCodes.Status400BadRequest, Type = typeof(ProblemDetails))]
    [ProducesResponseType(StatusCodes.Status403Forbidden, Type = typeof(ProblemDetails))]
    [ProducesResponseType(StatusCodes.Status404NotFound, Type = typeof(ProblemDetails))]
    [ProducesResponseType(StatusCodes.Status409Conflict, Type = typeof(ProblemDetails))]
    [ProducesResponseType(StatusCodes.Status413PayloadTooLarge, Type = typeof(ProblemDetails))]
    [ProducesResponseType(StatusCodes.Status429TooManyRequests, Type = typeof(ProblemDetails))]
    [ProducesResponseType(StatusCodes.Status503ServiceUnavailable, Type = typeof(ProblemDetails))]
    [ProducesResponseType(StatusCodes.Status507InsufficientStorage, Type = typeof(ProblemDetails))]
    [EndpointSummary("Set or replace a news feed's uploaded image.")]
    [EndpointDescription(@"Takes the image BYTES as multipart/form-data in exactly one part named 'file'; nothing else is read
— no file name, description or id. PNG, JPEG or WebP, magic bytes checked, at most 1024 x 1024, not animated; stripped of
all embedded metadata and re-validated before storage. Over min(global upload cap, 2 MB) is 413. Bytes identical to the
current image change nothing. The previous image is released in the same save. Returns the updated feed, whose
customImageVersion keys the image URL.")]
    public async Task<IActionResult> Post([FromRoute] Guid id, IFormFile? file, CancellationToken cancellationToken = default)
    {
        // Exactly one file part, named `file`: the bound parameter alone would silently take the first of two.
        var parts = Request.Form.Files;
        if (file is null || parts.Count != 1 || !string.Equals(parts[0].Name, FilePartName, StringComparison.Ordinal) || file.Length == 0)
        {
            throw NewsErrors.CustomImageInvalid("Send exactly one image file, in a part named 'file'.");
        }

        var effectiveMaxBytes = await images.GetEffectiveMaxBytesAsync(cancellationToken);
        if (file.Length > effectiveMaxBytes)
        {
            // Before the body is buffered, naming the cap actually in force.
            throw NewsErrors.CustomImageTooLarge(effectiveMaxBytes);
        }

        // UploadedByUserId is a real key to AspNetUsers, so only a real id may be stored.
        if (User.ActingUserId() is not { } userId)
        {
            return this.MissingUserProblem();
        }

        var bytes = new byte[file.Length];
        await using (var stream = file.OpenReadStream())
        {
            await stream.ReadExactlyAsync(bytes, cancellationToken);
        }

        var outcome = await images.UploadAsync(id, bytes, file.ContentType, userId, cancellationToken);
        if (outcome == NewsFeedCustomImageUploadOutcome.FeedNotFound)
        {
            return NotFoundFeed(id);
        }

        return await feeds.GetAsync(id, CanManage, cancellationToken) is { } feed ? Ok(feed) : NotFoundFeed(id);
    }

    [HttpDelete("{id:guid}/custom-image", Name = "DeleteNewsFeedCustomImage")]
    [Authorize(Policy = PermissionClaims.NewsFeedsUpdate)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status403Forbidden, Type = typeof(ProblemDetails))]
    [ProducesResponseType(StatusCodes.Status404NotFound, Type = typeof(ProblemDetails))]
    [ProducesResponseType(StatusCodes.Status409Conflict, Type = typeof(ProblemDetails))]
    [EndpointSummary("Remove a news feed's uploaded image.")]
    [EndpointDescription(@"The image leaves every endpoint at once; its bytes are deleted after the store's deletion grace. The
feed itself is unchanged and falls back to its podcast artwork, else its glyph. 404 when the feed does not exist, is being
deleted, or has no uploaded image.")]
    public async Task<IActionResult> Delete([FromRoute] Guid id, CancellationToken cancellationToken = default)
    {
        if (!await images.RemoveAsync(id, User.ActingUserId(), cancellationToken))
        {
            return NotFoundImage(id);
        }

        return NoContent();
    }

    /// <summary>
    /// The inline-served headers, the contact image's set: <c>nosniff</c>, a sandboxing CSP so opening the URL directly runs
    /// nothing, <c>Cross-Origin-Resource-Policy: same-site</c> (CORP compares the port, and the dev client is on another
    /// one), and <c>private, no-cache</c>, which makes revalidation the hot path and a removal immediate. The content type
    /// is the allow-list constant the descriptor carries.
    /// </summary>
    private void ApplyImageHeaders(string contentType)
    {
        Response.Headers.XContentTypeOptions = "nosniff";
        Response.Headers.ContentDisposition = "inline";
        Response.Headers.ContentSecurityPolicy = "default-src 'none'; sandbox";
        Response.Headers["Cross-Origin-Resource-Policy"] = "same-site";
        Response.Headers.CacheControl = "private, no-cache";
        Response.ContentType = contentType;
    }

    private bool IfNoneMatches(EntityTagHeaderValue etag)
    {
        var candidates = Request.GetTypedHeaders().IfNoneMatch;
        if (candidates is null || candidates.Count == 0)
        {
            return false;
        }

        foreach (var candidate in candidates)
        {
            if (candidate.Equals(EntityTagHeaderValue.Any) || candidate.Compare(etag, useStrongComparison: true))
            {
                return true;
            }
        }

        return false;
    }

    private ObjectResult NotFoundImage(Guid id) => this.NotFoundProblem($"News feed {id} has no image.");

    private ObjectResult NotFoundFeed(Guid id) => this.NotFoundProblem($"News feed {id} was not found.");
}
