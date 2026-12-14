using MudBlazor;
using Odyssey.Dtos.Application;
using Odyssey.Client.Components;
using Odyssey.Dtos.Journal;
using Odyssey.Dtos.Weather;

namespace Odyssey.Client.Pages.Admin;

public partial class SettingsPage
{
    // ── Settings catalog (single source of truth — drives render AND search) ──────────────────
    //
    // Count caps → system-settings.update; SIZE caps → system-settings.security.update (issue #343
    // §10 item 4) — the availability knob (size) sits behind the stricter claim. A group carries
    // RoundTrip when it has both an export- and an import-count cap that must satisfy export ≤
    // import (§9) — all four groups do now that Tasks gained an export row cap as a follow-up
    // (previously "Non-Goal 2": no export cap at all).
    internal enum SettingClaim { None, Security, Count }
    // Date and Action arrived with the exchange-rate sync card. Action is a button that
    // acts at once or navigates, and is not part of Save.
    internal enum SettingControl { Toggle, Number, Size, Capacity, Text, Decimal, Percent, Date, Action, LongText }

    /// <summary>The one non-saving control kind — never dirty, never validated, never written.</summary>
    internal static bool IsTileOnly(SettingControl control) =>
        control is SettingControl.Action;

    /// <summary>
    /// One row. <see cref="Load"/> and <see cref="Write"/> are the catalogue's half of the same
    /// single-declaration argument the server registry makes (issue #421 Wave 0b): before them, every
    /// key was named in THREE places with no compile-time link between them — here, in
    /// <c>ApplyLoaded</c>, and in the <c>SystemSettingsUpdate</c> initialiser in <c>Save</c>. A key
    /// missing from <c>ApplyLoaded</c> threw <c>KeyNotFoundException</c> from a render path with no
    /// <c>ErrorBoundary</c> to catch it; a key missing from <c>Save</c> failed silently — the row
    /// edited, flagged dirty, saved green, and changed nothing.
    ///
    /// <para>
    /// Explicit delegates, never reflection over property names, for the same reason the server side
    /// uses them: a renamed DTO property must break the build, not quietly lose its claim gate.
    /// </para>
    /// </summary>
    internal sealed record SettingItem(
        string Key, string Icon, string Title, string Description, SettingClaim Claim,
        SettingControl Control = SettingControl.Toggle, int Min = 0, int Max = 0,
        // The SystemSettingsUpdate property this row writes. Stated rather than derived from Key,
        // because the five original #349 rows use display-shaped keys ("require2fa") that do not
        // camel-case back to their property name. It is the join the server's `errors` dictionary
        // needs, and a guard test asserts every writable property is claimed by exactly one row.
        string? Field = null,
        Action<SettingsPage, SystemSettingsDto>? Load = null,
        Action<SettingsPage, SystemSettingsUpdate>? Write = null,
        decimal DecimalMin = 0m, decimal DecimalMax = 0m,
        // The server-published CEILING. On a row that names it, the static Max is only the bound shown before the
        // settings load (a bare literal there is that placeholder, not a missed SystemSettingsBounds conversion);
        // once loaded the control, the check and the error text all read the published value.
        Func<SystemSettingsDto, int>? MaxFrom = null,
        // The server-published FLOOR, mirroring MaxFrom. Needed by issue #434's one raise-only key:
        // without it a published floor has no route to the control at all — the controls bind
        // Min="@item.Min" as a static int and ErrorFor compares against item.Min, so the row would
        // offer 1 and then be rejected with a 400 the field never warned about.
        Func<SystemSettingsDto, int>? MinFrom = null,
        // A static unit pinned inside the input's trailing edge — "days", "min", "MB", "%". Not helper
        // text: the helper slot is where the error message goes, so a unit written there disappears
        // exactly when the value is wrong and the reader most needs to know what they are typing
        // (Odyssey Design System · NumberField `unit`). SettingControl.Size supplies "MB" itself.
        string? Unit = null,
        // Native inputmode on a Text row — "url" / "email" — so a phone keyboard offers the right
        // keys. A hint only: the value is still validated by the server, never by the keyboard.
        string? InputMode = null,
        // Placeholder on a Text row, for a value whose SHAPE is not obvious from the label. It shows
        // the form, never a value the reader might take for the current one.
        string? Placeholder = null,
        // The SHARED shape rule for a Text row, from Odyssey.Dtos — the same delegate the server's
        // descriptor validates with, not a re-implementation. Returns an error message, or null when
        // the value is acceptable. Never called for an empty value: an AllowEmpty row is legal empty,
        // and every other row reports "Enter a value" first.
        //
        // Without it the row round-trips to the server to learn its value is malformed, which the
        // page already avoids for every bound it can see. It is only possible at all because the
        // rules live in Odyssey.Dtos, which has zero project references and is reachable from WASM.
        Func<string, string?>? Rule = null,
        // A Text row whose EMPTY value is legal and MEANS something, rather than an unfilled field
        // (issue #8). Mirrors StringSetting.AllowEmpty on the server, which is the authority — this
        // flag only stops ErrorFor reporting "Enter a value" for a state the API accepts. Without it
        // the two mail rows could never be cleared: an empty host would be a client-side error that
        // disables Save, so configuring mail would be a one-way door.
        bool AllowEmpty = false,
        // A Text row whose value is chosen from a list served at read time rather than typed (issue
        // #348's household weather default). Still a Text row for dirty-tracking, validation and save —
        // only the control differs. The options are the server's; the server re-checks the choice on
        // save, so a list gone stale while the page was open is refused there, not trusted here.
        Func<SettingsPage, IReadOnlyList<OdsOption>>? OptionsFrom = null,
        // A TIGHTEN-ONLY row (the design system's `ceiling`): its value can be lowered but never raised,
        // because a request-DTO annotation or a transport limit enforces the same number earlier in the
        // pipeline. Drives the "lower only" marker and the range sentence. Stated rather than inferred
        // from MaxFrom: a published bound is not by itself a one-way door — the aggregate calendar caps
        // and the metadata read size publish theirs only so the control can bound itself.
        bool LowerOnly = false,
        // A client-authored advisory the row ALWAYS carries (the design system's `adviseAlways`, issue
        // #473 §3.6): the News allow-list's "never list internal service names". It sits below every
        // server-authored message, so a projection fault on the row still outranks it.
        string? StandingAdvisory = null,
        // A row that is NOT RENDERED for a caller who cannot edit it, rather than shown read-only (issue
        // #473 §3.6: the private-host allow-list). Its Write still sends null for that caller, as every
        // row the caller cannot edit does.
        bool HideWithoutClaim = false);

