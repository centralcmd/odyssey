using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Odyssey.Core.Internet.News.Podcasts;
using Odyssey.Dtos.Authorization;
using Odyssey.Dtos.Internet;

namespace Odyssey.Api.Controllers;

/// <summary>
/// "Mark all seen" for one podcast feed: clears the new flag on every episode of the feed in one bulk update. It is
/// <c>news.update</c>, the claim of the one-episode <c>PUT /api/podcast-episodes/{id}/new-state</c>. A feed that is not a
/// podcast, or is pending deletion, is a <c>404</c>.
/// </summary>
[ApiController]
[Route("api/news-feeds/{id:guid}/podcast-episodes/mark-seen")]
public sealed class PodcastFeedEpisodesController(PodcastEpisodeService episodes) : ControllerBase
{
    [HttpPost]
    [Authorize(Policy = PermissionClaims.NewsUpdate)]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(PodcastMarkSeenResult))]
    [ProducesResponseType(StatusCodes.Status404NotFound, Type = typeof(ProblemDetails))]
    [ProducesResponseType(StatusCodes.Status503ServiceUnavailable, Type = typeof(ProblemDetails))]
    [EndpointSummary("Mark every episode of the podcast feed seen. No body.")]
    public async Task<IActionResult> MarkSeen([FromRoute] Guid id, CancellationToken cancellationToken = default) =>
        await episodes.MarkFeedSeenAsync(id, cancellationToken) is { } result
            ? Ok(result)
            : this.NotFoundProblem($"Podcast feed {id} was not found.");
}
