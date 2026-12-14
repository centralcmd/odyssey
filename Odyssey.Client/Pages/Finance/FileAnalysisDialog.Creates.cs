using Microsoft.AspNetCore.Components;
using MudBlazor;
using Odyssey.Client.Services;
using Odyssey.ApiClient;
using Odyssey.ApiClient.Resources;
using Odyssey.Client.Models;
using Odyssey.Dtos.Journal;
using Odyssey.Dtos;
using Odyssey.Dtos.Authorization;

namespace Odyssey.Client.Pages.Finance;

public partial class FileAnalysisDialog
{
    // ── Inline merchant create ───────────────────────────────────────────────
    // The grid already staged the contact optimistically against a temp id; this is the server round
    // trip that either reconciles that id with the real one or rolls the whole thing back.
    //
    // POST /api/contacts carries the Name ONLY (clamped/escaped on the server), never the
    // model-derived OrganizationNumber/Description.
    /// <summary>
    /// Every staged create started in this review, so <see cref="ImportAsync"/> can wait for them.
    /// </summary>
    /// <remarks>
    /// The grid raises its create callbacks fire-and-forget — it has to, because the picker hands the
    /// option back synchronously — so the task is captured here instead. Each entry already handles
    /// its own failure, so awaiting the set never throws.
    /// </remarks>
    private readonly List<Task> _pendingCreates = [];

    private Task WhenCreatesSettledAsync() => Task.WhenAll(_pendingCreates.ToArray());

    private Task CreateContactAsync(FileAnalysisPendingContact pending)
    {
        var task = RunCreateContactAsync(pending);
        _pendingCreates.Add(task);
        return task;
    }

    private async Task RunCreateContactAsync(FileAnalysisPendingContact pending)
    {
        var (tempId, name, type) = pending;
        try
        {
            // The type is the one the reviewer picked on the create row — never guessed after the fact.
            var result = await Contacts.CreateAsync(ContactQuickCreate.BuildPayload(name, type));
            if (!result.IsSuccess)
            {
                Snackbar.Add($"Couldn’t create “{name}”.", Severity.Error);
                _session.RollbackCreatedContact(tempId);
                StateHasChanged();
                return;
            }

            // The session-wide contact cache is now stale — the next picker must re-fetch.
            ReferenceData.InvalidateContacts();

            // POST /api/contacts returns 201 with an empty body; the new id is in the Location
            // header (CreatedAtRoute), which ApiResult.CreatedId parses.
            if (result.CreatedId is { } id)
            {
                _session.ReconcileCreatedContact(tempId, id, name);
            }
            else
            {
                // Created, but no id in the Location header (unexpected) — refresh the list from the
                // server and re-link the row to the freshly-loaded contact by name.
                await LoadContacts();
                var match = _session.Contacts.FirstOrDefault(c =>
                    string.Equals(c.ResolvedDisplayName, name, StringComparison.OrdinalIgnoreCase));
                if (match is not null)
                {
                    _session.ReconcileCreatedContact(tempId, match.ContactId, match.ResolvedDisplayName);
                }
            }
        }
        catch
        {
            Snackbar.Add($"Couldn’t create “{name}”.", Severity.Error);
            _session.RollbackCreatedContact(tempId);
        }

        StateHasChanged();
    }

    // ── Inline category-tag create ────────────────────────────────────────────
    // The grid already staged the tag optimistically against a temp id; this is the round trip that
    // reconciles it with the real one or rolls the whole thing back.
    private Task CreateTagAsync(FileAnalysisPendingTag pending)
    {
        var task = RunCreateTagAsync(pending);
        _pendingCreates.Add(task);
        return task;
    }

    private async Task RunCreateTagAsync(FileAnalysisPendingTag pending)
    {
        var (tempId, name) = pending;
        try
        {
            var result = await TransactionTags.CreateAsync(new TagWrite(name, null, false, Icon: null, Color: null));
            if (result.IsSuccess && result.CreatedId is { } id)
            {
                // The session-wide tag cache is now stale — the next picker must re-fetch.
                ReferenceData.InvalidateTransactionTags();
                _session.ReconcileCreatedTag(tempId, id, name);
            }
            else
            {
                // The create row is withheld when a listed tag already carries the name, so a conflict
                // here means an ARCHIVED tag holds it — which this cannot select or un-archive.
                Snackbar.Add(result.Status == System.Net.HttpStatusCode.Conflict
                    ? $"Couldn’t create “{name}”: an archived tag already uses that name."
                    : $"Couldn’t create “{name}”.", Severity.Error);
                _session.RollbackCreatedTag(tempId);
            }
        }
        catch
        {
            Snackbar.Add($"Couldn’t create “{name}”.", Severity.Error);
            _session.RollbackCreatedTag(tempId);
        }

        StateHasChanged();
    }

    // The grid speaks its discrete outcomes (apply/dismiss a suggestion) on the dialog's live region.
    private void OnGridAnnounce(string message) => _session.Announce(message);

    // ── Data loading ──────────────────────────────────────────────────────────
    private async Task LoadContacts()
    {
        // Served from the session's reference-data cache (issue #372) — a failed load toasts
        // there and yields an empty list, so the merchant column simply doesn't pre-resolve.
        _session.SetContacts(await ReferenceData.ContactsAsync());
    }

    private async Task LoadTags() => _session.SetTags(await ReferenceData.TransactionTagsAsync());

    private async Task LoadCurrencies() =>
        _session.SetCurrencies((await ReferenceData.ActiveCurrenciesAsync()).Select(c => c.CurrencyCode));
}
