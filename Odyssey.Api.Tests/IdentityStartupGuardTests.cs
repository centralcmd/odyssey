using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Odyssey.Api;
using Odyssey.Api.Identity;
using Odyssey.Api.Tests.Infrastructure;
using Odyssey.Context;
using Odyssey.Testing.Logging;
using Xunit;

namespace Odyssey.Api.Tests;

/// <summary>
/// The two Identity startup guards, exercised against the endpoint set a <b>real</b>
/// <c>MapIdentityApi</c> produces rather than against a stand-in convention builder.
/// </summary>
/// <remarks>
/// <para>
/// This file covers a defect the convention-level tests cannot see. A guard that accumulates route
/// matches in an <c>IEndpointConventionBuilder.Add</c> convention and reports the misses from a
/// <c>Finally</c> one assumes <c>Finally</c> runs after the whole group has been walked.
/// <c>RouteEndpointDataSource</c> instead applies a group's conventions and then its finally conventions
/// <em>per endpoint</em>, so such a report runs against <c>/register</c> — the first endpoint built —
/// finds nothing matched yet, and logs <c>fail: Identity mail endpoints … were not found</c> and
/// <c>fail: Identity route /resetPassword was not found</c> on every boot, while the tagging and the
/// filter are applied correctly: the protections are not missing; the guard is wrong.
/// </para>
/// <para>
/// The cost is not cosmetic. Both messages tell an operator that an auth-surface control has silently
/// degraded, and both would be false. A guard that fires on every boot is one operators learn to skip,
/// which is precisely the state in which the real framework rename would go unnoticed — so these
/// assert the quiet case as carefully as the noisy one.
/// </para>
/// </remarks>
public class IdentityStartupGuardTests
{
    [Fact]
    public void ACleanBoot_ReportsNoMissingIdentityRoutes()
    {
        using var factory = new ApiFactory();

        _ = factory.Services;

        Assert.Empty(GuardErrors(factory));
    }

    [Fact]
    public void TheMailRoutes_AreTaggedOnTheRealIdentityGroup()
    {
        using var factory = new ApiFactory();

        var tagged = RouteEndpoints(factory)
            .Where(endpoint => endpoint.Metadata.GetMetadata<MailEndpointMetadata>() is not null)
            .Select(endpoint => endpoint.RoutePattern.RawText ?? string.Empty)
            .ToArray();

        Assert.Equal(
            IdentityRateLimiting.MailEndpointRoutes.OrderBy(route => route, StringComparer.OrdinalIgnoreCase),
            tagged.OrderBy(route => route, StringComparer.OrdinalIgnoreCase));
    }

    /// <summary>
    /// The completion filter is folded into the request delegate and leaves nothing on the endpoint,
    /// so <see cref="PasswordResetLoggingMetadata"/> is what makes the attachment observable. That it
    /// lands on <c>/resetPassword</c> and on nothing else is the same property
    /// <c>PasswordResetLoggingConventionTests</c> asserts about the filter itself.
    /// </summary>
    [Fact]
    public void OnlyTheResetRoute_IsMarkedForCompletionLogging()
    {
        using var factory = new ApiFactory();

        var marked = RouteEndpoints(factory)
            .Where(endpoint => endpoint.Metadata.GetMetadata<PasswordResetLoggingMetadata>() is not null)
            .Select(endpoint => endpoint.RoutePattern.RawText ?? string.Empty)
            .ToArray();

        Assert.Equal([PasswordResetLogging.ResetRoute], marked);
    }

    /// <summary>The 2FA session refresh lands on <c>/manage/2fa</c> and on nothing else, on the real group.</summary>
    [Fact]
    public void OnlyTheTwoFactorRoute_IsMarkedForTheSessionRefresh()
    {
        using var factory = new ApiFactory();

        var marked = RouteEndpoints(factory)
            .Where(endpoint => endpoint.Metadata.GetMetadata<TwoFactorSessionRefreshMetadata>() is not null)
            .Select(endpoint => endpoint.RoutePattern.RawText ?? string.Empty)
            .ToArray();

        Assert.Equal([TwoFactorSessionRefresh.TwoFactorRoute], marked);
    }

    private static IEnumerable<RouteEndpoint> RouteEndpoints(ApiFactory factory) =>
        factory.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>();

    private static IEnumerable<LogEntry> GuardErrors(ApiFactory factory) =>
        factory.Logs.Entries.Where(entry =>
            entry.Level >= LogLevel.Error
            && (entry.Category == typeof(IdentityRateLimiting).FullName
                || entry.Category == typeof(PasswordResetLogging).FullName
                || entry.Category == typeof(TwoFactorSessionRefresh).FullName));

    private sealed class ApiFactory : WebApplicationFactory<Program>
    {
        private readonly string databaseName = $"IdentityStartupGuardTests-{Guid.NewGuid()}";

        public RecordingLoggerProvider Logs { get; } = new();

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseEnvironment("Testing");
            builder.ConfigureAppConfiguration((_, config) => config.AddInMemoryCollection(
                new Dictionary<string, string?> { ["UseInMemoryDatabase"] = "true" }));

            builder.ConfigureTestServices(services =>
            {
                services.RemoveAll<DbContextOptions<OdysseyContext>>();
                services.AddDbContext<OdysseyContext>(options =>
                    options.UseInMemoryDatabase(databaseName));
                services.AddSingleton<ILoggerProvider>(Logs);
            });
        }
    }
}
