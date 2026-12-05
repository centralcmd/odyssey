using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.Extensions.DependencyInjection;
using Odyssey.Context;
using System.Reflection;
using Odyssey.Core.FileStorage;
using Odyssey.Core.FileStorage.Files;
using Odyssey.Core.Internet.News.Files;
using Odyssey.Core.Journal.Originals;
using Odyssey.Core.Journal.Thumbnails;
using Odyssey.Core.Jobs;
using Odyssey.Testing.FileStorage;
using Xunit;

namespace Odyssey.Core.Tests.FileStorage;

/// <summary>The maintenance job, its lease, its liveness and the reference-key guard (A3.1, #362 v7.1 §3; AC 15, A3-5, 32).</summary>
public class FileStorageMaintenanceTests : FileStorageTestBase
{
    [Fact]
    public async Task The_job_polls_every_30_seconds_passes_hourly_and_does_nothing_while_the_store_is_not_set_up()
    {
        var host = await NewHostAsync(new Dictionary<string, string>(), new Dictionary<string, string>(), features: []);
        var job = host.Services.GetRequiredService<FileStorageMaintenanceJob>();

        // Issue #409 §3.1: the tick is the manual-request poll; a scheduled pass still runs once an hour.
        Assert.Equal(TimeSpan.FromSeconds(30), ((IPeriodicJob)job).Interval);
        Assert.Equal(TimeSpan.FromHours(1), FileStorageMaintenanceJob.PassInterval);
        await job.RunOnceAsync(default);

        await using var scope = host.Scope();
        Assert.Empty(await scope.ServiceProvider.GetRequiredService<OdysseyContext>().FileStorageMaintenanceLeases.ToListAsync());
    }

    [Fact]
    public async Task A_completed_run_releases_the_lease_and_stamps_its_completion()
    {
        var host = await NewHostAsync();

        await host.Services.GetRequiredService<FileStorageMaintenanceJob>().RunOnceAsync(default);

        var lease = await LeaseAsync(host);
        Assert.Null(lease.HolderId);
        Assert.Null(lease.LeaseUntilUtc);
        Assert.Equal(Clock.GetUtcNow().UtcDateTime, lease.LastCompletedAtUtc);
    }

    [Fact]
    public async Task A_held_lease_skips_the_tick_and_an_expired_one_is_taken_over()
    {
        var host = await NewHostAsync();
        var job = host.Services.GetRequiredService<FileStorageMaintenanceJob>();
        var otherHolder = Guid.NewGuid();
        Assert.True(await job.TryClaimAsync(otherHolder, default));

        await job.RunOnceAsync(default);
        Assert.Null((await LeaseAsync(host)).LastCompletedAtUtc);
        Assert.Equal(otherHolder, (await LeaseAsync(host)).HolderId);

        Clock.Advance(FileStorageMaintenanceJob.LeaseDuration + TimeSpan.FromSeconds(1)); // the holder crashed
        await job.RunOnceAsync(default);

        var lease = await LeaseAsync(host);
        Assert.Equal(Clock.GetUtcNow().UtcDateTime, lease.LastCompletedAtUtc);
        Assert.Null(lease.HolderId);
    }

    [Fact]
    public async Task Two_replicas_running_one_tick_run_one_pass()
    {
        var first = await NewHostAsync();
        var second = await NewHostAsync();
        var holder = Guid.NewGuid();
        Assert.True(await first.Services.GetRequiredService<FileStorageMaintenanceJob>().TryClaimAsync(holder, default));
        Assert.False(await second.Services.GetRequiredService<FileStorageMaintenanceJob>().TryClaimAsync(Guid.NewGuid(), default));
        Assert.True(await first.Services.GetRequiredService<FileStorageMaintenanceJob>().TryClaimAsync(holder, default)); // a renewal
    }

    [Fact]
    public async Task Maintenance_turns_stale_after_three_hours_without_a_completed_pass_and_fresh_after_the_next()
    {
        var host = await NewHostAsync();
        var job = host.Services.GetRequiredService<FileStorageMaintenanceJob>();

        // Never completed, and the bound volume registered just now: not yet stale.
        Assert.False((await StatusAsync(host)).Single().MaintenanceStale);
        Clock.Advance(TimeSpan.FromHours(3) + TimeSpan.FromMinutes(1));
        Assert.True((await StatusAsync(host)).Single().MaintenanceStale);

        await job.RunOnceAsync(default);
        Assert.False((await StatusAsync(host)).Single().MaintenanceStale);

        Clock.Advance(TimeSpan.FromHours(3) + TimeSpan.FromMinutes(1));
        var status = (await StatusAsync(host)).Single();
        Assert.True(status.MaintenanceStale);
        Assert.NotNull(status.MaintenanceLastCompletedAtUtc);
    }

