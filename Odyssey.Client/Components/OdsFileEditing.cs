using Odyssey.Dtos;
using Odyssey.Dtos.Finance;
using Odyssey.Dtos.Journal;

namespace Odyssey.Client.Components;

// ─────────────────────────────────────────────────────────────────────────────
//  Editing a stored file (Odyssey Design System · components/EditFileDialog): what
//  OdsFilesTable, OdsFilesEditDialog and the journal file rows share. The components
//  stay free of API calls; Services/FileDetailsEditor implements the interface.
// ─────────────────────────────────────────────────────────────────────────────

/// <summary>What the caller could read of the contacts an issuer is resolved through.</summary>
public enum OdsContactsState
{
    /// <summary>Not needed yet, or still loading.</summary>
    Pending = 0,

    Ready,

    /// <summary>The caller has no <c>contacts.read</c>; contacts are never requested.</summary>
    Withheld,

    /// <summary>The read failed.</summary>
    Failed,
}

/// <summary>A field of the Edit file dialog, in reading order: focus goes to the first one in error.</summary>
public enum OdsFileField
{
    Name,
    Description,
    FileType,
    ValidFrom,
    ValidTo,
    IssuedAt,
    IssuedBy,
}

/// <summary>A file's editable fields: what the dialog reads and what it saves.</summary>
public sealed record OdsFileEdit
{
    public required string Name { get; init; }

    public string? Description { get; init; }

    /// <summary>The <see cref="Odyssey.Dtos.FileType"/> key; empty until one is picked.</summary>
    public required string FileType { get; init; }

    public DateTime? ValidFrom { get; init; }

    public DateTime? ValidTo { get; init; }

    public DateTime? IssuedAt { get; init; }

    /// <summary>The issuing contact's id, or the temporary id of one created in the picker.</summary>
    public string? IssuedBy { get; init; }

    public static OdsFileEdit From(FileMetadataResponse file) => new()
    {
        Name = file.FileName,
        Description = file.Description,
        FileType = file.FileType.ToString(),
        ValidFrom = file.ValidFrom,
        ValidTo = file.ValidTo,
        IssuedAt = file.IssuedAt,
        IssuedBy = file.IssuedBy?.ToString(),
    };

    /// <summary>Whether one of the five document details differs. Unchanged details are not sent, so a rename neither
    /// writes back old values nor fails on a file that takes no details.</summary>
    public bool DetailsDifferFrom(OdsFileEdit read) =>
        FileType != read.FileType || ValidFrom != read.ValidFrom || ValidTo != read.ValidTo
        || IssuedAt != read.IssuedAt || IssuedBy != read.IssuedBy;
}

/// <summary>The outcome of reading a file for editing: the file, missing, or neither (a read worth trying again).</summary>
public sealed record OdsFileLoad(OdsFileEdit? File, bool Missing = false);

/// <summary>The outcome of a save. Words shown to the user are already cleaned for display.</summary>
public sealed record OdsFileSaveResult
{
    /// <summary>The file as the server stored it; null when nothing was saved.</summary>
    public FileMetadataResponse? Saved { get; init; }

    /// <summary>The file no longer exists.</summary>
    public bool Missing { get; init; }

    /// <summary>Messages that belong on a field.</summary>
    public IReadOnlyDictionary<OdsFileField, string> FieldErrors { get; init; } = new Dictionary<OdsFileField, string>();

    /// <summary>A message for the top of the dialog.</summary>
    public string? Message { get; init; }

    /// <summary>The file read again, after its stored issuer was refused and the caller can't pick another.</summary>
    public OdsFileEdit? Reread { get; init; }
}

/// <summary>A contact the picker staged whose create failed.</summary>
public sealed record OdsFailedContact(string TempId, string Message);

/// <summary>
/// What a files surface needs to show and edit document details. One per surface: it holds that surface's contacts and
/// staged contact creates.
/// </summary>
public interface IFileDetailsEditor
{
    /// <summary>The caller holds <c>files.update</c> and <c>files.read</c>; nothing else decides whether Edit is offered.</summary>
    bool CanEdit { get; }

