using System.ComponentModel.DataAnnotations;
using System.Reflection;
using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;
using Odyssey.Dtos.Finance;

namespace Odyssey.Client.Components;

public sealed partial class OdsFilesEditDialog : IDisposable
{
    private enum Phase
    {
        Loading,
        Ready,
        Failed,
        Missing,
    }

    // The request's own limits, so the counter can never disagree with what the server accepts.
    private static readonly int MaxFileName = LimitOf(nameof(UpdateFileMetadataRequest.FileName));
    private static readonly int MaxDescription = LimitOf(nameof(UpdateFileMetadataRequest.Description));

    [Inject] private IJSRuntime Js { get; set; } = default!;

    [Parameter, EditorRequired] public IFileDetailsEditor Editor { get; set; } = default!;

    [Parameter, EditorRequired] public Guid FileId { get; set; }

    /// <summary>The name the file had when the dialog opened, for the subtitle.</summary>
    [Parameter, EditorRequired] public string FileName { get; set; } = string.Empty;

    /// <summary>Dialog visibility. Bindable via @bind-Open. Give the dialog a new <c>@key</c> for each open.</summary>
    [Parameter] public bool Open { get; set; }

    [Parameter] public EventCallback<bool> OpenChanged { get; set; }

    /// <summary>Ids to return focus to, tried in order: the row's menu button, then a fallback for a row that is gone.</summary>
    [Parameter] public string? ReturnFocusToId { get; set; }

    /// <summary>Raised with the stored file, just before the dialog closes.</summary>
    [Parameter] public EventCallback<FileMetadataResponse> OnSaved { get; set; }

    /// <summary>Raised as the dialog closes on a file that no longer exists, so the host reads its list again.</summary>
    [Parameter] public EventCallback OnMissing { get; set; }

    private readonly string _uid = $"efd-{Guid.NewGuid():N}";

    private Phase _phase = Phase.Loading;
    private OdsFileEdit _read = new() { Name = string.Empty, FileType = string.Empty };

    private string _name = string.Empty;
    private string? _description;
    private string _fileType = string.Empty;
    private DateTime? _validFrom;
    private DateTime? _validTo;
    private DateTime? _issuedAt;
    private string? _issuedBy;

    private Dictionary<OdsFileField, string> _errors = [];
    private string? _top;
    private int _topKey;
    private bool _saving;
    private bool _missingReported;
    private bool _disposed;

    // A create that fails in the background moves no focus, so its message has to announce itself.
    private bool _issuerAlert;
    private OdsFailedContact? _seenFailure;

    private string? _focusId;
    private bool _focusDialog;
    private bool _focusNameIfUnmoved;

    private string BodyId => $"{_uid}-body";

    private string NoteId => $"{_uid}-note";

    private string MissingId => $"{_uid}-missing";

    private string RetryId => $"{_uid}-retry";

    private string FieldId(OdsFileField field) => $"{_uid}-{field}";

    private bool CanPickIssuer => Editor.ContactsState == OdsContactsState.Ready;

    private string IssuerSentence =>
        string.IsNullOrEmpty(_issuedBy) ? "Issued by: not set."
        : Editor.ContactsState == OdsContactsState.Withheld ? "Issued by: contact hidden. Saving keeps it."
        : "Contacts couldn’t be loaded. Saving keeps the issuer.";

    private static int LimitOf(string property) =>
        typeof(UpdateFileMetadataRequest).GetProperty(property)!.GetCustomAttribute<StringLengthAttribute>()!.MaximumLength;

    protected override async Task OnInitializedAsync()
    {
        Editor.Changed += OnEditorChanged;
        _seenFailure = Editor.FailedContact;
        await ReadAsync(retry: false);
    }

    private async Task ReadAsync(bool retry)
    {
        _phase = Phase.Loading;
        if (retry)
        {
            _focusDialog = true;
            StateHasChanged();
        }

        // Contacts first settle beside the file, so the issuer field never swaps from a sentence to a picker.
        var contacts = Editor.LoadContactsAsync();
        var load = await Editor.LoadAsync(FileId);
        await contacts;

        if (load.File is { } file)
        {
            _read = file;
            _name = file.Name;
            _description = file.Description;
            _fileType = file.FileType;
            _validFrom = file.ValidFrom;
            _validTo = file.ValidTo;
            _issuedAt = file.IssuedAt;
            _issuedBy = file.IssuedBy;
            _phase = Phase.Ready;
            _focusNameIfUnmoved = true;
        }
        else if (load.Missing)
        {
            ShowMissing();
        }
        else
        {
            _phase = Phase.Failed;
            _focusId = retry ? RetryId : null;
        }
    }

    private Task RetryAsync() => ReadAsync(retry: true);

    private void ShowMissing()
    {
        _phase = Phase.Missing;
        _focusId = MissingId;
    }

