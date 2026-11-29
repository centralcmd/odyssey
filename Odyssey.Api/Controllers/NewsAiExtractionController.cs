using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Odyssey.Core.Internet.News.Extraction;
using Odyssey.Dtos.Authorization;
using Odyssey.Dtos.Internet;

namespace Odyssey.Api.Controllers;

/// <summary>
/// AI full-article extraction's disclosure (issue #605 §5.6). Its own root, so it can never be confused with an article
/// route. Gated on <c>news.extract-ai</c>; every response carries <c>Cache-Control: no-store</c>
/// (<see cref="NoStoreAttribute"/>), like the recipe-import options.
/// </summary>
[ApiController]
[Route("api/news-ai-extraction")]
[Authorize(Policy = PermissionClaims.NewsExtractAi)]
[NoStore]
public sealed class NewsAiExtractionController(NewsAiExtractionService service) : ControllerBase
{
    [HttpGet("options")]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(NewsAiExtractionOptions))]
    [EndpointSummary("The processor disclosure, the server-rendered consent sentence and version, the on/off state and today's remaining AI extractions.")]
    public async Task<IActionResult> GetOptions(CancellationToken cancellationToken = default) =>
        Ok(await service.GetOptionsAsync(cancellationToken));
}
