using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Odyssey.Context;
using Odyssey.Testing.Logging;
using Xunit;

namespace Odyssey.MigrationService.Tests;

/// <summary>
/// Issue #665 §11 — the fast-tier half of <see cref="WeatherLinkPreflight"/>: it never runs on a non-relational
/// provider, and a database failure is a warning that never stops the migration. The counts, the skip once the column
/// is gone or the migration has run, and the retry-safe <c>Up()</c> are in <c>Odyssey.IntegrationTests</c>.
/// </summary>
public class WeatherLinkPreflightTests
{
    [Fact]
    public async Task On_a_non_relational_provider_it_returns_without_touching_the_database_or_logging()
    {
        await using var context = new OdysseyContext(new DbContextOptionsBuilder<OdysseyContext>()
            .UseInMemoryDatabase($"preflight-{Guid.NewGuid():N}")
            .Options);
        var logger = new RecordingLogger();

        await WeatherLinkPreflight.LogAsync(context, logger, CancellationToken.None);

        Assert.Empty(logger.Entries);
    }

    [Fact]
    public async Task A_database_failure_is_logged_as_a_warning_and_never_thrown()
    {
        // Port 1 on loopback refuses at once. The provider surfaces that as an InvalidOperationException around the
        // MySqlException (its transient-failure wrapper); both are in the pre-flight's catch.
        await using var context = new OdysseyContext(new DbContextOptionsBuilder<OdysseyContext>()
            .UseMySql("server=127.0.0.1;port=1;database=odyssey;connection timeout=2", new MariaDbServerVersion(new Version(11, 4, 0)))
            .Options);
        var logger = new RecordingLogger();

        await WeatherLinkPreflight.LogAsync(context, logger, CancellationToken.None);

        var entry = Assert.Single(logger.Entries);
        Assert.Equal(LogLevel.Warning, entry.Level);
        Assert.Contains("the migration continues", entry.Message);
        Assert.True(entry.Exception is System.Data.Common.DbException or InvalidOperationException, entry.Exception?.GetType().FullName);
    }
}
