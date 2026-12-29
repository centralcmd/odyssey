using System.Net;
using Microsoft.AspNetCore.Components.Authorization;
using MudBlazor;
using Odyssey.ApiClient;
using Odyssey.ApiClient.Resources;
using Odyssey.Client.Authorization;
using Odyssey.Client.Components;
using Odyssey.Dtos;
using Odyssey.Dtos.Authorization;
using Odyssey.Dtos.Finance;
using Odyssey.Dtos.Journal;

namespace Odyssey.Client.Services;

/// <summary>
/// The one implementation of <see cref="IFileDetailsEditor"/>, behind every place that shows a file's details. Registered
/// <b>transient</b>, like the contact creator it owns: the temporary contact ids belong to one surface.
/// </summary>
public sealed class FileDetailsEditor : IFileDetailsEditor
{
    public const string SavedText = "File updated.";

    private readonly IFilesApiClient files;
    private readonly IReferenceDataCache referenceData;
    private readonly IContactQuickCreate contactCreator;
    private readonly AuthenticationStateProvider authenticationState;
    private readonly ISnackbar snackbar;
    private readonly FileUpdateFeed feed;

    private Task? initializing;
    private Task? loadingContacts;
    private bool canReadContacts;

    public FileDetailsEditor(
        IFilesApiClient files,
        IReferenceDataCache referenceData,
        IContactQuickCreate contactCreator,
        AuthenticationStateProvider authenticationState,
        ISnackbar snackbar,
        FileUpdateFeed feed)
    {
        this.files = files;
        this.referenceData = referenceData;
        this.contactCreator = contactCreator;
        this.authenticationState = authenticationState;
        this.snackbar = snackbar;
        this.feed = feed;
        contactCreator.OnCreateFailedInPlace = (tempId, message) =>
        {
            FailedContact = new OdsFailedContact(tempId, message);
            Changed?.Invoke();
        };
    }

    public bool CanEdit { get; private set; }

    public IReadOnlyList<ExistingContact> Contacts { get; private set; } = [];

    public OdsContactsState ContactsState { get; private set; }

    public Func<string, string, OdsOption?>? CreateContact { get; private set; }

    public OdsFailedContact? FailedContact { get; private set; }

    public bool ToastOnSave { get; set; } = true;

    public event Action? Changed;

    // Subscribed to the scoped feed only while a surface listens, so this transient object has nothing to clean up.
    private Action<FileMetadataResponse>? fileUpdated;

    public event Action<FileMetadataResponse> FileUpdated
    {
        add
        {
            if (fileUpdated is null)
            {
                feed.Updated += OnFeedUpdated;
            }

            fileUpdated += value;
        }
        remove
        {
            fileUpdated -= value;
            if (fileUpdated is null)
            {
                feed.Updated -= OnFeedUpdated;
            }
        }
    }

    private void OnFeedUpdated(FileMetadataResponse file)
    {
        fileUpdated?.Invoke(file);
        if (file.IssuedBy is { } issuer)
        {
            _ = NameIssuerAsync(issuer);
        }
    }

    // Another surface may have set a contact this one has not read yet, or created it.
    private Task NameIssuerAsync(Guid issuer) =>
        ContactsState == OdsContactsState.Ready && Contacts.All(c => c.ContactId != issuer)
            ? ReadContactsAsync()
            : LoadContactsAsync();

    public Task InitializeAsync() => initializing ??= ReadClaimsAsync();

    private async Task ReadClaimsAsync()
    {
        var user = await authenticationState.GetUserAsync();
        CanEdit = user.HasPermission(PermissionClaims.FilesUpdate) && user.HasPermission(PermissionClaims.FilesRead);
        canReadContacts = user.HasPermission(PermissionClaims.ContactsRead);
        if (!canReadContacts)
        {
            ContactsState = OdsContactsState.Withheld;
        }
        else if (user.HasPermission(PermissionClaims.ContactsCreate))
        {
            CreateContact = (name, kind) => contactCreator.Begin(name, kind);
        }

        Changed?.Invoke();
    }

    public async Task LoadContactsAsync()
    {
        await InitializeAsync();
        // A failed read is tried again the next time an issuer is needed: opening the dialog is a new attempt.
        if (canReadContacts && ContactsState != OdsContactsState.Ready)
        {
            if (loadingContacts is null or { IsCompleted: true })
            {
                loadingContacts = ReadContactsAsync();
            }

            await loadingContacts;
        }
    }

    private async Task ReadContactsAsync()
    {
        var load = await referenceData.ContactsLoadAsync();
        Contacts = load.Items;
        ContactsState = load.Failed ? OdsContactsState.Failed : OdsContactsState.Ready;
        Changed?.Invoke();
    }

    public async Task<string?> ResolveIssuerAsync(string? issuedBy)
    {
        await contactCreator.WhenSettledAsync();
        return contactCreator.Resolve(issuedBy);
    }

