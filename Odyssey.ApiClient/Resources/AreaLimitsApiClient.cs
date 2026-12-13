namespace Odyssey.ApiClient.Resources;

/// <summary>
/// Typed client for one per-area limits endpoint — <c>GET /api/account-limits</c> (issue #434 key 15),
/// <c>/api/contract-limits</c> (#166) or <c>/api/property-limits</c> (#167) — closed over the area's DTO
/// and bound to its route at registration (issue #718 DU-2). Each is open to any authenticated caller, no
/// permission claim, because the smart-tag sections need the cap and are used by roles holding no
/// system-settings claim.
/// </summary>
/// <remarks>
/// A <c>503</c> means the server's read is <b>degraded</b>; it surfaces as an ordinary failed
/// <see cref="ApiResult{T}"/>, so a caller can tell "the cap is N" from "the cap is unknown". The account
/// cache collapses that into its shipped fallback; the contract and property caches report it.
/// </remarks>
/// <typeparam name="TLimits">The area's DTO, e.g. <c>AccountLimitsDto</c>.</typeparam>
public interface IAreaLimitsApiClient<TLimits>
    where TLimits : class
{
    Task<ApiResult<TLimits>> GetAsync(CancellationToken ct = default);
}

/// <inheritdoc cref="IAreaLimitsApiClient{TLimits}" />
public sealed class AreaLimitsApiClient<TLimits>(IOdysseyApi api, string url) : IAreaLimitsApiClient<TLimits>
    where TLimits : class
{
    public Task<ApiResult<TLimits>> GetAsync(CancellationToken ct = default) =>
        api.GetAsync<TLimits>(url, ct);
}
