#nullable enable

namespace Odyssey.Context.Migrations;

/// <summary>
/// The one definition of how <see cref="CoupledMigrationNames.AddFileDetails"/> combines the details of a file's
/// attachments into the file's own (issue #792 §11.1): the newest attachment that has a value wins, per field. The
/// migration writes the result and the pre-flight in <c>Odyssey.MigrationService</c> logs what it discards, both from
/// <see cref="ResolvedLinks"/>, so the log cannot disagree with the data.
/// </summary>
/// <remarks>Frozen with the migration: the type numbers below are the retired per-table enums, which no longer exist in code.</remarks>
public static class FileDetailsBackfill
{
    /// <summary>
    /// One row per finance attachment: its own values, and the values its file ends up with (<c>Kept…</c>).
    /// <c>Other</c> and an unknown type read as null, "no value".
    /// </summary>
    /// <remarks>
    /// The order is attach time, then table, then link id, all in SQL, because a Guid sorts differently in C#. The two
    /// <c>Pair…</c> dates are those of the newest attachment that has either date; they replace a combined pair whose end
    /// falls before its start. A single link that already held such a pair is its own newest pair, so it is copied as is.
    /// </remarks>
    public const string ResolvedLinks = """
        SELECT
            w.FileMetadataId, w.LinkTable, w.LinkId, w.Place,
            w.FileType, w.ValidFrom, w.ValidTo, w.IssuedAt, w.IssuedBy,
            w.KeptFileType, w.KeptIssuedAt, w.KeptIssuedBy,
            CASE WHEN DATE(w.NewestValidTo) < DATE(w.NewestValidFrom) THEN w.PairValidFrom ELSE w.NewestValidFrom END AS KeptValidFrom,
            CASE WHEN DATE(w.NewestValidTo) < DATE(w.NewestValidFrom) THEN w.PairValidTo ELSE w.NewestValidTo END AS KeptValidTo
        FROM (
            SELECT
                l.*,
                ROW_NUMBER() OVER (PARTITION BY l.FileMetadataId ORDER BY l.AttachedAtUtc DESC, l.TableOrder, l.LinkId) AS Place,
                FIRST_VALUE(l.FileType) OVER (PARTITION BY l.FileMetadataId ORDER BY l.FileType IS NULL, l.AttachedAtUtc DESC, l.TableOrder, l.LinkId) AS KeptFileType,
                FIRST_VALUE(l.ValidFrom) OVER (PARTITION BY l.FileMetadataId ORDER BY l.ValidFrom IS NULL, l.AttachedAtUtc DESC, l.TableOrder, l.LinkId) AS NewestValidFrom,
                FIRST_VALUE(l.ValidTo) OVER (PARTITION BY l.FileMetadataId ORDER BY l.ValidTo IS NULL, l.AttachedAtUtc DESC, l.TableOrder, l.LinkId) AS NewestValidTo,
                FIRST_VALUE(l.ValidFrom) OVER (PARTITION BY l.FileMetadataId ORDER BY l.ValidFrom IS NULL AND l.ValidTo IS NULL, l.AttachedAtUtc DESC, l.TableOrder, l.LinkId) AS PairValidFrom,
                FIRST_VALUE(l.ValidTo) OVER (PARTITION BY l.FileMetadataId ORDER BY l.ValidFrom IS NULL AND l.ValidTo IS NULL, l.AttachedAtUtc DESC, l.TableOrder, l.LinkId) AS PairValidTo,
                FIRST_VALUE(l.IssuedAt) OVER (PARTITION BY l.FileMetadataId ORDER BY l.IssuedAt IS NULL, l.AttachedAtUtc DESC, l.TableOrder, l.LinkId) AS KeptIssuedAt,
                FIRST_VALUE(l.IssuedBy) OVER (PARTITION BY l.FileMetadataId ORDER BY l.IssuedBy IS NULL, l.AttachedAtUtc DESC, l.TableOrder, l.LinkId) AS KeptIssuedBy
            FROM (
                SELECT FileMetadataId, AttachedAtUtc, 1 AS TableOrder, 'AccountFiles' AS LinkTable, Id AS LinkId,
                    CASE FileType WHEN 1 THEN 3 WHEN 2 THEN 22 WHEN 3 THEN 2 WHEN 4 THEN 23 WHEN 5 THEN 6 WHEN 6 THEN 10
                        WHEN 7 THEN 12 WHEN 8 THEN 20 WHEN 9 THEN 16 WHEN 10 THEN 26 WHEN 11 THEN 27 WHEN 12 THEN 19
                        WHEN 13 THEN 15 END AS FileType,
                    ValidFrom, ValidTo, IssuedAt, IssuedBy
                FROM AccountFiles
                UNION ALL
                SELECT FileMetadataId, AttachedAtUtc, 2, 'ContractFiles', ContractFileId,
                    CASE FileType WHEN 0 THEN 21 WHEN 1 THEN 1 WHEN 2 THEN 3 WHEN 4 THEN 7 END,
                    ValidFrom, ValidTo, IssuedAt, IssuedBy
                FROM ContractFiles
                UNION ALL
                SELECT FileMetadataId, AttachedAtUtc, 3, 'PropertyFiles', PropertyFileId,
                    CASE FileType WHEN 1 THEN 5 WHEN 2 THEN 16 WHEN 3 THEN 26 WHEN 4 THEN 9 WHEN 5 THEN 19 WHEN 6 THEN 10
                        WHEN 7 THEN 27 WHEN 8 THEN 18 WHEN 9 THEN 13 WHEN 10 THEN 23 WHEN 11 THEN 8 END,
                    ValidFrom, ValidTo, IssuedAt, IssuedBy
                FROM PropertyFiles
                UNION ALL
                SELECT FileMetadataId, AttachedAtUtc, 4, 'TaxStatementFiles', Id,
                    CASE FileType WHEN 0 THEN 25 WHEN 1 THEN 24 WHEN 2 THEN 6 END,
                    NULL, NULL, NULL, NULL
                FROM TaxStatementFiles
                UNION ALL
                SELECT FileMetadataId, AttachedAtUtc, 5, 'TransactionFiles', Id,
                    CASE `Type` WHEN 0 THEN 18 WHEN 1 THEN 11 WHEN 3 THEN 4 WHEN 4 THEN 17 WHEN 5 THEN 14 WHEN 6 THEN 6 END,
                    NULL, NULL, NULL, NULL
                FROM TransactionFiles
            ) l
        ) w
        """;

    /// <summary>
    /// Writes the kept values onto each attached file. A contact's avatar image holds no details, so it is skipped even
    /// when it is attached to a finance record.
    /// </summary>
    public const string Apply = $"""
        UPDATE FileMetadata f
        JOIN ({ResolvedLinks}) r ON r.FileMetadataId = f.Id AND r.Place = 1
        SET f.FileType = COALESCE(r.KeptFileType, 0),
            f.ValidFrom = r.KeptValidFrom,
            f.ValidTo = r.KeptValidTo,
            f.IssuedAt = r.KeptIssuedAt,
            f.IssuedBy = r.KeptIssuedBy
        WHERE f.ContactAvatarStoredObjectId IS NULL
        """;

    /// <summary>The link columns <see cref="ResolvedLinks"/> reads, for a caller that must know they exist first.</summary>
    public static IReadOnlyList<(string Table, string Column)> LinkColumns { get; } =
    [
        .. new[] { "AccountFiles", "ContractFiles", "PropertyFiles" }.SelectMany(table =>
            new[] { "FileType", "ValidFrom", "ValidTo", "IssuedAt", "IssuedBy" }.Select(column => (table, column))),
        ("TaxStatementFiles", "FileType"),
        ("TransactionFiles", "Type"),
    ];
}
