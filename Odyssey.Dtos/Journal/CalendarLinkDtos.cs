namespace Odyssey.Dtos.Journal;

/// <summary>
/// A file attached to a calendar event or series (issue #521 §5.3). The id and the link date are calendar data under
/// <c>calendar.read</c>; the name, content type, size, upload time and
/// document details are <see langword="null"/> without <c>files.read</c>.
/// </summary>
public sealed record CalendarLinkFileDto
{
    public required Guid FileId { get; set; }

    public required DateTime CreatedAt { get; set; }

    public string? FileName { get; set; }

    public string? ContentType { get; set; }

    public long? SizeBytes { get; set; }

    public DateTime? UploadedAtUtc { get; set; }

    public FileType? FileType { get; set; }

    /// <summary>When the document takes effect. Optional.</summary>
    public DateTime? ValidFrom { get; set; }

    /// <summary>When the document expires. Optional.</summary>
    public DateTime? ValidTo { get; set; }

    /// <summary>Date the document was issued/signed. Optional.</summary>
    public DateTime? IssuedAt { get; set; }

    /// <summary>The issuing contact's id alone; its name needs <c>contacts.read</c>. Optional.</summary>
    public Guid? IssuedBy { get; set; }
}

/// <summary>
/// A library photo linked to a calendar event or series (issue #521 §5.3). Id, gallery position and link date are
/// calendar data; the title and file name are <see langword="null"/>, and <see cref="ThumbnailsReady"/> is false, without
/// <c>photos.read</c> (SF3).
/// </summary>
public sealed record CalendarLinkPhotoDto
{
    public required Guid PhotoId { get; set; }

    public required int Position { get; set; }

    public required DateTime CreatedAt { get; set; }

    public string? Title { get; set; }

    public string? FileName { get; set; }

    /// <summary>
    /// The library photo's own <c>Favourited</c> timestamp (UTC; null = not a favourite), so the shared photo tile can
    /// draw its heart without a per-photo <c>GET /api/photos/{id}</c>. Null without
    /// <c>photos.read</c> (<c>CalendarLinkVisibility</c>).
    /// </summary>
    public DateTime? Favourited { get; set; }

    /// <summary>The library photo's own <c>Archived</c> timestamp (UTC; null = live), for the tile's "Archived" badge. Null without <c>photos.read</c>.</summary>
    public DateTime? Archived { get; set; }

    public bool ThumbnailsReady { get; set; }
}

/// <summary>Whether a calendar <c>.ics</c> export carries its attached files and photos (issue #521 §5.4).</summary>
public enum IcsAttachmentsMode
{
    /// <summary>Every linked file and photo travels inline (or as a reference to content already written).</summary>
    Include = 0,

    /// <summary>No <c>ATTACH</c> is written, and neither <c>files.read</c> nor <c>photos.read</c> is needed.</summary>
    Omit = 1,
}
