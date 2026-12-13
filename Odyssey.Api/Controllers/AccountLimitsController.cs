using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Odyssey.Core.Finance;
using Odyssey.Dtos.Application;

namespace Odyssey.Api.Controllers;

/// <summary>
/// The effective per-account limits (issue #434 key 15), for any authenticated caller — no permission claim,
/// mirroring <see cref="UploadLimitsController"/> and <see cref="ImportLimitsController"/>. The Accounts page's smart-tag section needs
/// the real number both to pre-check an add and to name the limit in its message, and it is used by roles
/// that hold no system-settings claim, so the endpoint cannot sit behind <c>accounts.read</c>. The degraded-read
/// rule and the case against an aggregate endpoint are on <see cref="LimitsControllerBase"/>.
/// </summary>
[ApiController]
[Route("api/account-limits")]
[Authorize]
public sealed class AccountLimitsController(IAccountLimitsLookup lookup) : LimitsControllerBase
{
    [HttpGet]
    [ProducesResponseType(StatusCodes.Status200OK, Type = typeof(AccountLimitsDto))]
    [ProducesResponseType(StatusCodes.Status503ServiceUnavailable, Type = typeof(ProblemDetails))]
    [EndpointSummary("The effective per-account limits for the Accounts page.")]
    public async Task<IActionResult> Get(CancellationToken cancellationToken)
    {
        var limits = await lookup.GetAsync(cancellationToken);
        return Serve(limits.IsDegraded, "account",
            () => new AccountLimitsDto { MaxSmartTagsPerAccount = limits.MaxSmartTagsPerAccount });
    }
}
