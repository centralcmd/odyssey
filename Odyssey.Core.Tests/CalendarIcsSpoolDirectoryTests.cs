using Odyssey.Core.Journal;
using Odyssey.Core.Journal.Interop;
using Xunit;

namespace Odyssey.Core.Tests;

/// <summary>
/// <c>ASPNETCORE_TEMP</c> is process-global and <see cref="ImportSpool.Directory"/> reads it on every call, so a test
/// that points it at a folder and then deletes that folder must not run beside any other import that spools: that
/// import would write into the folder being deleted (issue #634 §5).
/// </summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public class ProcessEnvironmentCollection
{
    public const string Name = "process-environment";
}

/// <summary>Where the calendar import spills, split out of <see cref="CalendarIcsGroupedImportTests"/> to run alone.</summary>
[Collection(ProcessEnvironmentCollection.Name)]
public class CalendarIcsSpoolDirectoryTests
{
    [Fact]
    public async Task The_import_spills_to_the_upload_spool_and_sweeps_a_crashed_imports_leftovers()
    {
        var spool = Directory.CreateTempSubdirectory("odyssey-spool-").FullName;
        var previous = Environment.GetEnvironmentVariable("ASPNETCORE_TEMP");
        try
        {
            Environment.SetEnvironmentVariable("ASPNETCORE_TEMP", spool);
            await using var context = TestContextFactory.CreateJournal();
            var service = CalendarIcsGroupedImportTests.Service(context, new FakeImportExportLimitsLookup());

            // The import_spool volume behind ASPNETCORE_TEMP, never the OS temp directory (a tmpfs in production).
            Assert.Equal(spool, service.SpillDirectory);
            Assert.Equal(spool, ImportSpool.Directory());

            var stale = Path.Combine(spool, IcsImportGrouper.SpillFilePrefix + "crashed.run");
            var fresh = Path.Combine(spool, IcsImportGrouper.SpillFilePrefix + "live.upload");
            await File.WriteAllTextAsync(stale, "x");
            await File.WriteAllTextAsync(fresh, "x");
            File.SetLastWriteTimeUtc(stale, DateTime.UtcNow - ImportSpool.StaleAfter - TimeSpan.FromHours(1));
            var calendar = await CalendarIcsGroupedImportTests.SeedCalendarAsync(context);

            await CalendarIcsGroupedImportTests.ImportAsync(service, calendar, CalendarIcsGroupedImportTests.Calendar("BEGIN:VEVENT\r\nUID:a\r\nDTSTART:20300101T090000Z\r\nSUMMARY:A\r\nEND:VEVENT\r\n"));

            Assert.False(File.Exists(stale));
            Assert.True(File.Exists(fresh));
        }
        finally
        {
            Environment.SetEnvironmentVariable("ASPNETCORE_TEMP", previous);
            Directory.Delete(spool, recursive: true);
        }
    }
}
