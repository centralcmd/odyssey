using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Odyssey.Api.Identity;
using Odyssey.Core.Internet.News.Extraction;
using Odyssey.Dtos.Authorization;
using Odyssey.Dtos.Internet;

namespace Odyssey.Api.Controllers;

/// <summary>
/// Whole-feed full-article extraction (a feed's ⋯ Extract full articles): queues the extraction of every article of an
/// article feed that has a link and no request of that method yet, newest first, up to the caller's free queue places
/// (and, for AI, today's remaining AI extractions). Only queues: the worker fetches the pages, as for one article, and
/// each article's copy is read through its own <c>…/extractions/{method}</c>. The claims, rate-limit policies and gates
/// are the one-article endpoints'. A podcast, or a feed pending deletion, is a <c>404</c>. The answer is <c>200</c> with a
/// count, not the one-article <c>202</c> + <c>Location</c>: there is no single resource to poll, and each queued
/// article's state is read through its own extraction endpoint.
/// </summary>
[ApiController]
[Route("api/news-feeds/{id:guid}/extractions")]
public sealed class NewsFeedExtractionsController(
    NewsArticleExtractionService extractions,
    NewsAiExtractionService aiExtractions) : ControllerBase
{
    [HttpPost("standard")]
    [Authorize(Policy = PermissionClaims.NewsExtract)]
    [EnableRateLimiting(NewsExtractionRateLimiting.StandardPolicy)]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(NewsFeedExtractionResult))]
    [ProducesResponseType(StatusCodes.Status404NotFound, Type = typeof(ProblemDetails))]
    [ProducesResponseType(StatusCodes.Status409Conflict, Type = typeof(ProblemDetails))]
    [ProducesResponseType(StatusCodes.Status429TooManyRequests, Type = typeof(ProblemDetails))]
    [ProducesResponseType(StatusCodes.Status503ServiceUnavailable, Type = typeof(ProblemDetails))]
    [EndpointSummary("Queue the standard extraction of the feed's articles not yet extracted; repeat while remainingCount > 0. No body.")]
    public async Task<IActionResult> RequestStandard([FromRoute] Guid id, CancellationToken cancellationToken = default)
    {
        if (User.ActingUserId() is not { } userId)
        {
            return this.MissingUserProblem();
        }

        return await extractions.RequestStandardForFeedAsync(id, userId, cancellationToken) is { } result ? Ok(result) : NotFound(id);
    }

    /// <remarks>
    /// One consent covers every page queued by this request; it is required every time and the disclosure version must
    /// be the current one (<c>GET /api/news-ai-extraction/options</c>). Answers <c>503 news-ai-extraction-disabled</c>
    /// while the integration switch is off and <c>429 news-ai-extraction-daily-cap</c> when no AI extraction is left today.
    /// </remarks>
    [HttpPost("ai")]
    [Authorize(Policy = PermissionClaims.NewsExtractAi)]
    [EnableRateLimiting(NewsExtractionRateLimiting.AiPolicy)]
    [NoStore]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(NewsFeedExtractionResult))]
    [ProducesResponseType(StatusCodes.Status400BadRequest, Type = typeof(ProblemDetails))]
    [ProducesResponseType(StatusCodes.Status404NotFound, Type = typeof(ProblemDetails))]
    [ProducesResponseType(StatusCodes.Status409Conflict, Type = typeof(ProblemDetails))]
    [ProducesResponseType(StatusCodes.Status429TooManyRequests, Type = typeof(ProblemDetails))]
    [ProducesResponseType(StatusCodes.Status503ServiceUnavailable, Type = typeof(ProblemDetails))]
    [EndpointSummary("Queue the AI extraction of the feed's articles not yet AI-extracted, under the caller's consent; repeat while remainingCount > 0.")]
    public async Task<IActionResult> RequestAi([FromRoute] Guid id, [FromBody] NewsAiExtractionRequest request, CancellationToken cancellationToken = default)
    {
        if (User.ActingUserId() is not { } userId)
        {
            return this.MissingUserProblem();
        }

        return await aiExtractions.RequestForFeedAsync(id, request.Consent!.Value, request.DisclosureVersion, userId, cancellationToken) is { } result
            ? Ok(result)
            : NotFound(id);
    }

    private ObjectResult NotFound(Guid id) => this.NotFoundProblem($"News feed {id} was not found, or is not an article feed.");
}
