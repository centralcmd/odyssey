namespace Odyssey.Dtos.Finance;

/// <summary>A document attached to a property (issue #210 §5.2).</summary>
public sealed record ExistingPropertyFile : IAttributedFile
{
    public required Guid PropertyFileId { get; set; }

    public required Guid PropertyId { get; set; }

    public required ExistingFileMetadata FileMetadata { get; set; }

    public string? AttachedByUserId { get; set; }

    /// <summary>
    /// The display label for <see cref="AttachedByUserId"/>, resolved at the API edge under the
    /// CALLER's own claims (issue #106); <c>null</c> on any surface that does not resolve it.
    /// </summary>
    public string? AttachedByName { get; set; }

    public required DateTime AttachedAtUtc { get; set; }
}
