namespace Odyssey.Context;

/// <summary>
/// A row linking one stored file to the aggregate that owns it — an account, transaction, tax
/// statement, contract or property (issue #287 H3). Every link table carries these columns under these
/// names and a unique index on <c>(owner id, FileMetadataId)</c>, which is what lets one service hold
/// the attach / detach / list rules for all five instead of five drifting copies.
/// </summary>
public interface IOwnedFileLink
{
    Guid FileMetadataId { get; }

    FileMetadata? FileMetadata { get; }

    string? AttachedByUserId { get; set; }

    DateTime AttachedAtUtc { get; set; }
}
