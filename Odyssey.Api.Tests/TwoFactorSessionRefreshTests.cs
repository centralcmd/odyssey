using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Odyssey.Api.Tests.Infrastructure;
using Odyssey.Context;
using Xunit;

namespace Odyssey.Api.Tests;

/// <summary>
/// <c>POST /manage/2fa</c> rotates the security stamp when it creates an authenticator key, which the Account page's
/// first read of the 2FA status does. Without a refresh of the caller's cookie, the user who opened that page was
/// signed out at the next revalidation, a minute later in production.
/// </summary>
/// <remarks>
/// The fixture revalidates on every request (zero interval), so "a minute later" is the next request; see
/// <c>DisableRevokesSessionsTests</c> for why that brings the property forward without changing it.
/// </remarks>
public class TwoFactorSessionRefreshTests
{
    private const string Email = "twofactor-refresh@example.com";

    private const string IdentityCookie = ".AspNetCore.Identity.Application";

    [Fact]
    public async Task TheFirstTwoFactorRead_RotatesTheStamp_AndKeepsTheCallersSession()
    {
        await using var factory = new PasswordGateFactory(securityStampValidationInterval: TimeSpan.Zero);
        var user = await factory.CreateUserAsync(Email);
        using var client = await factory.LoginAsync(Email);
        var stampBefore = await SecurityStampAsync(factory, user.Id);

        var read = await client.PostAsJsonAsync("/manage/2fa", new { });

        read.EnsureSuccessStatusCode();
        Assert.NotEqual(stampBefore, await SecurityStampAsync(factory, user.Id));
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/manage/info")).StatusCode);
    }

    [Fact]
    public async Task AKeyReset_KeepsTheCallersSession()
    {
        await using var factory = new PasswordGateFactory(securityStampValidationInterval: TimeSpan.Zero);
        await factory.CreateUserAsync(Email);
        using var client = await factory.LoginAsync(Email);
        (await client.PostAsJsonAsync("/manage/2fa", new { })).EnsureSuccessStatusCode();

        var reset = await client.PostAsJsonAsync("/manage/2fa", new { resetSharedKey = true });

        reset.EnsureSuccessStatusCode();
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/manage/info")).StatusCode);
    }

    /// <summary>The rotation still revokes every other session of the user: only the caller's is re-issued.</summary>
    [Fact]
    public async Task AnotherSessionOfTheSameUser_IsStillRevoked()
    {
        await using var factory = new PasswordGateFactory(securityStampValidationInterval: TimeSpan.Zero);
        await factory.CreateUserAsync(Email);
        using var caller = await factory.LoginAsync(Email);
        using var other = await factory.LoginAsync(Email);

        (await caller.PostAsJsonAsync("/manage/2fa", new { })).EnsureSuccessStatusCode();

        Assert.Equal(HttpStatusCode.OK, (await caller.GetAsync("/manage/info")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await other.GetAsync("/manage/info")).StatusCode);
    }

    /// <summary>
    /// A session whose stamp was already rotated elsewhere still authenticates until its next revalidation (the
    /// production default here). A call to <c>/manage/2fa</c> in that window must not re-issue it.
    /// </summary>
    [Fact]
    public async Task ASessionRevokedElsewhere_IsNotRevivedByATwoFactorCall()
    {
        await using var factory = new PasswordGateFactory();
        var user = await factory.CreateUserAsync(Email);
        using var client = await factory.LoginAsync(Email);
        await RotateStampAsync(factory, user.Id);

        var read = await client.PostAsJsonAsync("/manage/2fa", new { });

        read.EnsureSuccessStatusCode();
        Assert.False(SetsIdentityCookie(read), "A revoked session was re-issued a cookie.");
    }

    /// <summary>The mirror of the test above, so its assertion can fail: a current session IS re-issued one.</summary>
    [Fact]
    public async Task ACurrentSession_IsReissuedItsCookie()
    {
        await using var factory = new PasswordGateFactory();
        await factory.CreateUserAsync(Email);
        using var client = await factory.LoginAsync(Email);

        var read = await client.PostAsJsonAsync("/manage/2fa", new { });

        read.EnsureSuccessStatusCode();
        Assert.True(SetsIdentityCookie(read), "The caller's session was not re-issued a cookie after the rotation.");
    }

    private static bool SetsIdentityCookie(HttpResponseMessage response) =>
        response.Headers.TryGetValues("Set-Cookie", out var cookies)
        && cookies.Any(cookie => cookie.StartsWith(IdentityCookie, StringComparison.Ordinal));

    private static async Task RotateStampAsync(WebApplicationFactory<Program> factory, string userId)
    {
        using var scope = factory.Services.CreateScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        var user = await users.FindByIdAsync(userId);
        Assert.True((await users.UpdateSecurityStampAsync(user!)).Succeeded);
    }

    private static async Task<string?> SecurityStampAsync(WebApplicationFactory<Program> factory, string userId)
    {
        using var scope = factory.Services.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<OdysseyContext>();
        return await context.Users.AsNoTracking()
            .Where(user => user.Id == userId)
            .Select(user => user.SecurityStamp)
            .SingleAsync();
    }
}
