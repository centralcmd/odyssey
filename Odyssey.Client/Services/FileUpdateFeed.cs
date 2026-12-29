using Odyssey.Client.Components;
using Odyssey.Dtos.Finance;

namespace Odyssey.Client.Services;

/// <summary>
/// Says that a stored file's name or details changed. One file shows in many places at once (two open records, a journal
/// day and its draft), so every surface that holds a copy listens and updates it, whichever one saved.
/// </summary>
public sealed class FileUpdateFeed
{
    public event Action<FileMetadataResponse>? Updated;

    public void Publish(FileMetadataResponse file) => Updated?.Invoke(file);
}

/// <summary>What the file surfaces do with a file's metadata.</summary>
public static class FileMetadataMapping
{
    /// <summary>Copies an update into every held copy of that file.</summary>
    public static void Apply(this IEnumerable<ExistingFileMetadata> held, FileMetadataResponse updated)
    {
        foreach (var file in held.Where(f => f.Id == updated.Id))
        {
            file.FileName = updated.FileName;
            file.Description = updated.Description;
            file.CopyDetailsFrom(updated);
        }
    }

    /// <summary>Copies an update into every held copy of that file.</summary>
    public static void Apply(this IEnumerable<FileMetadataResponse> held, FileMetadataResponse updated)
    {
        foreach (var file in held.Where(f => f.Id == updated.Id))
        {
            file.FileName = updated.FileName;
            file.Description = updated.Description;
            file.CopyDetailsFrom(updated);
        }
    }

    /// <summary>The file as an <see cref="OdsFilesTable"/> row.</summary>
    public static OdsFilesRow ToFilesRow(this ExistingFileMetadata file, IReadOnlyList<OdsFilesRowStatusBadge>? badges = null) => new()
    {
        Id = file.Id.ToString(),
        Name = file.FileName,
        FileType = file.FileType,
        ContentType = file.ContentType,
        SizeBytes = file.SizeBytes,
        UploadedAtUtc = file.UploadedAtUtc,
        Description = file.Description,
        ValidFrom = file.ValidFrom,
        ValidTo = file.ValidTo,
        IssuedAt = file.IssuedAt,
        IssuedBy = file.IssuedBy,
        StatusBadges = badges ?? [],
    };
}
