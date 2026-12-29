// EF1002 flags interpolation into raw SQL. Every value interpolated below is a Guid, a number or a date this test
// generated itself; the links are written outside the services on purpose, in columns the model no longer has.
#pragma warning disable EF1002

using System.Diagnostics;
using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Odyssey.Context;
using Odyssey.Context.Migrations;
using Odyssey.Dtos;
using Odyssey.MigrationService;
using Odyssey.Testing;
using Odyssey.Testing.Logging;
using Xunit;

namespace Odyssey.IntegrationTests;

/// <summary>
/// <c>AddFileDetails</c> and <c>RemoveFileLinkDetails</c> (issue #792 §11) on real MariaDB: the newest attachment that has
/// a value wins per field, and the pre-flight logs exactly what is discarded.
/// </summary>
/// <remarks>A data migration's seam test: remove it in the first PR after the release containing the migration reaches
/// production, keeping only the schema assertion (see the README).</remarks>
[Collection(MariaDbCollection.Name)]
public class FileDetailsMigrationTests(MariaDbFixture fixture)
{
    private const string Database = "odyssey_file_details_migration";
    private const string Before = "AddContractScheduledTransactions";
    private const string SecretName = "salary-2026.pdf";

    private static readonly DateTime Newer = new(2026, 6, 1, 0, 0, 0, DateTimeKind.Utc);
    private static readonly DateTime Older = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);

    private static DateTime D(int year, int month = 1, int day = 1) => new(year, month, day, 0, 0, 0, DateTimeKind.Utc);

    [SkippableFact]
    public async Task The_newest_value_wins_per_field_and_the_log_lists_exactly_what_is_discarded()
    {
        await RunAsync(async context =>
        {
            var bank = await ContactAsync(context, "BANK");
            var insurer = await ContactAsync(context, "INSURER");
            var expected = new Dictionary<string, (Guid File, Details Details)>();
            var discards = new List<(Guid File, string Field, string Kept, string Value, Guid Link)>();

            // One link: copied as is. Account type 2 is the old Statement.
            var file = await FileAsync(context);
            await AccountLinkAsync(context, file, Newer, 2, D(2026), D(2026, 12, 31), D(2026, 1, 5), bank);
            expected["one link"] = (file, new(FileType.Statement, D(2026), D(2026, 12, 31), D(2026, 1, 5), bank));

            // Two links that agree: kept, and nothing is logged.
            file = await FileAsync(context);
            await AccountLinkAsync(context, file, Newer, 11, D(2026), null, null, bank);
            await PropertyLinkAsync(context, file, Older, 7, D(2026), null, null, bank);
            expected["agree"] = (file, new(FileType.Warranty, D(2026), null, null, bank));

            // Two that conflict on type, date and issuer: the newer one wins although its table ranks later.
            file = await FileAsync(context);
            var older = await AccountLinkAsync(context, file, Older, 3, D(2020), null, D(2020, 2, 2), bank);
            await ContractLinkAsync(context, file, Newer, 1, D(2025), null, D(2025, 2, 2), insurer);
            expected["conflict"] = (file, new(FileType.Amendment, D(2025), null, D(2025, 2, 2), insurer));
            discards.AddRange(
            [
                (file, "FileType", "Amendment", "Contract", older),
                (file, "ValidFrom", Iso(D(2025)), Iso(D(2020)), older),
                (file, "IssuedAt", Iso(D(2025, 2, 2)), Iso(D(2020, 2, 2)), older),
                (file, "IssuedBy", insurer.ToString(), bank.ToString(), older),
            ]);

            // Older links fill the gaps of a newer one, and a real type beats a newer Other (contract type 3). Signed was 0.
            file = await FileAsync(context);
            await ContractLinkAsync(context, file, Newer, 3, null, D(2027), null, null);
            await ContractLinkAsync(context, file, Older, 0, D(2026), null, null, bank);
            expected["gap"] = (file, new(FileType.Signed, D(2026), D(2027), null, bank));

            // The three renamed types, each alone.
            file = await FileAsync(context);
            await AccountLinkAsync(context, file, Newer, 1);
            expected["message"] = (file, new(FileType.Correspondence));
            file = await FileAsync(context);
            await PropertyLinkAsync(context, file, Newer, 6);
            expected["insurance"] = (file, new(FileType.InsurancePolicy));
            file = await FileAsync(context);
            await TaxLinkAsync(context, file, Newer, 2);
            expected["supporting document"] = (file, new(FileType.Documentation));

            // A renamed type that equals the other link's is no conflict: Message and Correspondence.
            file = await FileAsync(context);
            await AccountLinkAsync(context, file, Older, 1);
            await ContractLinkAsync(context, file, Newer, 2);
            expected["same after rename"] = (file, new(FileType.Correspondence));

            // Equal timestamps: the account ranks before the transaction (type 1, Invoice)...
            file = await FileAsync(context);
            var loser = await TransactionLinkAsync(context, file, Newer, 1);
            await AccountLinkAsync(context, file, Newer, 5);
            expected["tie across tables"] = (file, new(FileType.Documentation));
            discards.Add((file, "FileType", "Documentation", "Invoice", loser));

            // ...and within one table the lower link id wins.
            file = await FileAsync(context);
            loser = await ContractLinkAsync(context, file, Newer, 4, linkId: Guid.Parse("ffffffff-0000-0000-0000-000000000001"));
            await ContractLinkAsync(context, file, Newer, 1, linkId: Guid.Parse("00000000-ffff-0000-0000-000000000001"));
            expected["tie within a table"] = (file, new(FileType.Amendment));
            discards.Add((file, "FileType", "Amendment", "Draft", loser));

            // Combining would put the end before the start, so both dates come from the newest link that has either.
            file = await FileAsync(context);
            await ContractLinkAsync(context, file, Newer, 3, D(2026), null);
            older = await ContractLinkAsync(context, file, Older, 3, null, D(2024));
            expected["combined inverted"] = (file, new(FileType.Other, D(2026)));
            discards.Add((file, "ValidTo", "none", Iso(D(2024)), older));

            // One link that already held an inverted pair keeps it.
            file = await FileAsync(context);
            await AccountLinkAsync(context, file, Newer, 0, D(2026), D(2024));
            expected["existing inverted"] = (file, new(FileType.Other, D(2026), D(2024)));

            // The same day at an earlier hour is not inverted: compared by date.
            file = await FileAsync(context);
            await ContractLinkAsync(context, file, Newer, 3, D(2026).AddHours(12), null);
            await ContractLinkAsync(context, file, Older, 3, null, D(2026));
            expected["same day"] = (file, new(FileType.Other, D(2026).AddHours(12), D(2026)));

            // No finance link at all.
            expected["no link"] = (await FileAsync(context), new(FileType.Other));

            // An avatar image attached to an account keeps nothing, and its values are logged.
            file = await FileAsync(context, avatar: true);
            loser = await AccountLinkAsync(context, file, Newer, 3, D(2026), null, null, bank);
            expected["avatar"] = (file, new(FileType.Other));
            discards.AddRange(
            [
                (file, "FileType", "none", "Contract", loser),
                (file, "ValidFrom", "none", Iso(D(2026)), loser),
                (file, "IssuedBy", "none", bank.ToString(), loser),
            ]);

            var logger = new RecordingLogger();
            await FileDetailsPreflight.LogAsync(context, logger, CancellationToken.None);
            await MigrationRunner.MigrateAsync(context, CancellationToken.None);

            foreach (var (name, (id, details)) in expected)
            {
                var row = await context.FileMetadata.AsNoTracking().SingleAsync(f => f.Id == id);
                Assert.Equal((name, details), (name, new Details(row.FileType, row.ValidFrom, row.ValidTo, row.IssuedAt, row.IssuedBy)));
            }

            var warnings = logger.Entries.Where(e => e.Level == LogLevel.Warning).ToList();
            Assert.Equal(
                discards.Select(d => $"{d.File}|{d.Field}|{d.Kept}|{d.Value}|{d.Link}").Order(StringComparer.Ordinal),
                warnings.Select(w => $"{Argument(w, "FileId")}|{Argument(w, "Field")}|{Argument(w, "Kept")}|{Argument(w, "Discarded")}|{Argument(w, "LinkId")}")
                    .Order(StringComparer.Ordinal));

            var summary = Assert.Single(logger.Entries, e => e.Level == LogLevel.Information);
            Assert.Contains($"{discards.Count} value(s) on {discards.Select(d => d.File).Distinct().Count()} file(s)", summary.Message);
            Assert.DoesNotContain(logger.Messages, m => m.Contains(SecretName) || m.Contains("BANK") || m.Contains("INSURER"));

            // The link columns are gone, and the pre-flight has nothing left to say.
            Assert.Equal(0L, await RemainingLinkColumnsAsync(context));
            logger.Clear();
            await FileDetailsPreflight.LogAsync(context, logger, CancellationToken.None);
            Assert.Empty(logger.Entries);
        });
    }

    /// <summary>Every member of the five retired lists, against the table in issue #792 §4.</summary>
    [SkippableFact]
    public async Task Every_retired_type_maps_to_its_new_member()
    {
        await RunAsync(async context =>
        {
            FileType[] account =
            [
                FileType.Other, FileType.Correspondence, FileType.Statement, FileType.Contract, FileType.Tax, FileType.Documentation,
                FileType.InsurancePolicy, FileType.LoanAgreement, FileType.RepaymentSchedule, FileType.PurchaseAgreement,
                FileType.Valuation, FileType.Warranty, FileType.Registration, FileType.Prospectus,
            ];
            FileType[] contract = [FileType.Signed, FileType.Amendment, FileType.Correspondence, FileType.Other, FileType.Draft];
            FileType[] property =
            [
                FileType.Other, FileType.Deed, FileType.PurchaseAgreement, FileType.Valuation, FileType.Inspection,
                FileType.Registration, FileType.InsurancePolicy, FileType.Warranty, FileType.Receipt, FileType.Maintenance,
                FileType.Tax, FileType.Drawing,
            ];
            FileType[] tax = [FileType.TaxReturn, FileType.TaxAssessment, FileType.Documentation, FileType.Other];
            FileType[] transaction =
            [
                FileType.Receipt, FileType.Invoice, FileType.Other, FileType.CreditNote, FileType.Quote,
                FileType.PaymentConfirmation, FileType.Documentation,
            ];

            var expected = new List<(Guid File, FileType Type)>();
            foreach (var (types, attach) in new (FileType[], Func<Guid, int, Task<Guid>>)[]
            {
                (account, (file, type) => AccountLinkAsync(context, file, Newer, type)),
                (contract, (file, type) => ContractLinkAsync(context, file, Newer, type)),
                (property, (file, type) => PropertyLinkAsync(context, file, Newer, type)),
                (tax, (file, type) => TaxLinkAsync(context, file, Newer, type)),
                (transaction, (file, type) => TransactionLinkAsync(context, file, Newer, type)),
            })
            {
                for (var old = 0; old < types.Length; old++)
                {
                    var file = await FileAsync(context);
                    await attach(file, old);
                    expected.Add((file, types[old]));
                }
            }

            await MigrationRunner.MigrateAsync(context, CancellationToken.None);

            var stored = await context.FileMetadata.AsNoTracking().ToDictionaryAsync(f => f.Id, f => f.FileType);
            Assert.Equal(expected, expected.Select(e => (e.File, stored[e.File])));
        });
    }

    /// <summary>The performance note in issue #792 §10: 50 000 links are combined well inside the 30 s target.</summary>
    [SkippableFact]
    [Trait(PerfTier.TraitName, PerfTier.TraitValue)]
    public async Task Fifty_thousand_links_are_backfilled_inside_the_target()
    {
        PerfTier.SkipUnlessRequested(fixture.Available, fixture.SkipReason);
        await RunAsync(async context =>
        {
            await context.Database.ExecuteSqlRawAsync($"""
                SET FOREIGN_KEY_CHECKS = 0;
                INSERT INTO FileMetadata (Id, FileName, ContentType, SizeBytes, Sha256Hash, FinanceStoredObjectId, UploadedAtUtc)
                    SELECT UUID(), 'f.pdf', 'application/pdf', 3, SHA2(seq, 256), UUID(), '2026-01-01' FROM seq_1_to_10000;
                INSERT INTO ContractFiles (ContractFileId, ContractId, FileMetadataId, FileType, AttachedAtUtc, ValidFrom)
                    SELECT UUID(), UUID(), f.Id, seq - 1, DATE_ADD('2026-01-01', INTERVAL seq DAY), '2026-01-01'
                    FROM FileMetadata f, seq_1_to_5;
                SET FOREIGN_KEY_CHECKS = 1;
                """);
            Assert.Equal(50_000L, await MigrationSeam.CountAsync(context, "SELECT COUNT(*) FROM ContractFiles"));

            context.Database.SetCommandTimeout(120);
            var watch = Stopwatch.StartNew();
            await MigrationRunner.MigrateAsync(context, CancellationToken.None);

            Assert.True(watch.Elapsed < TimeSpan.FromSeconds(30), $"The migration took {watch.Elapsed}.");
            Assert.Equal(10_000L, await MigrationSeam.CountAsync(context, "SELECT COUNT(*) FROM FileMetadata WHERE ValidFrom IS NOT NULL"));
        });
    }

    [SkippableFact]
    public async Task A_fresh_database_has_nothing_to_report()
    {
        Skip.IfNot(fixture.Available, fixture.SkipReason);
        await DropAsync();
        await using (var server = fixture.CreateOdysseyContext())
        {
            await server.Database.ExecuteSqlRawAsync($"CREATE DATABASE `{Database}`");
        }

        try
        {
            await using var context = NewContext();
            var logger = new RecordingLogger();

            await FileDetailsPreflight.LogAsync(context, logger, CancellationToken.None);

            Assert.Empty(logger.Entries);
        }
        finally
        {
            await DropAsync();
        }
    }

    /// <summary>
    /// The log is the only record of what is discarded, so a pre-flight that cannot read stops the run with both
    /// migrations unapplied. A broken view
    /// stands in for a link table, so its columns are missing while the other tables' are there.
    /// </summary>
    [SkippableFact]
    public async Task A_failing_pre_flight_leaves_both_migrations_unapplied()
    {
        await RunAsync(async context =>
        {
            await context.Database.ExecuteSqlRawAsync("""
                CREATE TABLE Gone AS SELECT Id, FileMetadataId, AttachedAtUtc, `Type` FROM TransactionFiles;
                RENAME TABLE TransactionFiles TO TransactionFilesKept;
                CREATE VIEW TransactionFiles AS SELECT * FROM Gone;
                ALTER TABLE Gone DROP COLUMN AttachedAtUtc;
                """);

            using var services = new ServiceCollection().AddScoped(_ => NewContext()).BuildServiceProvider();
            var refusal = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                new OdysseyMigrationService(services, NullLogger<OdysseyMigrationService>.Instance).ExecuteAsync(CancellationToken.None));

            Assert.Contains("TransactionFiles.Type", refusal.Message);
            Assert.False(await MigrationSeam.HasRunAsync(context, CoupledMigrationNames.AddFileDetails));
        });
    }

    /// <summary>
    /// <c>RemoveFileLinkDetails</c> interrupted after its first drops: <c>AddFileDetails</c> is applied, so the pre-flight
    /// has nothing to do and does not fail on the missing columns.
    /// </summary>
    [SkippableFact]
    public async Task An_interrupted_removal_does_not_make_the_pre_flight_fail()
    {
        await RunAsync(async context =>
        {
            await MigrationSeam.MigrateToAsync(context, CoupledMigrationNames.AddFileDetails);
            await context.Database.ExecuteSqlRawAsync("ALTER TABLE TaxStatementFiles DROP COLUMN FileType");

            var logger = new RecordingLogger();
            await FileDetailsPreflight.LogAsync(context, logger, CancellationToken.None);

            Assert.Empty(logger.Entries);
        });
    }

    [SkippableFact]
    public async Task Down_restores_the_schema_with_the_columns_empty()
    {
        await RunAsync(async context =>
        {
            var file = await FileAsync(context);
            await TaxLinkAsync(context, file, Newer, 0);
            await MigrationRunner.MigrateAsync(context, CancellationToken.None);

            await MigrationSeam.MigrateToAsync(context, Before);

            Assert.Equal(FileDetailsBackfill.LinkColumns.Count, await RemainingLinkColumnsAsync(context));
            // 3 was Other in the retired list; 0 would claim every restored document is a tax return.
            Assert.Equal(3L, await MigrationSeam.CountAsync(context, "SELECT FileType FROM TaxStatementFiles"));
        });
    }

    // ── Helpers ──────────────────────────────────────────────────────────────

    private sealed record Details(
        FileType Type, DateTime? ValidFrom = null, DateTime? ValidTo = null, DateTime? IssuedAt = null, Guid? IssuedBy = null);

    private static string Iso(DateTime date) => date.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);

    private static object? Argument(LogEntry entry, string name) => entry.State.Single(pair => pair.Key == name).Value;

    private static Task<long> RemainingLinkColumnsAsync(OdysseyContext context) => MigrationSeam.CountAsync(context,
        "SELECT COUNT(*) FROM information_schema.COLUMNS WHERE TABLE_SCHEMA = DATABASE() AND ("
        + string.Join(" OR ", FileDetailsBackfill.LinkColumns.Select(c => $"(TABLE_NAME = '{c.Table}' AND COLUMN_NAME = '{c.Column}')"))
        + ")");

    private static async Task<Guid> ContactAsync(OdysseyContext context, string name)
    {
        var contact = new Contact
        {
            ContactId = Guid.NewGuid(),
            ExternalUid = $"urn:uuid:{Guid.NewGuid()}",
            NormalizedName = name,
            Type = ContactType.Organization,
            OrganizationDetails = new() { LegalName = name },
        };
        context.Contacts.Add(contact);
        await context.SaveChangesAsync();
        return contact.ContactId;
    }

    private static async Task<Guid> FileAsync(OdysseyContext context, bool avatar = false)
    {
        var id = Guid.NewGuid();
        await UncheckedAsync(context,
            $"INSERT INTO FileMetadata (Id, FileName, ContentType, SizeBytes, Sha256Hash, {(avatar ? "ContactAvatarStoredObjectId" : "FinanceStoredObjectId")}, UploadedAtUtc) "
            + $"VALUES ('{id}', '{SecretName}', 'application/pdf', 3, '{Guid.NewGuid():N}', '{Guid.NewGuid()}', '2026-01-01')");
        return id;
    }

    private static Task<Guid> AccountLinkAsync(OdysseyContext context, Guid file, DateTime attached, int type,
        DateTime? from = null, DateTime? to = null, DateTime? issued = null, Guid? issuer = null) =>
        ValidityLinkAsync(context, "AccountFiles", "Id", "AccountId", Guid.NewGuid(), file, attached, type, from, to, issued, issuer);

    private static Task<Guid> ContractLinkAsync(OdysseyContext context, Guid file, DateTime attached, int type,
        DateTime? from = null, DateTime? to = null, DateTime? issued = null, Guid? issuer = null, Guid? linkId = null) =>
        ValidityLinkAsync(context, "ContractFiles", "ContractFileId", "ContractId", linkId ?? Guid.NewGuid(), file, attached, type, from, to, issued, issuer);

    private static Task<Guid> PropertyLinkAsync(OdysseyContext context, Guid file, DateTime attached, int type,
        DateTime? from = null, DateTime? to = null, DateTime? issued = null, Guid? issuer = null) =>
        ValidityLinkAsync(context, "PropertyFiles", "PropertyFileId", "PropertyId", Guid.NewGuid(), file, attached, type, from, to, issued, issuer);

    private static async Task<Guid> ValidityLinkAsync(OdysseyContext context, string table, string key, string owner, Guid id,
        Guid file, DateTime attached, int type, DateTime? from, DateTime? to, DateTime? issued, Guid? issuer)
    {
        await UncheckedAsync(context,
            $"INSERT INTO {table} ({key}, {owner}, FileMetadataId, AttachedAtUtc, FileType, ValidFrom, ValidTo, IssuedAt, IssuedBy) "
            + $"VALUES ('{id}', '{Guid.NewGuid()}', '{file}', {Sql(attached)}, {type}, {Sql(from)}, {Sql(to)}, {Sql(issued)}, {(issuer is null ? "NULL" : $"'{issuer}'")})");
        return id;
    }

    private static Task<Guid> TaxLinkAsync(OdysseyContext context, Guid file, DateTime attached, int type) =>
        TypeLinkAsync(context, "TaxStatementFiles", "TaxStatementId", "FileType", file, attached, type);

    private static Task<Guid> TransactionLinkAsync(OdysseyContext context, Guid file, DateTime attached, int type) =>
        TypeLinkAsync(context, "TransactionFiles", "TransactionId", "Type", file, attached, type);

    private static async Task<Guid> TypeLinkAsync(
        OdysseyContext context, string table, string owner, string column, Guid file, DateTime attached, int type)
    {
        var id = Guid.NewGuid();
        await UncheckedAsync(context,
            $"INSERT INTO {table} (Id, {owner}, FileMetadataId, AttachedAtUtc, `{column}`) "
            + $"VALUES ('{id}', '{Guid.NewGuid()}', '{file}', {Sql(attached)}, {type})");
        return id;
    }

    private static string Sql(DateTime? date) =>
        date is { } value ? $"'{value.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture)}'" : "NULL";

    // The owners and stored objects are beside the point, so their keys are not checked for these inserts.
    private static Task UncheckedAsync(OdysseyContext context, string sql) =>
        context.Database.ExecuteSqlRawAsync($"SET FOREIGN_KEY_CHECKS = 0; {sql}; SET FOREIGN_KEY_CHECKS = 1;");

    private async Task RunAsync(Func<OdysseyContext, Task> test)
    {
        Skip.IfNot(fixture.Available, fixture.SkipReason);
        await fixture.CreateDatabaseAtMigrationAsync(Database, Before);
        try
        {
            await using var context = NewContext();
            await test(context);
        }
        finally
        {
            await DropAsync();
        }
    }

    private async Task DropAsync()
    {
        await using var server = fixture.CreateOdysseyContext();
        await server.Database.ExecuteSqlRawAsync($"DROP DATABASE IF EXISTS `{Database}`");
    }

    private OdysseyContext NewContext() => new(new DbContextOptionsBuilder<OdysseyContext>()
        .UseMySql(fixture.ConnectionStringFor(Database), ServerVersion.AutoDetect(fixture.OdysseyConnectionString))
        .Options);
}
