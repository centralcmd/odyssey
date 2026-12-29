using System.ComponentModel.DataAnnotations;

namespace Odyssey.Dtos.Finance;

/// <summary>
/// What a file is, when it is in force and who issued it (issue #792) — stored once on the file, so the same values show
/// everywhere it is attached. In a request this is a <b>full replacement</b>: an omitted date or issuer clears the stored
/// value.
/// </summary>
public sealed record FileDetails
{
    /// <summary>
    /// Carries the C# <c>required</c> modifier because <c>[Required]</c> is a no-op on a non-nullable value type: an
    /// omitted key would silently reset the type to <see cref="FileType.Other"/> instead of being a <c>400</c>.
    /// </summary>
    [EnumDataType(typeof(FileType))]
    public required FileType FileType { get; set; }

    /// <summary>When the document takes effect (e.g. policy start date). Optional.</summary>
    public DateTime? ValidFrom { get; set; }

    /// <summary>When the document expires (e.g. policy end, warranty expiry). Optional.</summary>
    public DateTime? ValidTo { get; set; }

    /// <summary>Date the document was issued/signed. Optional.</summary>
    public DateTime? IssuedAt { get; set; }

    /// <summary>
    /// The issuing contact's id. Optional. The id alone: resolving the name here would move a contact attribute onto
    /// responses that need no <c>contacts.read</c> (issue #146 §7.3).
    /// </summary>
    public Guid? IssuedBy { get; set; }
}

public sealed record FileMetadataResponse : IFileDetails
{
    public required Guid Id { get; set; }

    public required string FileName { get; set; }

    public required string ContentType { get; set; }

    public required long SizeBytes { get; set; }

    public required string Sha256Hash { get; set; }

    public required DateTime UploadedAtUtc { get; set; }

    public string? Description { get; set; }

    public FileType FileType { get; set; }

    /// <inheritdoc cref="FileDetails.ValidFrom"/>
    public DateTime? ValidFrom { get; set; }

    /// <inheritdoc cref="FileDetails.ValidTo"/>
    public DateTime? ValidTo { get; set; }

    /// <inheritdoc cref="FileDetails.IssuedAt"/>
    public DateTime? IssuedAt { get; set; }

    /// <inheritdoc cref="FileDetails.IssuedBy"/>
    public Guid? IssuedBy { get; set; }
}

public sealed record FileUploadResponse
{
    public required Guid Id { get; set; }

    public required string FileName { get; set; }

    public required string ContentType { get; set; }

    public required long SizeBytes { get; set; }

    public required string Sha256Hash { get; set; }

    public required DateTime UploadedAtUtc { get; set; }

    public string? Description { get; set; }

    public FileType FileType { get; set; }

    /// <inheritdoc cref="FileDetails.ValidFrom"/>
    public DateTime? ValidFrom { get; set; }

    /// <inheritdoc cref="FileDetails.ValidTo"/>
    public DateTime? ValidTo { get; set; }

    /// <inheritdoc cref="FileDetails.IssuedAt"/>
    public DateTime? IssuedAt { get; set; }

    /// <inheritdoc cref="FileDetails.IssuedBy"/>
    public Guid? IssuedBy { get; set; }
}

public sealed record FileListItem : IFileDetails
{
    public required Guid Id { get; set; }

    public required string FileName { get; set; }

    public required string ContentType { get; set; }

    public required long SizeBytes { get; set; }

    public required DateTime UploadedAtUtc { get; set; }

    public string? Description { get; set; }

    public FileType FileType { get; set; }

    /// <inheritdoc cref="FileDetails.ValidFrom"/>
    public DateTime? ValidFrom { get; set; }

    /// <inheritdoc cref="FileDetails.ValidTo"/>
    public DateTime? ValidTo { get; set; }

    /// <inheritdoc cref="FileDetails.IssuedAt"/>
    public DateTime? IssuedAt { get; set; }

    /// <inheritdoc cref="FileDetails.IssuedBy"/>
    public Guid? IssuedBy { get; set; }
}

/// <summary>
/// Both bounds match the <c>FileMetadata</c> columns (issue #247). A <c>FileName</c> that passes the bound
/// is still sanitized server-side exactly as an upload's is.
/// </summary>
public sealed record UpdateFileMetadataRequest
{
    [StringLength(256)]
    public string? Description { get; set; }

    [StringLength(256)]
    public string? FileName { get; set; }

    /// <summary>
    /// The file's document details, replaced as a whole. <see langword="null"/> or absent leaves the stored details
    /// unchanged and unvalidated, so a rename can neither clear them nor fail on an old inverted date pair.
    /// </summary>
    public FileDetails? Details { get; set; }
}
