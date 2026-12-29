using Microsoft.EntityFrameworkCore;
using Odyssey.Context;
using Odyssey.Testing.Logging;
using Xunit;

namespace Odyssey.MigrationService.Tests;

/// <summary>
/// The fast-tier half of <see cref="FileDetailsPreflight"/> (issue #792 §11.3): it never runs on a non-relational
/// provider, and a database failure stops the run. What it logs is in <c>Odyssey.IntegrationTests</c>.
/// </summary>
public class FileDetailsPreflightTests
{
    [Fact]
    public async Task On_a_non_relational_provider_it_returns_without_logging()
    {
        await using var context = new OdysseyContext(new DbContextOptionsBuilder<OdysseyContext>()
            .UseInMemoryDatabase($"preflight-{Guid.NewGuid():N}")
            .Options);
        var logger = new RecordingLogger();

        await FileDetailsPreflight.LogAsync(context, logger, CancellationToken.None);

        Assert.Empty(logger.Entries);
    }

    /// <summary>Its log is the only record of what the migration discards, so it must not be skipped quietly.</summary>
    [Fact]
    public async Task A_database_failure_propagates()
    {
        // Port 1 on loopback refuses at once.
        await using var context = new OdysseyContext(new DbContextOptionsBuilder<OdysseyContext>()
            .UseMySql("server=127.0.0.1;port=1;database=odyssey;connection timeout=2", OdysseyDatabase.ServerVersion)
            .Options);

        await Assert.ThrowsAnyAsync<Exception>(() =>
            FileDetailsPreflight.LogAsync(context, new RecordingLogger(), CancellationToken.None));
    }
}
