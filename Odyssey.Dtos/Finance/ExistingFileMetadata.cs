namespace Odyssey.Dtos.Finance;

public sealed record ExistingFileMetadata : IFileDetails
{
    public required Guid Id { get; set; }

    public string? UploadedByUserId { get; set; }

    /// <summary>
    /// The display label for <see cref="UploadedByUserId"/>, resolved at the API edge under the
    /// CALLER's own claims (issue #106). It accompanies the id rather than replacing it — a
    /// read-modify-write round trip still needs the identifier — and it is <c>null</c> on any
    /// surface that does not resolve it, never a fallback rendered from the id.
    /// </summary>
    public string? UploadedByName { get; set; }

    public required string FileName { get; set; }

    public required string ContentType { get; set; }

    public required long SizeBytes { get; set; }

    public string? Description { get; set; }

    public required DateTime UploadedAtUtc { get; set; }

    public FileType FileType { get; set; }

    /// <summary>When the document takes effect. Optional.</summary>
    public DateTime? ValidFrom { get; set; }

    /// <summary>When the document expires. Optional.</summary>
    public DateTime? ValidTo { get; set; }

    /// <summary>Date the document was issued/signed. Optional.</summary>
    public DateTime? IssuedAt { get; set; }

    /// <summary>The issuing contact's id alone; its name needs <c>contacts.read</c>. Optional.</summary>
    public Guid? IssuedBy { get; set; }
}
