using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Authorization;
using MudBlazor;
using Odyssey.Client.Components;
using Odyssey.Client.Services;
using Odyssey.Dtos;
using Odyssey.Dtos.Journal;

namespace Odyssey.Client.Pages.Contacts;

public partial class ContactDetailPanel
{
    [Parameter, EditorRequired] public ExistingContact Contact { get; set; } = default!;
    [Parameter] public bool CanEdit { get; set; }
    /// <summary>Raised after a contact mutation so the host can refresh the row (counts + UpdatedAt).</summary>
    [Parameter] public EventCallback<Guid> OnChanged { get; set; }

    /// <summary>An add-contact request driven from the row's ⋯ menu (kind + a fresh nonce per request).</summary>
    [Parameter] public (string Kind, Guid Nonce)? AddRequest { get; set; }
    /// <summary>Raised once an <see cref="AddRequest"/> has been consumed so the host can clear it.</summary>
    [Parameter] public EventCallback OnAddConsumed { get; set; }

    private List<ExistingAddress> _addresses = new();
    private List<ExistingEmailAddress> _emails = new();
    private List<ExistingPhoneNumber> _phones = new();
    private Guid _loadedId;

    private bool _dialogOpen;
    private string _dialogKind = "address";
    private ContactMethodDraft _dialogDraft = new();
    private bool _dialogIsEdit;
    private bool _dialogIsFirst;

    private bool IsArchived => Contact.Archived is not null;
    private int _total => _addresses.Count + _emails.Count + _phones.Count;
    private Guid _consumedNonce;

    protected override async Task OnParametersSetAsync()
    {
        if (_loadedId != Contact.ContactId)
        {
            _loadedId = Contact.ContactId;
            _addresses = [.. Contact.Addresses];
            _emails = [.. Contact.EmailAddresses];
            _phones = [.. Contact.PhoneNumbers];
        }

        // A fresh add-request from the row's ⋯ menu opens the matching contact form (DS requestAdd).
        if (AddRequest is { } req && req.Nonce != _consumedNonce && CanEdit && !IsArchived)
        {
            _consumedNonce = req.Nonce;
            OpenAdd(req.Kind);
            await OnAddConsumed.InvokeAsync();
        }
    }

    private sealed record ContactTileModel(
        string Kind, string Icon, string Fg, string Soft, string KindTitle,
        string Value, string Label, bool IsPrimary, Guid Id, string GridColumn,
        Func<Task> Edit, Func<Task> SetPrimary, Func<Task> Delete, string? SharedLine = null);

    private AddressBlockPermissions _addressPermissions = new(false, false, false);

    protected override async Task OnInitializedAsync()
    {
        var user = (await AuthenticationStateProvider.GetAuthenticationStateAsync()).User;
        _addressPermissions = AddressBlockPermissions.For(user);
    }

    /// <summary>
    /// The muted line under a shared address (issue #383 §3.5): only when other records use the place and
    /// the caller holds <c>locations.read</c>; <i>… you can see</i> when any kind is hidden.
    /// </summary>
    internal static string? SharedLineFor(ExistingAddress a, AddressBlockPermissions permissions) =>
        permissions.CanReadLocations && a.OtherUses > 0
            ? Odyssey.Client.Pages.Journal.LocationVisuals.SharedWith(a.OtherUses, permissions.AllKindsReadable)
            : null;

    private IEnumerable<ContactTileModel> Tiles
    {
        get
        {
            foreach (var a in _addresses)
            {
                yield return new("address", "location_on", "oklch(0.77 0.14 55)", "oklch(0.77 0.14 55 / 0.15)", "Address",
                    AddressSummary(a), OdsTypeRegistries.AddressLabelOf(a.Label.ToString()).Label, a.IsPrimary, a.Id, "1 / -1",
                    () => OpenEditAddressAsync(a), () => SetPrimaryAddress(a), () => DeleteAddress(a),
                    SharedLineFor(a, _addressPermissions));
            }

            foreach (var e in _emails)
            {
                yield return new("email", "alternate_email", "oklch(0.72 0.16 295)", "oklch(0.72 0.16 295 / 0.15)", "Email",
                    e.Value, OdsTypeRegistries.EmailLabelOf(e.Label.ToString()).Label, e.IsPrimary, e.Id, "span 2",
                    () => OpenEditEmailAsync(e), () => SetPrimaryEmail(e), () => DeleteEmail(e));
            }

            foreach (var p in _phones)
            {
                yield return new("phone", "call", "oklch(0.78 0.13 200)", "oklch(0.78 0.13 200 / 0.15)", "Phone number",
                    p.Value, OdsTypeRegistries.PhoneLabelOf(p.Label.ToString()).Label, p.IsPrimary, p.Id, "span 1",
                    () => OpenEditPhoneAsync(p), () => SetPrimaryPhone(p), () => DeletePhone(p));
            }
        }
    }

