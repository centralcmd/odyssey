using System.Data.Common;
using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Odyssey.Context.Migrations;
using Odyssey.Dtos;

namespace Odyssey.MigrationService;

/// <summary>
/// Before <see cref="CoupledMigrationNames.AddFileDetails"/> combines the details of a file's attachments into one set
/// (issue #792 §11.3), logs every value it discards: one warning each, then a summary. Ids, field names, types and dates
/// only — never a file name, description or contact name.
/// </summary>
/// <remarks>
/// Read-only, and reads the same <see cref="FileDetailsBackfill.ResolvedLinks"/> the migration writes from. Unlike
/// <see cref="WeatherLinkPreflight"/>, a failure <b>propagates and stops the migration</b>: this log is the only record of
/// the discarded values. A schema with none of the link columns — a fresh database — is not a failure: there is nothing
/// to discard. A schema with only some of them is.
/// </remarks>
public static class FileDetailsPreflight
{
    private const string None = "none";

    /// <summary>One attachment value the migration does not keep.</summary>
    internal sealed record Discarded
    {
        public required Guid FileId { get; init; }

        public required string Field { get; init; }

        public required string Kept { get; init; }

        public required string Value { get; init; }

        public required string LinkTable { get; init; }

        public required Guid LinkId { get; init; }
    }

    public static async Task LogAsync(DbContext dbContext, ILogger logger, CancellationToken cancellationToken)
    {
        if (!dbContext.Database.IsRelational())
        {
            return;
        }

        // A database below the baseline is refused with its own message, never one about a missing column here.
        await MigrationRunner.GuardAgainstBaselineGapAsync(dbContext, MigrationBaseline.Current, cancellationToken);

        // Read whole before anything is logged, so a retried read never logs a value twice.
        var discarded = await dbContext.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            var pending = await dbContext.Database.GetPendingMigrationsAsync(cancellationToken);
            return pending.Any(id => CoupledMigrationNames.Matches(id, CoupledMigrationNames.AddFileDetails))
                ? await ReadDiscardedAsync(dbContext, cancellationToken)
                : null;
        });
        if (discarded is null)
        {
            return;
        }

        foreach (var value in discarded)
        {
            logger.LogWarning(
                "File details pre-flight: file {FileId} keeps {Field} {Kept}; {Discarded} from {LinkTable} {LinkId} is discarded.",
                value.FileId, value.Field, value.Kept, value.Value, value.LinkTable, value.LinkId);
        }

        logger.LogInformation(
            "File details pre-flight: {Values} value(s) on {Files} file(s) will be discarded. Keep this log; only a backup restores them.",
            discarded.Count, discarded.Select(d => d.FileId).Distinct().Count());
    }

    /// <summary>The values the migration would discard, or null when there are no link columns.</summary>
    internal static async Task<IReadOnlyList<Discarded>?> ReadDiscardedAsync(
        DbContext dbContext, CancellationToken cancellationToken)
    {
        await dbContext.Database.OpenConnectionAsync(cancellationToken);
        try
        {
            var connection = dbContext.Database.GetDbConnection();
            if (!await LinkColumnsExistAsync(connection, cancellationToken))
            {
                return null;
            }

            await using var command = connection.CreateCommand();
            command.CommandText = $"""
                SELECT r.*, f.ContactAvatarStoredObjectId IS NOT NULL AS IsAvatar
                FROM ({FileDetailsBackfill.ResolvedLinks}) r
                JOIN FileMetadata f ON f.Id = r.FileMetadataId
                ORDER BY r.FileMetadataId, r.Place
                """;

            var discarded = new List<Discarded>();
            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
            {
                Add(discarded, reader);
            }

            return discarded;
        }
        finally
        {
            await dbContext.Database.CloseConnectionAsync();
        }
    }

    private static void Add(List<Discarded> discarded, DbDataReader reader)
    {
        // An avatar image keeps no details at all.
        var isAvatar = Convert.ToInt64(reader["IsAvatar"], CultureInfo.InvariantCulture) != 0;

        foreach (var field in new[] { "FileType", "ValidFrom", "ValidTo", "IssuedAt", "IssuedBy" })
        {
            var value = Text(reader[field]);
            var kept = isAvatar ? None : Text(reader["Kept" + field]);
            if (value == None || value == kept)
            {
                continue;
            }

            discarded.Add(new Discarded
            {
                FileId = AsGuid(reader["FileMetadataId"]),
                Field = field,
                Kept = kept,
                Value = value,
                LinkTable = (string)reader["LinkTable"],
                LinkId = AsGuid(reader["LinkId"]),
            });
        }
    }

    private static string Text(object value) => value switch
    {
        DBNull => None,
        DateTime date => date.ToString("yyyy-MM-dd'T'HH:mm:ss.FFFFFF'Z'", CultureInfo.InvariantCulture),
        Guid guid => guid.ToString(),
        string text => text,
        _ => ((FileType)Convert.ToInt32(value, CultureInfo.InvariantCulture)).ToString(),
    };

    private static async Task<bool> LinkColumnsExistAsync(DbConnection connection, CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT TABLE_NAME, COLUMN_NAME FROM information_schema.COLUMNS WHERE TABLE_SCHEMA = DATABASE()
            """;
        var columns = new HashSet<(string, string)>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            columns.Add((reader.GetString(0), reader.GetString(1)));
        }

        var missing = FileDetailsBackfill.LinkColumns.Where(column => !columns.Contains(column)).ToList();
        if (missing.Count == FileDetailsBackfill.LinkColumns.Count)
        {
            return false;
        }

        if (missing.Count > 0)
        {
            throw new InvalidOperationException(
                "The file details pre-flight cannot read every attachment, so the migration is not started. Missing: "
                + string.Join(", ", missing.Select(column => $"{column.Table}.{column.Column}")) + ".");
        }

        return true;
    }

    private static Guid AsGuid(object value) => value is Guid guid ? guid : Guid.Parse((string)value);
}
