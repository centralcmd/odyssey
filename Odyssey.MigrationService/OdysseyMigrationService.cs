using Odyssey.Context;

namespace Odyssey.MigrationService;

/// <summary>
/// Migrates <see cref="OdysseyContext"/> — the whole schema, identity included. All of it lives under
/// one context now, so a plain migrate applies every migration in timestamp order, and every foreign
/// key (a finance row to a contact, a photo to a file, a journal entry to the user who wrote it) is
/// created inside the same unit as the tables it joins.
/// </summary>
public sealed class OdysseyMigrationService(
    IServiceProvider serviceProvider,
    ILogger<OdysseyMigrationService> logger)
    : IOdysseyMigrationService
{
    public async Task ExecuteAsync(CancellationToken cancellationToken)
    {
        using var scope = serviceProvider.CreateScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<OdysseyContext>();

        // Read-only counts of what issue #665's migration discards, logged while it is still pending.
        await WeatherLinkPreflight.LogAsync(dbContext, logger, cancellationToken);
        // Issue #792: the only record of the attachment details the migration discards, so a failure here stops it.
        await FileDetailsPreflight.LogAsync(dbContext, logger, cancellationToken);
        await MigrationRunner.MigrateAsync(dbContext, cancellationToken);
        logger.LogInformation("OdysseyContext is migrated.");
    }
}
