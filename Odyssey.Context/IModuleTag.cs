namespace Odyssey.Context;

/// <summary>
/// The columns every module-local tag shares (journal, task, photo, recipe, book and transaction tags), so one
/// generic service can list, create, update, archive and delete them. Each entity keeps its own key column
/// (<c>JournalTagId</c>, <c>PhotoTagId</c>, …), which the service reads from the EF model rather than from here.
/// </summary>
/// <remarks>
/// A plain CLR interface: EF Core maps no interfaces, so implementing it changes nothing in the model or the
/// schema. <see cref="NewsTag"/> does not implement it: its archival column is <c>ArchivedAtUtc</c> and its
/// uniqueness rides on <c>NameKey</c>.
/// </remarks>
public interface IModuleTag
{
    string Name { get; set; }

    string? Description { get; set; }

    DateTime? Archived { get; set; }

    /// <summary>A <c>TagIcons</c> catalogue key, or <c>null</c> for the default icon.</summary>
    string? Icon { get; set; }

    /// <summary>An optional <c>#RRGGBB</c> colour, or <c>null</c> for none.</summary>
    string? Color { get; set; }
}