    public async Task<OdsFileLoad> LoadAsync(Guid fileId)
    {
        var result = await files.ReadMetadataAsync(fileId);
        return result switch
        {
            { IsSuccess: true, Value: { } file } => new OdsFileLoad(OdsFileEdit.From(file)),
            { Status: HttpStatusCode.NotFound } => new OdsFileLoad(null, Missing: true),
            _ => new OdsFileLoad(null),
        };
    }

    public async Task<OdsFileSaveResult> SaveAsync(Guid fileId, OdsFileEdit read, OdsFileEdit edit)
    {
        FileDetails? details = null;
        if (edit.DetailsDifferFrom(read))
        {
            var issuer = await ResolveIssuerAsync(edit.IssuedBy);
            if (edit.IssuedBy is not null && issuer is null)
            {
                // Its create failed. Nothing is saved until the user submits again without it.
                return FieldError(OdsFileField.IssuedBy, FailedContact?.Message ?? "That contact couldn’t be added.");
            }

            details = new FileDetails
            {
                FileType = Enum.TryParse<FileType>(edit.FileType, out var type) ? type : FileType.Other,
                ValidFrom = edit.ValidFrom,
                ValidTo = edit.ValidTo,
                IssuedAt = edit.IssuedAt,
                IssuedBy = Guid.TryParse(issuer, out var id) ? id : null,
            };
        }

        var result = await files.UpdateMetadataAsync(fileId, edit.Description, edit.Name, details);
        if (result is { IsSuccess: true, Value: { } saved })
        {
            if (ContactsState == OdsContactsState.Ready && saved.IssuedBy is { } issuedBy && Contacts.All(c => c.ContactId != issuedBy))
            {
                // A contact created in the picker: read the list again so the row names it.
                await ReadContactsAsync();
            }

            if (ToastOnSave)
            {
                snackbar.Add(SavedText, Severity.Success);
            }

            feed.Publish(saved);
            return new OdsFileSaveResult { Saved = saved };
        }

        return await RefusedAsync(fileId, result);
    }

    private async Task<OdsFileSaveResult> RefusedAsync(Guid fileId, ApiResult<FileMetadataResponse> result)
    {
        switch (result.Status)
        {
            case HttpStatusCode.NotFound:
                return new OdsFileSaveResult { Missing = true };
            case HttpStatusCode.Forbidden:
                return new OdsFileSaveResult { Message = "You don’t have permission to edit this file." };
            case HttpStatusCode.BadRequest:
                break;
            default:
                return new OdsFileSaveResult { Message = "Couldn’t save your changes. Try again." };
        }

        var fields = FileFieldErrors.Of(result.Problem);
        if (!fields.ContainsKey(OdsFileField.IssuedBy))
        {
            return fields.Count > 0
                ? new OdsFileSaveResult { FieldErrors = fields }
                : new OdsFileSaveResult { Message = UploadFailureText.Clean(result.Problem?.Detail) is { Length: > 0 } detail ? detail : null };
        }

        // The issuer was deleted meanwhile. Whoever can pick another gets the current contacts; whoever can't gets the
        // file's issuer as it is now, so the next save can succeed.
        if (ContactsState == OdsContactsState.Ready)
        {
            referenceData.InvalidateContacts();
            await ReadContactsAsync();
            return new OdsFileSaveResult { FieldErrors = fields };
        }

        return new OdsFileSaveResult { FieldErrors = fields, Reread = (await LoadAsync(fileId)).File };
    }

    private static OdsFileSaveResult FieldError(OdsFileField field, string message) =>
        new() { FieldErrors = new Dictionary<OdsFileField, string> { [field] = message } };
}

/// <summary>
/// The server's field errors on a file, by the field that shows them. Model validation keys a nested member by its path
/// (<c>Details.FileType</c>) and a service rule by its name (<c>ValidTo</c>), so the join is on the last segment.
/// </summary>
public static class FileFieldErrors
{
    public static Dictionary<OdsFileField, string> Of(ApiProblem? problem)
    {
        var errors = new Dictionary<OdsFileField, string>();
        foreach (var (key, messages) in problem?.Errors ?? new Dictionary<string, string[]>())
        {
            if (messages.FirstOrDefault() is { } message && FieldOf(key) is { } field)
            {
                errors.TryAdd(field, UploadFailureText.Clean(message));
            }
        }

        return errors;
    }

    private static OdsFileField? FieldOf(string key) => key.Split('.')[^1].ToLowerInvariant() switch
    {
        "filename" => OdsFileField.Name,
        "description" => OdsFileField.Description,
        "filetype" => OdsFileField.FileType,
        "validfrom" => OdsFileField.ValidFrom,
        "validto" => OdsFileField.ValidTo,
        "issuedat" => OdsFileField.IssuedAt,
        "issuedby" => OdsFileField.IssuedBy,
        _ => null,
    };

    /// <summary>The field's label, for a message shown away from the field.</summary>
    public static string LabelOf(OdsFileField field) => field switch
    {
        OdsFileField.Name => "File name",
        OdsFileField.Description => "Description",
        OdsFileField.FileType => "Document type",
        OdsFileField.ValidFrom => "Valid from",
        OdsFileField.ValidTo => "Valid to",
        OdsFileField.IssuedAt => "Issued",
        _ => "Issued by",
    };
}
