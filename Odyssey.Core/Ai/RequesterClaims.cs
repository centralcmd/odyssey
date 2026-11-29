using Microsoft.EntityFrameworkCore;
using Odyssey.Context;
using Odyssey.Dtos.Authorization;

namespace Odyssey.Core.Ai;

/// <summary>
/// What the requester of a consented AI request holds right now, read from the database rather than a cookie (issue
/// #602 §3 step 7, S7). Shared by every worker that re-checks a request before it sends: recipe import and the news AI
/// extraction (issue #605 §3 step 4), so neither references the other.
/// </summary>
public static class RequesterClaims
{
    /// <summary>
    /// The subset of <paramref name="claims"/> the user holds through a role or directly; empty when the user is gone
    /// or administratively disabled (a transient lockout does not stop a consented request).
    /// </summary>
    public static async Task<IReadOnlySet<string>> HeldAsync(
        OdysseyContext context, string? userId, IReadOnlyCollection<string> claims, CancellationToken cancellationToken)
    {
        var held = new HashSet<string>(StringComparer.Ordinal);
        if (userId is null)
        {
            return held;
        }

        var user = await context.Users.AsNoTracking()
            .Where(u => u.Id == userId)
            .Select(u => new { u.LockoutEnd })
            .FirstOrDefaultAsync(cancellationToken);
        if (user is null || user.LockoutEnd == AccountLockout.DisabledLockoutEnd)
        {
            return held;
        }

        var viaRoles = await (
                from userRole in context.UserRoles
                where userRole.UserId == userId
                join roleClaim in context.RoleClaims on userRole.RoleId equals roleClaim.RoleId
                where roleClaim.ClaimType == PermissionClaims.Type && claims.Contains(roleClaim.ClaimValue!)
                select roleClaim.ClaimValue!)
            .ToListAsync(cancellationToken);
        var direct = await context.UserClaims
            .Where(c => c.UserId == userId && c.ClaimType == PermissionClaims.Type && claims.Contains(c.ClaimValue!))
            .Select(c => c.ClaimValue!)
            .ToListAsync(cancellationToken);
        held.UnionWith(viaRoles);
        held.UnionWith(direct);
        return held;
    }
}
