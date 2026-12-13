using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using Odyssey.Context;
using Odyssey.Core.Ai;
using Odyssey.Core.Recipes.Import;
using Odyssey.Dtos.Recipes;
using Xunit;

namespace Odyssey.IntegrationTests;

/// <summary>
/// The recipe-import queue's claim on real MariaDB (issue #728 §2), modelled on
/// <see cref="FileAnalysisQueueRelationalTests"/>. The worker runs on every replica, and the only coordination between
/// them is the <see cref="RecipeImport.Generation"/> token on the row — which EF InMemory does not enforce across
/// contexts the way a real engine does. So two replicas claiming at once must each get a different import, and two
/// replicas racing for ONE import must leave exactly one claim.
/// </summary>
[Collection(MariaDbSharedDatabaseCollection.Name)]
public class RecipeImportQueueRelationalTests(MariaDbFixture fixture)
{
    private const string Database = "odyssey_recipe_import_queue";

    private readonly FakeTimeProvider time = new(new DateTimeOffset(2026, 11, 25, 12, 0, 0, TimeSpan.Zero));

    [SkippableFact]
    public async Task Two_replicas_claiming_at_once_each_get_a_different_import()
    {
        Skip.IfNot(fixture.Available, fixture.SkipReason);
        await fixture.CreateMigratedDatabaseAsync(Database);
        var first = await QueueAsync();
        var second = await QueueAsync();

        await using var a = NewContext();
        await using var b = NewContext();
        var claims = await Task.WhenAll(
            Queue(a).ClaimNextAsync(CancellationToken.None),
            Queue(b).ClaimNextAsync(CancellationToken.None));

        Assert.All(claims, claim => Assert.NotNull(claim));
        Assert.Equal(new[] { first, second }.Order(), claims.Select(c => c!.Value).Order());

        await using var verify = NewContext();
        var rows = await verify.RecipeImports.AsNoTracking().ToListAsync();
        Assert.All(rows, row => Assert.Equal(RecipeImportStatus.Running, row.Status));
        Assert.All(rows, row => Assert.Equal(2, row.Generation));
        Assert.Equal(2, rows.Select(row => row.RunId).Distinct().Count());
    }

    [SkippableFact]
    public async Task Two_replicas_racing_for_one_import_leave_exactly_one_claim()
    {
        Skip.IfNot(fixture.Available, fixture.SkipReason);
        await fixture.CreateMigratedDatabaseAsync(Database);
        var only = await QueueAsync();

        await using var a = NewContext();
        await using var b = NewContext();
        var claims = await Task.WhenAll(
            Queue(a).ClaimNextAsync(CancellationToken.None),
            Queue(b).ClaimNextAsync(CancellationToken.None));

        Assert.Equal(only, Assert.Single(claims, claim => claim is not null));
        Assert.Single(claims, claim => claim is null);

        await using var verify = NewContext();
        var row = await verify.RecipeImports.AsNoTracking().SingleAsync();
        Assert.Equal(RecipeImportStatus.Running, row.Status);
        // One write landed: the loser's save was refused on the generation token, not applied on top.
        Assert.Equal(2, row.Generation);
        Assert.NotNull(row.RunId);
    }

    private RecipeImportQueue Queue(OdysseyContext context) =>
        new(context, new AiTransportOptions(120), time, NullLogger<RecipeImportQueue>.Instance);

    /// <summary>A Queued text import, one second after the previous one so the claim order is the insert order.</summary>
    private async Task<Guid> QueueAsync()
    {
        await using var context = NewContext();
        var import = new RecipeImport
        {
            RecipeImportId = Guid.NewGuid(),
            Status = RecipeImportStatus.Queued,
            ClientRequestId = Guid.NewGuid(),
            QueuedAt = time.GetUtcNow().UtcDateTime,
            Generation = 1,
        };
        import.Sources.Add(new RecipeImportSource { Ordinal = 0, Kind = RecipeImportSourceKind.Text, Text = "Buns" });
        context.RecipeImports.Add(import);
        await context.SaveChangesAsync();
        time.Advance(TimeSpan.FromSeconds(1));
        return import.RecipeImportId;
    }

    private OdysseyContext NewContext() => new(new DbContextOptionsBuilder<OdysseyContext>()
        .UseMySql(fixture.ConnectionStringFor(Database), ServerVersion.AutoDetect(fixture.OdysseyConnectionString))
        .Options);
}