    [Fact]
    public async Task Every_volume_entry_carries_the_same_maintenance_fields_and_they_change_together()
    {
        var host = await NewHostAsync(new Dictionary<string, string> { ["a"] = Root("a"), ["b"] = Root("b") },
            new Dictionary<string, string> { ["TestFiles"] = "a", ["TestSecrets"] = "b", ["TestDated"] = "b" });

        await host.Services.GetRequiredService<FileStorageMaintenanceJob>().RunOnceAsync(default);
        var before = await StatusAsync(host);
        Clock.Advance(TimeSpan.FromHours(1));
        await host.Services.GetRequiredService<FileStorageMaintenanceJob>().RunOnceAsync(default);
        var after = await StatusAsync(host);

        Assert.Single(before.Select(v => (v.MaintenanceLastCompletedAtUtc, v.MaintenanceStale)).Distinct());
        Assert.Single(after.Select(v => (v.MaintenanceLastCompletedAtUtc, v.MaintenanceStale)).Distinct());
        Assert.NotEqual(before[0].MaintenanceLastCompletedAtUtc, after[0].MaintenanceLastCompletedAtUtc);
    }

    [Fact]
    public async Task The_status_reports_usage_pending_deletes_faults_and_the_last_scrub_per_volume()
    {
        var host = await NewHostAsync();
        var kept = await PutCommittedAsync(host, TestStorageFeatures.Files, Guid.NewGuid(), length: 100);
        var released = await PutCommittedAsync(host, TestStorageFeatures.Files, Guid.NewGuid(), length: 200);
        await ObjectStoreTests.ReleaseAsync(host, released.Id);
        await File.WriteAllBytesAsync(Path.Combine(PrimaryRoot, kept.RelativePath), [1]);
        await SweepAsync(host, s => s.ScrubAsync(default));

        var status = (await StatusAsync(host)).Single();

        Assert.Equal(Dtos.Application.FileStorageVolumeState.Available, status.State);
        var usage = Assert.Single(status.Features);
        Assert.Equal(("TestFiles", 1, 100L), (usage.FeatureKey, usage.ObjectCount, usage.CommittedBytes));
        Assert.Equal(1, status.PendingDeleteCount);
        Assert.Equal(1, status.IntegrityFaultCount);
        Assert.Equal(Clock.GetUtcNow().UtcDateTime, status.LastScrubAtUtc);
        Assert.Equal(host.Space.Override!.Value.Free, status.FreeBytes);
        Assert.Equal(["TestDated", "TestFiles", "TestSecrets"], status.BoundFeatures);
    }