    // Mirrors the DS ContactList menu: Copy value, [Set as primary], [Edit], Copy ID, [Delete].
    // Copy value / Copy ID are available even when read-only; mutating actions are gated.
    private IReadOnlyList<OdsMenuItem> TileMenu(ContactTileModel t)
    {
        var editable = CanEdit && !IsArchived;
        var items = new List<OdsMenuItem>
        {
            new() { Icon = "content_copy", Label = $"Copy {KindNoun(t.Kind)}", OnClick = EventCallback.Factory.Create(this, () => Clipboard.CopyAsync(t.Value, OdsCopied.Value(t.KindTitle))) },
        };
        if (editable && !t.IsPrimary)
        {
            items.Add(new() { Icon = "star", Label = "Set as primary", OnClick = EventCallback.Factory.Create(this, t.SetPrimary) });
        }

        if (editable)
        {
            items.Add(new() { Icon = "edit", Label = "Edit", OnClick = EventCallback.Factory.Create(this, t.Edit) });
        }

        items.Add(OdsMenuItem.CopyId(EventCallback.Factory.Create(this, () => Clipboard.CopyAsync(t.Id.ToString(), OdsCopied.Id(t.KindTitle)))));
        if (editable)
        {
            items.Add(new() { Divider = true });
            items.Add(new() { Icon = "delete", Label = "Delete", Danger = true, OnClick = EventCallback.Factory.Create(this, t.Delete) });
        }
        return items;
    }

    private static string KindNoun(string kind) => kind switch { "email" => "email", "phone" => "phone number", _ => "address" };

    // ── Dialog open ───────────────────────────────────────────────────────────
    private void OpenAdd(string kind)
    {
        _dialogKind = kind;
        _dialogIsEdit = false;
        _dialogIsFirst = kind switch { "email" => _emails.Count == 0, "phone" => _phones.Count == 0, _ => _addresses.Count == 0 };
        _dialogDraft = new ContactMethodDraft { IsPrimary = _dialogIsFirst, Label = DefaultLabel(kind) };
        _dialogOpen = true;
    }

    // The per-type default is applied HERE, not in the dialog (issue #47 §3): this is the only site
    // holding both the kind and the parent contact's type, and applying it in OnParametersSet would
    // either clobber an edit draft or need an !IsEdit guard — a second place the rule lives.
    private string DefaultLabel(string kind) => kind switch
    {
        "email" => ContactLabelScope.DefaultEmailLabel(Contact.Type).ToString(),
        "phone" => ContactLabelScope.DefaultPhoneLabel(Contact.Type).ToString(),
        _ => ContactLabelScope.DefaultAddressLabel(Contact.Type).ToString(),
    };

    private Task OpenEditAddressAsync(ExistingAddress a) { OpenEdit("address", ContactMethodDraft.FromAddress(a), _addresses.Count == 1); return Task.CompletedTask; }
    private Task OpenEditEmailAsync(ExistingEmailAddress e) { OpenEdit("email", ContactMethodDraft.FromEmail(e), _emails.Count == 1); return Task.CompletedTask; }
    private Task OpenEditPhoneAsync(ExistingPhoneNumber p) { OpenEdit("phone", ContactMethodDraft.FromPhone(p), _phones.Count == 1); return Task.CompletedTask; }

    private void OpenEdit(string kind, ContactMethodDraft draft, bool isFirst)
    {
        _dialogKind = kind;
        _dialogIsEdit = true;
        _dialogIsFirst = isFirst;
        _dialogDraft = draft;
        _dialogOpen = true;
    }

    // ── Mutations ───────────────────────────────────────────────────────────────
    private Guid Id => Contact.ContactId;