    /// <summary>Every contact, archived ones included, so a stored issuer keeps its name.</summary>
    IReadOnlyList<ExistingContact> Contacts { get; }

    OdsContactsState ContactsState { get; }

    /// <summary>Stages a contact from the issuer picker; null when the caller may not create one.</summary>
    Func<string, string, OdsOption?>? CreateContact { get; }

    OdsFailedContact? FailedContact { get; }

    /// <summary>
    /// Whether a save raises its "File updated." toast. Off inside another dialog, where a toast would sit outside the
    /// modal; that host announces it instead.
    /// </summary>
    bool ToastOnSave { get; set; }

    /// <summary>Raised when any of the state above changed.</summary>
    event Action? Changed;

    /// <summary>
    /// Raised with every file saved on any surface, this one included. A holder of file copies updates them here; it is
    /// the only signal, so two open records showing one file never disagree.
    /// </summary>
    event Action<FileMetadataResponse> FileUpdated;

    /// <summary>Reads the caller's claims. Safe to call more than once.</summary>
    Task InitializeAsync();

    /// <summary>Loads the contacts, once and only for a caller who may read them. Call it when an issuer has to be named.</summary>
    Task LoadContactsAsync();

    /// <summary>
    /// The id the server knows an issuer by, once every staged create has settled; null when that contact's create failed.
    /// </summary>
    Task<string?> ResolveIssuerAsync(string? issuedBy);

    /// <summary>Reads the file fresh, for the dialog.</summary>
    Task<OdsFileLoad> LoadAsync(Guid fileId);

    /// <summary>Saves the edit. <paramref name="read"/> is what the dialog started from.</summary>
    Task<OdsFileSaveResult> SaveAsync(Guid fileId, OdsFileEdit read, OdsFileEdit edit);
}

/// <summary>
/// The one rule for how a file's issuer reads (Odyssey Design System · FileDetailsText <c>issuer</c>), shared by the
/// table, the details line and the dialog.
/// </summary>
public static class OdsFileIssuer
{
    public const string Unknown = "Unknown contact";
    public const string Hidden = "Contact hidden";
    public const string Unavailable = "Contact unavailable";

    /// <summary>The issuer in words, or null when none is set.</summary>
    public static string? Text(Guid? issuedBy, IReadOnlyList<ExistingContact>? contacts, OdsContactsState state)
    {
        if (issuedBy is not { } id)
        {
            return null;
        }

        return state switch
        {
            OdsContactsState.Withheld => Hidden,
            OdsContactsState.Failed => Unavailable,
            OdsContactsState.Pending => "Loading…",
            _ => contacts?.FirstOrDefault(c => c.ContactId == id) is { } contact ? OdsContactOptions.NameOf(contact) : Unknown,
        };
    }
}

/// <summary>The date rules of a file's details, shared by the Edit file dialog and the attach dialog.</summary>
public static class OdsFileDateRules
{
    public const string RangeError = "“Valid to” can’t be before “Valid from”.";

    public static string YearError { get; } =
        $"Enter a year between {FileDetailsBounds.MinYear} and {FileDetailsBounds.MaxYear}.";

    /// <summary>One message per date in error; the range is said on Valid to.</summary>
    public static Dictionary<OdsFileField, string> Check(DateTime? validFrom, DateTime? validTo, DateTime? issuedAt)
    {
        var errors = new Dictionary<OdsFileField, string>();
        foreach (var (field, date) in new[] { (OdsFileField.ValidFrom, validFrom), (OdsFileField.ValidTo, validTo), (OdsFileField.IssuedAt, issuedAt) })
        {
            if (date is { } value && value.Year is < FileDetailsBounds.MinYear or > FileDetailsBounds.MaxYear)
            {
                errors[field] = YearError;
            }
        }

        if (!errors.ContainsKey(OdsFileField.ValidFrom) && !errors.ContainsKey(OdsFileField.ValidTo)
            && validFrom is { } from && validTo is { } to && to.Date < from.Date)
        {
            errors[OdsFileField.ValidTo] = RangeError;
        }

        return errors;
    }
}
