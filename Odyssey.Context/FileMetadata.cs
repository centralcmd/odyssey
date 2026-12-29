using System.ComponentModel.DataAnnotations;
using Microsoft.EntityFrameworkCore;
using Odyssey.Dtos;

namespace Odyssey.Context;

[Index(nameof(UploadedByUserId))]
[Index(nameof(UploadedAtUtc))]
[Index(nameof(Sha256Hash))]
[Index(nameof(IssuedBy))]
[Index(nameof(UploadedByUserId), nameof(Sha256Hash), nameof(SizeBytes))]
public class FileMetadata
{
    [Key]
    public required Guid Id { get; set; }

    public string? UploadedByUserId { get; set; }

    [Required]
    [MaxLength(256)]
    public required string FileName { get; set; }

    [Required]
    [MaxLength(256)]
    public required string ContentType { get; set; }

    [Required]
    [Range(0, long.MaxValue)]
    public required long SizeBytes { get; set; }

    [Required]
    [MaxLength(64)]
    public required string Sha256Hash { get; set; }

    // The bytes live on the object store, in exactly one of the three stored-object columns below
    // (CK_FileMetadata_ExactlyOneSource). Bytes never live in the database.

    /// <summary>The bytes on the store, feature <c>FinanceFiles</c> (RESTRICT, issue #448 §4.1).</summary>
    public Guid? FinanceStoredObjectId { get; set; }

    /// <summary>The bytes on the store, feature <c>JournalFiles</c> (RESTRICT, issue #448 §4.1).</summary>
    public Guid? JournalStoredObjectId { get; set; }

    /// <summary>The bytes on the store, feature <c>ContactAvatars</c> (RESTRICT, issue #448 §4.1).</summary>
    public Guid? ContactAvatarStoredObjectId { get; set; }

    /// <summary>The bytes on the store, feature <c>LibraryFiles</c> (RESTRICT; book attachments, #527).</summary>
    public Guid? LibraryStoredObjectId { get; set; }

    [MaxLength(256)]
    public string? Description { get; set; }

    [Required]
    public required DateTime UploadedAtUtc { get; set; }

    // The document details (issue #792): once per file, whatever it is attached to. Written only by FileService.

    [Required]
    public FileType FileType { get; set; } = FileType.Other;

    /// <summary>When the document takes effect (e.g. policy start date). Optional.</summary>
    public DateTime? ValidFrom { get; set; }

    /// <summary>When the document expires (e.g. policy end, warranty expiry). Optional.</summary>
    public DateTime? ValidTo { get; set; }

    /// <summary>Date the document was issued/signed. Optional.</summary>
    public DateTime? IssuedAt { get; set; }

    /// <summary>
    /// The issuing contact (e.g. bank, insurer). Optional. A real FK with <c>ON DELETE SET NULL</c>, declared in
    /// <see cref="OdysseyContext"/> with no navigation, so no write can reach a <see cref="Contact"/> through it.
    /// </summary>
    public Guid? IssuedBy { get; set; }
}
