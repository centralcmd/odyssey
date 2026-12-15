using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Options;
using Odyssey.Context;

namespace Odyssey.Api.Identity;

/// <summary>
/// Keeps the caller's own session alive across a security-stamp rotation that <c>POST /manage/2fa</c> performs.
/// </summary>
/// <remarks>
/// <para>
/// <c>MapIdentityApi</c>'s <c>/manage/2fa</c> rotates the stamp whenever it creates an authenticator key — on the
/// first read of a user who has none (the Account page reads the 2FA status on load) and on a key reset — and
/// whenever it turns 2FA on or off. It never re-issues the caller's cookie, so with
/// <c>SecurityStampValidatorOptions.ValidationInterval</c> at one minute the user who merely opened the Account
/// page was signed out a minute later. This re-issues the caller's cookie against the new stamp, as
/// <c>AccountSecurityController</c> does after a password or email change. Every OTHER session of the user still
/// holds the old stamp and is still revoked at its next revalidation.
/// </para>
/// <para>
/// The refresh happens only when the request itself rotated the stamp of a session that was current when the
/// request began. A session revoked elsewhere (an administrator's disable, a password change on another device)
/// still authenticates until its next revalidation; refreshing on "the stamp differs" alone would let one call to
/// <c>/manage/2fa</c> in that window revive it.
/// </para>
/// <para>
/// Attached to the one route, not the whole group, for the reason <see cref="PasswordResetLogging"/> gives.
/// </para>
/// </remarks>
public static class TwoFactorSessionRefresh
{
    /// <summary>The <c>MapIdentityApi</c> route this filter attaches to.</summary>
    public const string TwoFactorRoute = "/manage/2fa";

    /// <summary>
    /// Attaches the refresh to <see cref="TwoFactorRoute"/> within an already-mapped Identity group, marking the
    /// endpoint with <see cref="TwoFactorSessionRefreshMetadata"/> so
    /// <see cref="ValidateTwoFactorSessionRefresh"/> can confirm afterwards that it landed.
    /// </summary>
    public static TBuilder RefreshSessionAfterTwoFactorChange<TBuilder>(this TBuilder builder)
        where TBuilder : IEndpointConventionBuilder
    {
        builder.Add(endpointBuilder =>
        {
            if (endpointBuilder is not RouteEndpointBuilder route ||
                !string.Equals(route.RoutePattern.RawText, TwoFactorRoute, StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            endpointBuilder.Metadata.Add(TwoFactorSessionRefreshMetadata.Instance);
            route.FilterFactories.Add((_, next) => async context =>
            {
                var http = context.HttpContext;
                var users = http.RequestServices.GetRequiredService<UserManager<ApplicationUser>>();
                var stampClaimType = http.RequestServices.GetRequiredService<IOptions<IdentityOptions>>()
                    .Value.ClaimsIdentity.SecurityStampClaimType;

                var before = await users.GetUserAsync(http.User);
                var stampBefore = before is null ? null : await users.GetSecurityStampAsync(before);
                var sessionWasCurrent = stampBefore is not null
                    && string.Equals(http.User.FindFirst(stampClaimType)?.Value, stampBefore, StringComparison.Ordinal);

                var result = await next(context);

                if (sessionWasCurrent && await users.GetUserAsync(http.User) is { } after
                    && !string.Equals(await users.GetSecurityStampAsync(after), stampBefore, StringComparison.Ordinal))
                {
                    // The handler's result has not executed yet, so the re-issued cookie still reaches this response.
                    await http.RequestServices.GetRequiredService<SignInManager<ApplicationUser>>().RefreshSignInAsync(after);
                }

                return result;
            });
        });

        return builder;
    }

    /// <summary>
    /// Reports at startup if no built endpoint carries <see cref="TwoFactorSessionRefreshMetadata"/>, i.e. if
    /// <c>MapIdentityApi</c> renamed the route and a first visit to the Account page signs the user out again.
    /// </summary>
    public static void ValidateTwoFactorSessionRefresh(IEnumerable<Endpoint> endpoints, ILogger logger)
    {
        if (endpoints.Any(endpoint => endpoint.Metadata.GetMetadata<TwoFactorSessionRefreshMetadata>() is not null))
        {
            return;
        }

        logger.LogError(
            "Identity route {Route} was not found, so a 2FA change will sign the caller out at the next security-stamp "
            + "revalidation — check whether MapIdentityApi renamed it.", TwoFactorRoute);
    }
}

/// <summary>
/// Endpoint metadata marking the endpoint the 2FA session refresh was attached to; a filter factory leaves no other
/// trace on the built endpoint (see <see cref="PasswordResetLoggingMetadata"/>).
/// </summary>
public sealed class TwoFactorSessionRefreshMetadata
{
    public static readonly TwoFactorSessionRefreshMetadata Instance = new();

    private TwoFactorSessionRefreshMetadata() { }
}
