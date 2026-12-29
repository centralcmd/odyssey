namespace Odyssey.Dtos.Finance;

/// <summary>
/// The five document details of a stored file, on every contract that carries them. They belong to the file, so a holder
/// of several copies updates them all from one update with <see cref="FileDetailsExtensions.CopyDetailsFrom"/>.
/// </summary>
public interface IFileDetails
{
    FileType FileType { get; set; }

    DateTime? ValidFrom { get; set; }

    DateTime? ValidTo { get; set; }

    DateTime? IssuedAt { get; set; }

    Guid? IssuedBy { get; set; }
}

public static class FileDetailsExtensions
{
    public static void CopyDetailsFrom(this IFileDetails target, IFileDetails source)
    {
        target.FileType = source.FileType;
        target.ValidFrom = source.ValidFrom;
        target.ValidTo = source.ValidTo;
        target.IssuedAt = source.IssuedAt;
        target.IssuedBy = source.IssuedBy;
    }
}
