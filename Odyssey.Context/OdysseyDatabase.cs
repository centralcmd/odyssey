using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.DependencyInjection;

namespace Odyssey.Context;

/// <summary>
/// The one MariaDB registration of <see cref="OdysseyContext"/> for every host (issue #718, DU-7): the API, the worker
/// and the migration job each used to write their own <c>UseMySql</c> call and their own copy of the version pin.
/// </summary>
public static class OdysseyDatabase
{
    /// <summary>
    /// The pinned MariaDB version. Pinning avoids <c>ServerVersion.AutoDetect</c>, which opens a blocking probe connection
    /// per context at startup. <c>docker-compose.yml</c> and the Testcontainers fixture run this same version, which
    /// <c>MariaDbVersionParityTests</c> checks.
    /// </summary>
    public static readonly Version MariaDbVersion = new(11, 4);

    /// <summary>The provider's view of <see cref="MariaDbVersion"/>.</summary>
    public static readonly ServerVersion ServerVersion = new MariaDbServerVersion(MariaDbVersion);

    /// <summary>
    /// Registers <see cref="OdysseyContext"/> on MariaDB with <see cref="ServerVersion"/> and the shared retry policy
    /// (<see cref="OdysseyDatabaseRetry"/>). <paramref name="configure"/> adds what only one host needs, so a difference
    /// between hosts is written where it is made.
    /// </summary>
    public static IServiceCollection AddOdysseyDbContext(
        this IServiceCollection services, string connectionString, Action<DbContextOptionsBuilder>? configure = null) =>
        services.AddDbContext<OdysseyContext>(options =>
        {
            options.UseMySql(connectionString, ServerVersion, OdysseyDatabaseRetry.Configure);
            configure?.Invoke(options);
        });
}
