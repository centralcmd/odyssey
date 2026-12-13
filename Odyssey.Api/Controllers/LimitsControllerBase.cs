using Microsoft.AspNetCore.Mvc;

namespace Odyssey.Api.Controllers;

/// <summary>
/// The shared response rule of the per-area, claim-free limits endpoints (<see cref="AccountLimitsController"/>,
/// <see cref="ContractLimitsController"/>, <see cref="PropertyLimitsController"/>; issue #718 DU-2). Each
/// subclass keeps its own route, <c>[Authorize]</c>, response types and summary, so the wire contract and
/// the OpenAPI document are per area; only the degraded-read rule lives here.
/// </summary>
/// <remarks>
/// <para>
/// <strong>Why per-area endpoints rather than one aggregate <c>/api/limits</c>.</strong> Considered and
/// rejected. Each has its own cache key, its own eviction trigger and its own degraded posture;
/// collapsing them means any settings save evicts all of them, and one concern's degraded read would
/// <c>503</c> an endpoint the other callers need.
/// </para>
/// <para>
/// <strong>Read exposure.</strong> Each serves exactly one integer, and an instance-wide policy one: not
/// personal data, not per-user, and revealing nothing about any record, tag or transaction — which is why
/// they can be claim-free without eroding the area's read claim.
/// </para>
/// </remarks>
public abstract class LimitsControllerBase : ControllerBase
{
    /// <summary>
    /// <c>200</c> with the DTO, or a <c>503</c> problem when the read is degraded.
    /// </summary>
    /// <remarks>
    /// A degraded read must never be presented as configuration. The add PATH still enforces the degraded
    /// number — it is the more conservative one, so enforcement keeps working — but this read-only display
    /// surface fails closed rather than telling the client a cap the administrator never set.
    ///
    /// An ABSENT row is not degraded: it resolves to the compiled default and returns 200. Treating absent
    /// as degraded 503s every database whose settings rows have not been seeded.
    /// </remarks>
    /// <param name="isDegraded">Whether the lookup served a fallback rather than configuration.</param>
    /// <param name="area">The area's noun for the problem detail, e.g. <c>"account"</c>.</param>
    /// <param name="toDto">Builds the response body; called only for a healthy read.</param>
    protected IActionResult Serve<TDto>(bool isDegraded, string area, Func<TDto> toDto)
    {
        if (isDegraded)
        {
            return this.ServiceUnavailableProblem(
                $"The {area} limits are temporarily unavailable while the server recovers a configuration problem.");
        }

        return Ok(toDto());
    }
}
