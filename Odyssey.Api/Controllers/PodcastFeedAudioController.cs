using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Odyssey.Core.Internet.News.Podcasts;
using Odyssey.Dtos.Authorization;
using Odyssey.Dtos.Internet;

namespace Odyssey.Api.Controllers;

/// <summary>
/// "Download all episodes" of one podcast feed: queues a server download for every episode whose audio is not on the
/// server or whose download failed. Both endpoints are <c>podcast-audio.create</c>, the claim of a one-episode download.
/// A feed that is not a podcast, or is pending deletion, is a <c>404</c>. No endpoint takes or returns a URL or a path.
/// </summary>
[ApiController]
[Route("api/news-feeds/{id:guid}/podcast-audio/download-all")]
public sealed class PodcastFeedAudioController(PodcastEpisodeService episodes) : ControllerBase
{
    [HttpGet]
    [Authorize(Policy = PermissionClaims.PodcastAudioCreate)]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(PodcastBulkDownloadPreview))]
    [ProducesResponseType(StatusCodes.Status404NotFound, Type = typeof(ProblemDetails))]
    [ProducesResponseType(StatusCodes.Status503ServiceUnavailable, Type = typeof(ProblemDetails))]
    [EndpointSummary("How many episodes of the podcast feed a download-all would queue, and their declared size.")]
    public async Task<IActionResult> Preview([FromRoute] Guid id, CancellationToken cancellationToken = default) =>
        await episodes.BulkDownloadPreviewAsync(id, cancellationToken) is { } preview ? Ok(preview) : NotFound(id);

    [HttpPost]
    [Authorize(Policy = PermissionClaims.PodcastAudioCreate)]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(PodcastBulkDownloadResult))]
    [ProducesResponseType(StatusCodes.Status404NotFound, Type = typeof(ProblemDetails))]
    [ProducesResponseType(StatusCodes.Status422UnprocessableEntity, Type = typeof(ProblemDetails))]
    [ProducesResponseType(StatusCodes.Status503ServiceUnavailable, Type = typeof(ProblemDetails))]
    [ProducesResponseType(StatusCodes.Status507InsufficientStorage, Type = typeof(ProblemDetails))]
    [EndpointSummary("Queue a server download of every episode of the podcast feed not yet on the server. No body.")]
    public async Task<IActionResult> RequestAll([FromRoute] Guid id, CancellationToken cancellationToken = default)
    {
        if (User.ActingUserId() is not { } userId)
        {
            return this.MissingUserProblem();
        }

        return await episodes.RequestAllAsync(id, userId, cancellationToken) is { } result ? Ok(result) : NotFound(id);
    }

    private ObjectResult NotFound(Guid id) => this.NotFoundProblem($"Podcast feed {id} was not found.");
}
