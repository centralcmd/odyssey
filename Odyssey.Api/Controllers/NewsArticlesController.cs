using System.Globalization;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Net.Http.Headers;
using Odyssey.Api.Identity;
using Odyssey.Core.Internet.News.Extraction;
using Odyssey.Core.Internet.News.Reading;
using Odyssey.Dtos.Authorization;
using Odyssey.Dtos.Internet;

namespace Odyssey.Api.Controllers;

/// <summary>
/// The news articles (issue #470 §5.2). Reads are <c>news.read</c>, the read-state and tag writes <c>news.update</c>.
/// Only the detail, the revisions and the image content touch files, so only they can answer
/// <c>503 news-storage-unavailable</c>. The list is database-only unless it is asked for a <c>textLength</c>; it then
/// reads each item's text file but never answers 503 for one, falling back to the excerpt. A feed pending deletion hides
/// its articles.
/// </summary>
[ApiController]
[Route("api/news-articles")]
public sealed class NewsArticlesController(
    NewsArticleService articles,
    NewsArticleExtractionService extractions,
    NewsAiExtractionService aiExtractions,
    NewsSearchLimiter searchLimiter) : ControllerBase
{
    [HttpGet]
    [Authorize(Policy = PermissionClaims.NewsRead)]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(NewsArticlePage))]
    [ProducesResponseType(StatusCodes.Status400BadRequest, Type = typeof(ProblemDetails))]
    [ProducesResponseType(StatusCodes.Status422UnprocessableEntity, Type = typeof(ProblemDetails))]
    [ProducesResponseType(StatusCodes.Status429TooManyRequests, Type = typeof(ProblemDetails))]
    [ProducesResponseType(StatusCodes.Status503ServiceUnavailable, Type = typeof(ProblemDetails))]
    [EndpointSummary("One page of articles: feeds OR'd, tags OR'd (own or inherited), the lists AND'd; continue with nextCursor. textLength adds each item's text, cut at a word.")]
    public async Task<IActionResult> List([FromQuery] NewsArticlesQueryParams query, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(query.Search))
        {
            return Ok(await articles.ListAsync(query, cancellationToken));
        }

        if (User.ActingUserId() is not { } userId)
        {
            return this.MissingUserProblem();
        }

        using var lease = searchLimiter.TryAcquire(userId, out var retryAfter);
        if (lease is null)
        {
            return SearchLimited(retryAfter);
        }

        return Ok(await articles.ListAsync(query, cancellationToken));
    }

    private ObjectResult SearchLimited(int retryAfter)
    {
        Response.Headers.RetryAfter = retryAfter.ToString(CultureInfo.InvariantCulture);
        return Problem(
            statusCode: StatusCodes.Status429TooManyRequests,
            title: ReasonPhrases.GetReasonPhrase(StatusCodes.Status429TooManyRequests),
            detail: "Too many searches right now; try again shortly.",
            extensions: new Dictionary<string, object?> { ["code"] = NewsErrorCodes.SearchLimited });
    }

    [HttpGet("{id:guid}")]
    [Authorize(Policy = PermissionClaims.NewsRead)]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(NewsArticleDetail))]
    [ProducesResponseType(StatusCodes.Status404NotFound, Type = typeof(ProblemDetails))]
    [ProducesResponseType(StatusCodes.Status503ServiceUnavailable, Type = typeof(ProblemDetails))]
    [EndpointSummary("One article with its body, read from its plain-text file, and its stored images.")]
    public async Task<IActionResult> Get([FromRoute] Guid id, CancellationToken cancellationToken = default) =>
        await articles.GetAsync(id, cancellationToken) is { } article ? Ok(article) : NotFound(id);

    [HttpGet("{id:guid}/revisions")]
    [Authorize(Policy = PermissionClaims.NewsRead)]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(List<NewsArticleRevisionSummary>))]
    [ProducesResponseType(StatusCodes.Status404NotFound, Type = typeof(ProblemDetails))]
    [ProducesResponseType(StatusCodes.Status503ServiceUnavailable, Type = typeof(ProblemDetails))]
    [EndpointSummary("An article's earlier versions, newest first, metadata only.")]
    public async Task<IActionResult> Revisions([FromRoute] Guid id, CancellationToken cancellationToken = default) =>
        await articles.RevisionsAsync(id, cancellationToken) is { } revisions ? Ok(revisions) : NotFound(id);

    [HttpGet("{id:guid}/revisions/{number:int}")]
    [Authorize(Policy = PermissionClaims.NewsRead)]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(NewsArticleRevisionDetail))]
    [ProducesResponseType(StatusCodes.Status404NotFound, Type = typeof(ProblemDetails))]
    [ProducesResponseType(StatusCodes.Status503ServiceUnavailable, Type = typeof(ProblemDetails))]
    [EndpointSummary("One earlier version with its body.")]
    public async Task<IActionResult> Revision([FromRoute] Guid id, [FromRoute] int number, CancellationToken cancellationToken = default) =>
        await articles.RevisionAsync(id, number, cancellationToken) is { } revision
            ? Ok(revision)
            : this.NotFoundProblem($"Revision {number} of news article {id} was not found.");

    /// <remarks>
    /// The order is the spec's (§5.2 item 14): authorise, load the image row with its article and feed, 404 unless it is
    /// <c>Stored</c> and this article's, and only then open the file — so a 503 is answered only after every 404. A
    /// conditional request is answered from the database. Never writes.
    /// </remarks>
    [HttpGet("{id:guid}/images/{imageId:guid}/content")]
    [Authorize(Policy = PermissionClaims.NewsRead)]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status206PartialContent)]
    [ProducesResponseType(StatusCodes.Status304NotModified)]
    [ProducesResponseType(StatusCodes.Status404NotFound, Type = typeof(ProblemDetails))]
    [ProducesResponseType(StatusCodes.Status503ServiceUnavailable, Type = typeof(ProblemDetails))]
    [EndpointSummary("A stored image of an article, with nosniff, CORP same-site, a strong ETag and range processing.")]
    public async Task<IActionResult> ImageContent([FromRoute] Guid id, [FromRoute] Guid imageId, CancellationToken cancellationToken = default)
    {
        if (await articles.ImageAsync(id, imageId, cancellationToken) is not { } descriptor)
        {
            return ImageNotFound(id, imageId);
        }

        Response.Headers.CacheControl = "private, no-cache";
        Response.Headers.XContentTypeOptions = "nosniff";
        // same-site, not same-origin: CORP compares the port too, and the dev stack's client and API differ in it.
        Response.Headers["Cross-Origin-Resource-Policy"] = "same-site";

        var etag = new EntityTagHeaderValue($"\"{descriptor.Sha256Hex}\"");
        if (Request.GetTypedHeaders().IfNoneMatch is { Count: > 0 } ifNoneMatch && ifNoneMatch.Any(t => t.Compare(etag, useStrongComparison: false)))
        {
            Response.Headers.ETag = etag.ToString();
            return StatusCode(StatusCodes.Status304NotModified);
        }

        if (await articles.OpenImageAsync(id, imageId, descriptor, cancellationToken) is not { } content)
        {
            return ImageNotFound(id, imageId);
        }

        Response.Headers.ContentDisposition = "inline";
        return File(content, descriptor.ContentType, lastModified: null, entityTag: etag, enableRangeProcessing: true);
    }

    [HttpPut("{id:guid}/read-state")]
    [Authorize(Policy = PermissionClaims.NewsUpdate)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status400BadRequest, Type = typeof(ProblemDetails))]
    [ProducesResponseType(StatusCodes.Status404NotFound, Type = typeof(ProblemDetails))]
    [EndpointSummary("Mark one article read or unread. Idempotent.")]
    public async Task<IActionResult> SetReadState([FromRoute] Guid id, [FromBody] NewsArticleReadState request, CancellationToken cancellationToken = default) =>
        await articles.SetReadAsync(id, request.IsRead!.Value, cancellationToken) ? NoContent() : NotFound(id);

    [HttpPost("read-state")]
    [Authorize(Policy = PermissionClaims.NewsUpdate)]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(MarkNewsReadResult))]
    [ProducesResponseType(StatusCodes.Status400BadRequest, Type = typeof(ProblemDetails))]
    [EndpointSummary("Set one read state on 1–500 articles; unknown ids change nothing.")]
    public async Task<IActionResult> SetReadStateBulk([FromBody] NewsArticlesReadStateBulk request, CancellationToken cancellationToken = default) =>
        Ok(await articles.SetReadAsync(request, cancellationToken));

    [HttpPost("mark-read")]
    [Authorize(Policy = PermissionClaims.NewsUpdate)]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(MarkNewsReadResult))]
    [ProducesResponseType(StatusCodes.Status400BadRequest, Type = typeof(ProblemDetails))]
    [ProducesResponseType(StatusCodes.Status422UnprocessableEntity, Type = typeof(ProblemDetails))]
    [ProducesResponseType(StatusCodes.Status503ServiceUnavailable, Type = typeof(ProblemDetails))]
    [EndpointSummary("Mark read what the list's filters match, up to the first page's asOfUtc; repeat while hasMore.")]
    [ProducesResponseType(StatusCodes.Status429TooManyRequests, Type = typeof(ProblemDetails))]
    public Task<IActionResult> MarkRead([FromBody] MarkNewsRead request, CancellationToken cancellationToken = default) =>
        MarkAllAsync(request, articles.MarkReadAsync, cancellationToken);

    [HttpPost("mark-unread")]
    [Authorize(Policy = PermissionClaims.NewsUpdate)]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(MarkNewsReadResult))]
    [ProducesResponseType(StatusCodes.Status400BadRequest, Type = typeof(ProblemDetails))]
    [ProducesResponseType(StatusCodes.Status422UnprocessableEntity, Type = typeof(ProblemDetails))]
    [ProducesResponseType(StatusCodes.Status503ServiceUnavailable, Type = typeof(ProblemDetails))]
    [ProducesResponseType(StatusCodes.Status429TooManyRequests, Type = typeof(ProblemDetails))]
    [EndpointSummary("Mark unread what the list's filters match, up to asOfUtc; repeat while hasMore. The mirror of mark-read.")]
    public Task<IActionResult> MarkUnread([FromBody] MarkNewsRead request, CancellationToken cancellationToken = default) =>
        MarkAllAsync(request, articles.MarkUnreadAsync, cancellationToken);

    private async Task<IActionResult> MarkAllAsync(
        MarkNewsRead request, Func<MarkNewsRead, CancellationToken, Task<MarkNewsReadResult>> mark, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(request.Search))
        {
            return Ok(await mark(request, cancellationToken));
        }

        // A search-filtered mark-read runs the same full-text query as a search, so it takes the same limiter.
        if (User.ActingUserId() is not { } userId)
        {
            return this.MissingUserProblem();
        }

        using var lease = searchLimiter.TryAcquire(userId, out var retryAfter);
        if (lease is null)
        {
            return SearchLimited(retryAfter);
        }

        return Ok(await mark(request, cancellationToken));
    }

    [HttpPut("{id:guid}/tags")]
    [Authorize(Policy = PermissionClaims.NewsUpdate)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status400BadRequest, Type = typeof(ProblemDetails))]
    [ProducesResponseType(StatusCodes.Status404NotFound, Type = typeof(ProblemDetails))]
    [ProducesResponseType(StatusCodes.Status422UnprocessableEntity, Type = typeof(ProblemDetails))]
    [EndpointSummary("Replace an article's own tags.")]
    public async Task<IActionResult> SetTags([FromRoute] Guid id, [FromBody] NewsArticleTagsUpdate request, CancellationToken cancellationToken = default) =>
        await articles.SetTagsAsync(id, request, cancellationToken) ? NoContent() : NotFound(id);

    [HttpPut("{id:guid}/tags/{tagId:guid}")]
    [Authorize(Policy = PermissionClaims.NewsUpdate)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status404NotFound, Type = typeof(ProblemDetails))]
    [ProducesResponseType(StatusCodes.Status422UnprocessableEntity, Type = typeof(ProblemDetails))]
    [EndpointSummary("Add one tag to an article. Idempotent; an archived tag is a 422.")]
    public async Task<IActionResult> AddTag([FromRoute] Guid id, [FromRoute] Guid tagId, CancellationToken cancellationToken = default) =>
        await articles.AddTagAsync(id, tagId, cancellationToken) ? NoContent() : TagNotFound(id, tagId);

    [HttpDelete("{id:guid}/tags/{tagId:guid}")]
    [Authorize(Policy = PermissionClaims.NewsUpdate)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status404NotFound, Type = typeof(ProblemDetails))]
    [EndpointSummary("Remove one tag from an article. Idempotent.")]
    public async Task<IActionResult> RemoveTag([FromRoute] Guid id, [FromRoute] Guid tagId, CancellationToken cancellationToken = default) =>
        await articles.RemoveTagAsync(id, tagId, cancellationToken) ? NoContent() : TagNotFound(id, tagId);

    /// <remarks>
    /// Full-article extraction (issue #605 §5.3): one copy and its state, readable by every <c>news.read</c> holder, as
    /// feed text is. <c>404 news-extraction-not-found</c> when no row of that method exists.
    /// </remarks>
    [HttpGet("{id:guid}/extractions/{method}")]
    [Authorize(Policy = PermissionClaims.NewsRead)]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(NewsArticleExtractionDetail))]
    [ProducesResponseType(StatusCodes.Status400BadRequest, Type = typeof(ProblemDetails))]
    [ProducesResponseType(StatusCodes.Status404NotFound, Type = typeof(ProblemDetails))]
    [ProducesResponseType(StatusCodes.Status503ServiceUnavailable, Type = typeof(ProblemDetails))]
    [EndpointSummary("One full-article extraction (standard or ai) with its current copy; poll until its status is terminal.")]
    public async Task<IActionResult> Extraction([FromRoute] Guid id, [FromRoute] string method, CancellationToken cancellationToken = default)
    {
        if (MethodOf(method) is not { } parsed)
        {
            return this.BadRequestProblem("The extraction method is 'standard' or 'ai'.");
        }

        return await articles.ExtractionAsync(id, parsed, cancellationToken) is { } detail ? Ok(detail) : NotFound(id);
    }

    /// <remarks>
    /// Queue a standard extraction (issue #605 §5.4). An already queued or running row is returned and nothing is
    /// enqueued. The worker fetches the page; this request never leaves the API.
    /// </remarks>
    [HttpPost("{id:guid}/extractions/standard")]
    [Authorize(Policy = PermissionClaims.NewsExtract)]
    [EnableRateLimiting(NewsExtractionRateLimiting.StandardPolicy)]
    [ProducesResponseType(StatusCodes.Status202Accepted, Type = typeof(NewsArticleExtractionSummary))]
    [ProducesResponseType(StatusCodes.Status400BadRequest, Type = typeof(ProblemDetails))]
    [ProducesResponseType(StatusCodes.Status404NotFound, Type = typeof(ProblemDetails))]
    [ProducesResponseType(StatusCodes.Status409Conflict, Type = typeof(ProblemDetails))]
    [ProducesResponseType(StatusCodes.Status429TooManyRequests, Type = typeof(ProblemDetails))]
    [EndpointSummary("Queue the standard extraction of the article's linked page; poll the Location until it ends.")]
    public async Task<IActionResult> RequestStandardExtraction(
        [FromRoute] Guid id, [FromBody] NewsStandardExtractionRequest request, CancellationToken cancellationToken = default)
    {
        if (User.ActingUserId() is not { } userId)
        {
            return this.MissingUserProblem();
        }

        var summary = await extractions.RequestStandardAsync(id, request.Trigger!.Value, userId, cancellationToken);
        return summary is null
            ? NotFound(id)
            : Accepted($"/api/news-articles/{id}/extractions/standard", summary);
    }

    /// <remarks>
    /// Queue an AI extraction (issue #605 §5.5). Consent is required every time and the disclosure version must be the
    /// current one (<c>GET /api/news-ai-extraction/options</c>). The worker sends the page's title and text to the
    /// configured processor; this request never leaves the API. Answers <c>503 news-ai-extraction-disabled</c> while the
    /// integration switch is off.
    /// </remarks>
    [HttpPost("{id:guid}/extractions/ai")]
    [Authorize(Policy = PermissionClaims.NewsExtractAi)]
    [EnableRateLimiting(NewsExtractionRateLimiting.AiPolicy)]
    [NoStore]
    [ProducesResponseType(StatusCodes.Status202Accepted, Type = typeof(NewsArticleExtractionSummary))]
    [ProducesResponseType(StatusCodes.Status400BadRequest, Type = typeof(ProblemDetails))]
    [ProducesResponseType(StatusCodes.Status404NotFound, Type = typeof(ProblemDetails))]
    [ProducesResponseType(StatusCodes.Status409Conflict, Type = typeof(ProblemDetails))]
    [ProducesResponseType(StatusCodes.Status429TooManyRequests, Type = typeof(ProblemDetails))]
    [ProducesResponseType(StatusCodes.Status503ServiceUnavailable, Type = typeof(ProblemDetails))]
    [EndpointSummary("Queue the AI extraction of the article's linked page under the caller's consent; poll the Location until it ends.")]
    public async Task<IActionResult> RequestAiExtraction(
        [FromRoute] Guid id, [FromBody] NewsAiExtractionRequest request, CancellationToken cancellationToken = default)
    {
        if (User.ActingUserId() is not { } userId)
        {
            return this.MissingUserProblem();
        }

        var summary = await aiExtractions.RequestAsync(id, request.Consent!.Value, request.DisclosureVersion, userId, cancellationToken);
        return summary is null
            ? NotFound(id)
            : Accepted($"/api/news-articles/{id}/extractions/ai", summary);
    }

    private static NewsExtractionMethod? MethodOf(string method) => method switch
    {
        "standard" => NewsExtractionMethod.Standard,
        "ai" => NewsExtractionMethod.Ai,
        _ => null,
    };

    private ObjectResult NotFound(Guid id) => this.NotFoundProblem($"News article {id} was not found.");

    private ObjectResult ImageNotFound(Guid id, Guid imageId) => this.NotFoundProblem($"Image {imageId} of news article {id} was not found.");

    private ObjectResult TagNotFound(Guid id, Guid tagId) => this.NotFoundProblem($"News article {id} or news tag {tagId} was not found.");
}