    private void OnEditorChanged() => InvokeAsync(() =>
    {
        if (_disposed)
        {
            return;
        }

        if (Editor.FailedContact is { } failed && !ReferenceEquals(failed, _seenFailure))
        {
            _seenFailure = failed;
            if (_issuedBy == failed.TempId)
            {
                _issuedBy = null;
                _errors[OdsFileField.IssuedBy] = failed.Message;
                _issuerAlert = true;
            }
        }

        StateHasChanged();
    });

    private string? ErrorOf(OdsFileField field) => _errors.GetValueOrDefault(field);

    private void Clear(OdsFileField field)
    {
        _errors.Remove(field);
        if (field == OdsFileField.IssuedBy)
        {
            _issuerAlert = false;
        }
    }

    // Validation runs on submit rather than disabling the button, so the reason is on the field.
    private async Task<bool> SubmitAsync()
    {
        if (_saving || _phase != Phase.Ready)
        {
            return false;
        }

        _top = null;
        var errors = OdsFileDateRules.Check(_validFrom, _validTo, _issuedAt);
        if (string.IsNullOrWhiteSpace(_name))
        {
            errors[OdsFileField.Name] = "File name is required.";
        }

        if (string.IsNullOrWhiteSpace(_fileType))
        {
            errors[OdsFileField.FileType] = "Pick the document type.";
        }

        if (errors.Count > 0)
        {
            Refuse(errors);
            return false;
        }

        _errors = [];
        _issuerAlert = false;
        var edit = new OdsFileEdit
        {
            Name = _name.Trim(),
            Description = string.IsNullOrWhiteSpace(_description) ? null : _description.Trim(),
            FileType = _fileType,
            ValidFrom = _validFrom,
            ValidTo = _validTo,
            IssuedAt = _issuedAt,
            IssuedBy = string.IsNullOrEmpty(_issuedBy) ? null : _issuedBy,
        };
        if (edit == _read)
        {
            return true;
        }

        _saving = true;
        StateHasChanged();
        try
        {
            var result = await Editor.SaveAsync(FileId, _read, edit);
            if (result.Saved is { } saved)
            {
                await OnSaved.InvokeAsync(saved);
                return true;
            }

            Show(result);
            return false;
        }
        finally
        {
            _saving = false;
            if (!_disposed)
            {
                StateHasChanged();
            }
        }
    }

    private void Show(OdsFileSaveResult result)
    {
        if (result.Missing)
        {
            ShowMissing();
            return;
        }

        if (result.Reread is { } reread)
        {
            // Only the issuer the caller can't see is taken over; everything they typed stays.
            _read = reread;
            _issuedBy = reread.IssuedBy;
        }

        // A field that is not on screen can't hold its message.
        var onField = result.FieldErrors.Where(e => e.Key != OdsFileField.IssuedBy || CanPickIssuer).ToDictionary(e => e.Key, e => e.Value);
        var top = result.Message ?? result.FieldErrors.Where(e => !onField.ContainsKey(e.Key)).Select(e => e.Value).FirstOrDefault();
        if (onField.Count > 0)
        {
            Refuse(onField);
        }
        else
        {
            top ??= "Couldn’t save your changes. Try again.";
        }

        _top = top;
        _topKey++;
    }

    private void Refuse(Dictionary<OdsFileField, string> errors)
    {
        _errors = errors;
        _focusId = FieldId(errors.Keys.Min());
        StateHasChanged();
    }

    // The host reads its list again before the dialog goes, so focus is returned to what is still there.
    private async Task OnOpenChangedAsync(bool open)
    {
        // The modal reports one close twice (its own state, then OnClose); the host is told once.
        if (!open && _phase == Phase.Missing && !_missingReported)
        {
            _missingReported = true;
            await OnMissing.InvokeAsync();
        }

        await OpenChanged.InvokeAsync(open);
    }

    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        var (dialog, name, id) = (_focusDialog, _focusNameIfUnmoved, _focusId);
        _focusDialog = _focusNameIfUnmoved = false;
        _focusId = null;
        try
        {
            if (dialog)
            {
                await Js.InvokeVoidAsync("odsFocusDialog", BodyId);
            }

            if (name)
            {
                await Js.InvokeVoidAsync("odsFocusInDialogIfUnmoved", BodyId, FieldId(OdsFileField.Name));
            }

            if (id is not null)
            {
                await Js.InvokeVoidAsync("odsFocusById", id);
            }
        }
        catch (Exception ex) when (ex is JSException or JSDisconnectedException or InvalidOperationException)
        {
            // JS unavailable (teardown): focus stays where the browser put it.
        }
    }

    public void Dispose()
    {
        _disposed = true;
        Editor.Changed -= OnEditorChanged;
    }
}