    internal sealed record RoundTripPair(string ExportKey, string ImportKey);

    /// <param name="Panel">A read-only panel the card opens with, above its fields (the Storage card's health panel).</param>
    internal sealed record SettingSection(
        string Group, string Icon, IReadOnlyList<SettingItem> Items, RoundTripPair? RoundTrip = null, string? Panel = null);

    internal static readonly IReadOnlyList<SettingSection> Sections =
    [
        .. PlatformSections(),
        .. ModuleSections(),
        .. ImportExportSections(),
        .. FinanceAndNewsSections(),
    ];

    private bool Editable(SettingClaim claim) => claim switch
    {
        SettingClaim.Security => _hasSecurityUpdate,
        SettingClaim.Count => _hasCountUpdate,
        _ => true,
    };

    internal const string ExchangeRateCurrenciesKey = "exchangeRateCurrencies";

    /// <summary>Replaced in the help line by the saved processor name (issue #434 §8).</summary>
    internal const string ProcessorToken = "{processor}";

    /// <summary>Replaced in a row's description by its effective maximum (<see cref="MaxFor"/>).</summary>
    internal const string MaxToken = "{max}";

    internal const string PromptPlaceholder = "Optional. For example: Lines starting with VIPPS* are Vipps payments.";

    private bool IsRowDisabled(SettingItem item) =>
        !Editable(item.Claim) || _phase != Phase.Ready || _isSaving;

    private bool Matches(SettingItem item, string group) => Matches(item, group, _search);

    /// <summary>A <see cref="SettingItem.HideWithoutClaim"/> row exists only for a caller who can edit it.</summary>
    private bool Shown(SettingItem item) => !item.HideWithoutClaim || Editable(item.Claim);

    /// <summary>
    /// The search predicate, as a pure function so <see cref="FaultSummaryText"/> can count the rows a
    /// filter hides without a rendered page. Advisory text is deliberately NOT matched: adding it would
    /// only help an administrator who happened to search words appearing in it, and the fault surfaces
    /// below are filter-aware by construction instead.
    /// </summary>
    internal static bool Matches(SettingItem item, string group, string search) =>
        string.IsNullOrWhiteSpace(search) ||
        item.Title.Contains(search, StringComparison.OrdinalIgnoreCase) ||
        item.Description.Contains(search, StringComparison.OrdinalIgnoreCase) ||
        group.Contains(search, StringComparison.OrdinalIgnoreCase);

    private IReadOnlyList<SettingSection> VisibleSections =>
        Sections
            .Select(s => s with { Items = s.Items.Where(i => Shown(i) && Matches(i, s.Group)).ToList() })
            // A section survives on its CREDENTIALS alone (issue #445). Searching "SMTP password"
            // filters away every plaintext row in Email, and dropping the section there would hide the
            // one row that matched — the search would answer "no settings match" for a term naming a
            // field that is on the page.
            .Where(s => s.Items.Count > 0 || SecretsIn(s).Count > 0)
            .ToList();
}