    /// <summary>
    /// AC 15: every foreign key to <c>StoredObjects</c> belongs to exactly one catalogue feature and is RESTRICT. The
    /// production model has its features — photo thumbnails, photo originals, the four file areas and news
    /// articles — and exactly their keys; the test model adds one per test feature.
    /// </summary>
    [Fact]
    public void Every_key_to_stored_objects_belongs_to_one_feature_and_is_restrict()
    {
        // Production: photo thumbnails (issue #362), photo originals (issue #428) and the four file areas (issues #448, #527,
        // one column per feature on FileMetadata), the news articles (issue #470, NewsArticleFiles), podcast audio and
        // artwork (issue #556, PodcastEpisodeAudio and PodcastArtworkFiles), and exactly their keys.
        using var production = new OdysseyContext(new DbContextOptionsBuilder<OdysseyContext>().UseInMemoryDatabase("guard-prod").Options);
        var productionCatalogue = new StorageFeatureCatalogue(
            [Journal.Thumbnails.PhotoThumbnailStorage.Feature, Journal.Originals.PhotoOriginalStorage.Feature,
             Odyssey.Core.Internet.News.Files.NewsArticleStorage.Feature,
             Odyssey.Core.Internet.News.Podcasts.Files.PodcastAudioStorage.Feature,
             Odyssey.Core.Internet.News.Podcasts.Files.PodcastArtworkStorage.Feature,
             Odyssey.Core.Internet.News.CustomImages.Files.NewsFeedCustomImageStorage.Feature,
             .. Odyssey.Core.FileStorage.Files.StoredFileAreas.All]);
        Assert.Equal(
            [nameof(FileMetadata), nameof(FileMetadata), nameof(FileMetadata), nameof(FileMetadata), nameof(NewsArticleFile), nameof(NewsFeedCustomImage), nameof(Photo), nameof(PhotoThumbnail),
             nameof(PodcastArtworkFile), nameof(PodcastEpisodeAudio)],
            KeysTo(production.Model).Select(fk => fk.DeclaringEntityType.ClrType.Name).Order());
        Assert.Empty(ReferenceViolations(production.Model, productionCatalogue));

        using var test = new TestStorageContext(new DbContextOptionsBuilder<OdysseyContext>().UseInMemoryDatabase("guard-test").Options);
        var testCatalogue = new StorageFeatureCatalogue(
            [.. TestStorageFeatures.All, Journal.Thumbnails.PhotoThumbnailStorage.Feature, Journal.Originals.PhotoOriginalStorage.Feature,
             Odyssey.Core.Internet.News.Files.NewsArticleStorage.Feature,
             Odyssey.Core.Internet.News.Podcasts.Files.PodcastAudioStorage.Feature,
             Odyssey.Core.Internet.News.Podcasts.Files.PodcastArtworkStorage.Feature,
             Odyssey.Core.Internet.News.CustomImages.Files.NewsFeedCustomImageStorage.Feature,
             .. Odyssey.Core.FileStorage.Files.StoredFileAreas.All]);
        Assert.Equal(13, KeysTo(test.Model).Count);
        Assert.Empty(ReferenceViolations(test.Model, testCatalogue));

        // And it bites: drop a feature from the catalogue and its key is reported.
        Assert.Single(ReferenceViolations(test.Model, new StorageFeatureCatalogue(
            [TestStorageFeatures.Files, TestStorageFeatures.Dated, Journal.Thumbnails.PhotoThumbnailStorage.Feature,
             Journal.Originals.PhotoOriginalStorage.Feature, Odyssey.Core.Internet.News.Files.NewsArticleStorage.Feature,
             Odyssey.Core.Internet.News.Podcasts.Files.PodcastAudioStorage.Feature,
             Odyssey.Core.Internet.News.Podcasts.Files.PodcastArtworkStorage.Feature,
             Odyssey.Core.Internet.News.CustomImages.Files.NewsFeedCustomImageStorage.Feature,
             .. Odyssey.Core.FileStorage.Files.StoredFileAreas.All])));
        Assert.Equal(9, ReferenceViolations(production.Model, new StorageFeatureCatalogue([Journal.Thumbnails.PhotoThumbnailStorage.Feature])).Count);
        Assert.Equal(10, ReferenceViolations(production.Model, new StorageFeatureCatalogue([])).Count);
    }

    internal static IReadOnlyList<IForeignKey> KeysTo(IModel model) =>
        [.. model.GetEntityTypes().SelectMany(e => e.GetForeignKeys()).Where(fk => fk.PrincipalEntityType.ClrType == typeof(StoredObject))];

    internal static IReadOnlyList<string> ReferenceViolations(IModel model, StorageFeatureCatalogue catalogue) =>
        [.. KeysTo(model).SelectMany(fk =>
        {
            var problems = new List<string>();
            var property = fk.Properties.Single().Name;
            var owners = catalogue.Features.Count(f => f.Reference.EntityType == fk.DeclaringEntityType.ClrType && f.Reference.PropertyName == property);
            if (owners != 1)
            {
                problems.Add($"{fk.DeclaringEntityType.ClrType.Name}.{property} belongs to {owners} catalogue features, not one");
            }

            if (fk.DeleteBehavior != DeleteBehavior.Restrict)
            {
                problems.Add($"{fk.DeclaringEntityType.ClrType.Name}.{property} is {fk.DeleteBehavior}, not Restrict");
            }

            return problems;
        })];

    private static Task<IReadOnlyList<Dtos.Application.FileStorageVolumeStatus>> StatusAsync(FileStorageTestHost host) =>
        InScopeAsync(host, sp => sp.GetRequiredService<FileStorageStatusService>().GetVolumesAsync(default));