    // `assign` is the dialog's server-error channel: a 422 naming `label` lands on the Label control
    // rather than only in a toast the user has to translate back into a field (issue #47 §3).
    private async Task<bool> CommitContact(ContactMethodDraft draft, Func<string, string, bool> assign)
    {
        var ok = _dialogKind switch
        {
            "email" => draft.Id is { } id
                ? (await Contacts.UpdateEmailAsync(Id, id, draft.ToNewEmail())).ToastOrFields(Snackbar, "Update failed", assign, "Email saved.")
                : (await Contacts.AddEmailAsync(Id, draft.ToNewEmail())).ToastOrFields(Snackbar, "Unable to add email", assign, "Email added."),
            "phone" => draft.Id is { } id
                ? (await Contacts.UpdatePhoneAsync(Id, id, draft.ToNewPhone())).ToastOrFields(Snackbar, "Update failed", assign, "Phone saved.")
                : (await Contacts.AddPhoneAsync(Id, draft.ToNewPhone())).ToastOrFields(Snackbar, "Unable to add phone", assign, "Phone added."),
            // The address is written by the dialog itself (it owns the address block and its 403/409/422
            // handling, issue #383); this host only reloads after it.
            _ => false,
        };

        if (ok)
        {
            await ReloadAsync();
        }

        return ok;
    }

    private async Task SetPrimaryAddress(ExistingAddress a)
    {
        if ((await Contacts.UpdateAddressAsync(Id, a.Id, ContactMethodDraft.PrimaryAddressBody(a))).Toast(Snackbar, "Update failed", "Primary address updated."))
        {
            await ReloadAsync();
        }
    }
    private async Task SetPrimaryEmail(ExistingEmailAddress e)
    {
        var body = ContactMethodDraft.FromEmail(e);
        body.IsPrimary = true;
        if ((await Contacts.UpdateEmailAsync(Id, e.Id, body.ToNewEmail())).Toast(Snackbar, "Update failed", "Primary email updated."))
        {
            await ReloadAsync();
        }
    }
    private async Task SetPrimaryPhone(ExistingPhoneNumber p)
    {
        var body = ContactMethodDraft.FromPhone(p);
        body.IsPrimary = true;
        if ((await Contacts.UpdatePhoneAsync(Id, p.Id, body.ToNewPhone())).Toast(Snackbar, "Update failed", "Primary phone updated."))
        {
            await ReloadAsync();
        }
    }

    private async Task DeleteAddress(ExistingAddress a)
    {
        if ((await Contacts.DeleteAddressAsync(Id, a.Id)).Toast(Snackbar, "Delete failed", "Address deleted."))
        {
            await ReloadAsync();
        }
    }
    private async Task DeleteEmail(ExistingEmailAddress e)
    {
        if ((await Contacts.DeleteEmailAsync(Id, e.Id)).Toast(Snackbar, "Delete failed", "Email deleted."))
        {
            await ReloadAsync();
        }
    }
    private async Task DeletePhone(ExistingPhoneNumber p)
    {
        if ((await Contacts.DeletePhoneAsync(Id, p.Id)).Toast(Snackbar, "Delete failed", "Phone deleted."))
        {
            await ReloadAsync();
        }
    }

    // Re-fetch all three collections after a mutation (the server owns primary arbitration), then let
    // the host refresh the row's contact counts + UpdatedAt.
    private async Task ReloadAsync()
    {
        _addresses = (await Contacts.ListAddressesAsync(Id)).ItemsOrToast(Snackbar, "addresses");
        _emails = (await Contacts.ListEmailsAsync(Id)).ItemsOrToast(Snackbar, "emails");
        _phones = (await Contacts.ListPhonesAsync(Id)).ItemsOrToast(Snackbar, "phone numbers");
        await OnChanged.InvokeAsync(Contact.ContactId);
        StateHasChanged();
    }

    // ── Helpers ─────────────────────────────────────────────────────────────────
    private static string AddressSummary(ExistingAddress a)
    {
        var cityLine = string.Join(' ', new[] { a.PostalCode, a.City }.Where(v => !string.IsNullOrWhiteSpace(v)));
        return string.Join(", ", new[] { a.Line1, cityLine, a.CountryCode }.Where(v => !string.IsNullOrWhiteSpace(v)));
    }
}