    private static async Task<FileStorageMaintenanceLease> LeaseAsync(FileStorageTestHost host)
    {
        await using var scope = host.Scope();
        return await scope.ServiceProvider.GetRequiredService<OdysseyContext>().FileStorageMaintenanceLeases.AsNoTracking().SingleAsync();
    }

    /// <summary>
    /// Every production storage feature is <c>Graced</c>, so a release always passes through the one deletion delay an
    /// administrator sets. A new feature fails here until it is added to the list, and one declared <c>Immediate</c>
    /// fails until that is a decision. Restored after #550 deleted the test file it used to live in.
    /// </summary>
    [Fact]
    public void Every_production_storage_feature_is_graced()
    {
        var features = typeof(PhotoOriginalStorage).Assembly.GetTypes()
            .SelectMany(t => t.GetFields(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static))
            .Where(f => f.FieldType == typeof(StorageFeature))
            .Select(f => (StorageFeature)f.GetValue(null)!)
            .ToList();

        Assert.Equal(
            [StoredFileAreas.ContactAvatarFeatureKey, StoredFileAreas.FinanceFeatureKey, StoredFileAreas.JournalFeatureKey,
             StoredFileAreas.LibraryFeatureKey,
             NewsArticleStorage.FeatureKey, Odyssey.Core.Internet.News.CustomImages.Files.NewsFeedCustomImageStorage.FeatureKey, PhotoOriginalStorage.FeatureKey, PhotoThumbnailStorage.FeatureKey,
             Odyssey.Core.Internet.News.Podcasts.Files.PodcastArtworkStorage.FeatureKey, Odyssey.Core.Internet.News.Podcasts.Files.PodcastAudioStorage.FeatureKey],
            features.Select(f => f.Key).Order(StringComparer.Ordinal));
        Assert.All(features, f => Assert.Equal(StorageReleaseMode.Graced, f.ReleaseMode));
    }
}

/// <summary>AC 8: a 50 MiB put and read stream through bounded buffers. Isolated, because it measures the whole process.</summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class FileStorageMemoryCollection
{
    public const string Name = "FileStorageMemory";
}

[Collection(FileStorageMemoryCollection.Name)]
public class FileStorageMemoryTests : FileStorageTestBase
{
    [Fact]
    public async Task A_fifty_mebibyte_put_and_read_allocate_under_two_mebibytes()
    {
        var host = await NewHostAsync();
        const int size = 50 * 1024 * 1024;
        var source = new GeneratedStream(size);
        await PutCommittedAsync(host, TestStorageFeatures.Files, Guid.NewGuid(), length: 1); // warm the paths up

        GC.Collect();
        var before = GC.GetTotalAllocatedBytes(precise: true);
        StoredObject row;
        await using (var scope = host.Scope())
        {
            var context = (TestStorageContext)scope.ServiceProvider.GetRequiredService<OdysseyContext>();
            row = await scope.ServiceProvider.GetRequiredService<IObjectStore>()
                .PutAsync("TestFiles", Guid.NewGuid(), "big.jpg", null, "image/jpeg", source, 64L * 1024 * 1024, default);
            context.TestFileAttachments.Add(new TestFileAttachment { Id = Guid.NewGuid(), StoredObjectId = row.Id });
            await context.SaveChangesAsync();

            await using var content = (await scope.ServiceProvider.GetRequiredService<IObjectStore>().OpenReadAsync("TestFiles", row.Id, default)).Content;
            var buffer = new byte[81920];
            while (await content.ReadAsync(buffer) > 0)
            {
            }
        }

        var allocated = GC.GetTotalAllocatedBytes(precise: true) - before;
        Assert.True(allocated < 2 * 1024 * 1024, $"Allocated {allocated:N0} bytes.");
    }

    /// <summary>A stream of the given length that never holds its content in memory.</summary>
    private sealed class GeneratedStream(long length) : Stream
    {
        private long position;

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => length;
        public override long Position { get => position; set => throw new NotSupportedException(); }

        public override int Read(byte[] buffer, int offset, int count)
        {
            var n = (int)Math.Min(count, length - position);
            for (var i = 0; i < n; i++)
            {
                buffer[offset + i] = (byte)(position + i);
            }

            position += n;
            return n;
        }

        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
