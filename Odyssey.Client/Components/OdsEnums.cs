namespace Odyssey.Client.Components;

// ─────────────────────────────────────────────────────────────────────────────
//  Enum vocabularies for the Odyssey design-system component library (the Ods*
//  components) — the size steps, tones, variants and directions their parameters
//  take. Each mirrors the matching design-system contract in
//  the Odyssey Design System's components/<Name>/<Name>.d.ts.
//
//  Enums only. A type that carries data belongs with the family it serves:
//  OdsTableModels.cs (record/files tables), OdsSortHelpers.cs, OdsPagerMath.cs,
//  OdsTypeRegistries.cs, or OdsModels.cs for the chart / form / upload records.
// ─────────────────────────────────────────────────────────────────────────────

// ─────────────────────────────────────────────────────────────────────────────
//  Shared option / data types for the Odyssey design-system component library
//  (the Ods* components). One file so the small records stay discoverable and
//  the components themselves stay focused on markup. Each type mirrors the
//  matching design-system contract in the Odyssey Design System's components/<Name>/<Name>.d.ts.
// ─────────────────────────────────────────────────────────────────────────────

/// <summary>Size step shared by Avatar, IconButton and Spinner (sm · md · lg).</summary>
public enum OdsSize { Sm, Md, Lg }

/// <summary>OdsInfoTile value typography — Mono (numbers/dates) · Text (names/labels) · Sm (dates).</summary>
public enum OdsInfoTileVariant { Mono, Text, Sm }

/// <summary>
/// <c>OdsReferenceNumber</c>'s two sizes (design system: <c>size="sm" | "md"</c>): Sm is the list-row
/// meta line (caption, ellipsized, glyph on), Md the detail tile (body, wraps, glyph off).
/// </summary>
public enum OdsReferenceNumberSize { Sm, Md }

/// <summary>Button intent — filled (primary CTA) · outlined (secondary) · text (tertiary/nav) · danger (destructive).</summary>
public enum OdsButtonVariant { Filled, Outlined, Text, Danger }

/// <summary>Button size (design system: <c>size="md" | "sm"</c>) — Sm is the compact action inside a
/// message or a panel (Try again under an inline error), never a dialog footer or a page header.</summary>
public enum OdsButtonSize { Md, Sm }

/// <summary>
/// Chip semantic color. Never use brand tide/sea to encode money — use income/expense.
/// The Status* tones map to the account/budget lifecycle palette (--status-* tokens):
/// active (live), closed (settled history), archived (out of circulation — hollow dot).
/// </summary>
public enum OdsChipTone { Default, Income, Expense, Pending, Info, Tag, Warning, Error, Outline }

/// <summary>Badge tone — error (notification, default) · primary · neutral.</summary>
public enum OdsBadgeTone { Error, Primary, Neutral }

/// <summary>Money tint for a headline figure that flips sign — income (mint) / expense (coral).</summary>
public enum OdsValueTone { Income, Expense }

/// <summary>Avatar tone — neutral (default) or tide (brand-tinted).</summary>
public enum OdsAvatarTone { Neutral, Tide }

/// <summary>
/// How <c>OdsProfilePictureField</c> presents itself (Odyssey Design System · ProfilePictureField).
/// <c>Row</c> is the labelled control with text buttons — the discoverable default for a settings
/// page. <c>Overlay</c> makes the mark ITSELF the control, for a card that already shows the avatar
/// and cannot spare a second block; its actions are revealed on hover <b>and</b> on focus, with a
/// persistent badge, so hover is never the only affordance.
/// </summary>
public enum OdsProfilePictureVariant { Row, Overlay }

/// <summary>
/// How an avatar image meets its frame (Odyssey Design System · components/Avatar).
/// <c>Cover</c> square-crops — a person's photograph. <c>Contain</c> LETTERBOXES the image on a neutral
/// ground with a 3:1 boundary — a company logo, which carries transparency, is rarely square and must
/// never be cut. Choose it from what the image IS, not from the frame's shape: a wordmark cropped to a
/// circle is unrecognisable.
/// </summary>
public enum OdsAvatarFit { Cover, Contain }

/// <summary>
/// Determinate fill tone — default (brand) · income · expense (muted coral, e.g. an
/// under-budget spend) · pending · over (emphatic solid coral, e.g. over-budget).
/// </summary>
public enum OdsProgressTone { Default, Income, Expense, Pending, Over }

/// <summary>Skeleton shape — text (a line; use Lines for a paragraph) · circle (avatars) · block (cards/tiles/charts).</summary>
public enum OdsSkeletonVariant { Text, Circle, Block }

/// <summary>Direction of a StatTile delta — Up tints income green, Down tints expense coral.</summary>
public enum OdsDeltaDirection { Up, Down }

/// <summary>
/// The change/difference encoding an <see cref="OdsDelta"/> renders.
/// Variance — a reconciliation result (0 reconciled mint ✓, non-zero amber discrepancy, null disabled).
/// Directional — a period-over-period change (↑/↓/– arrow + magnitude; muted with <c>Neutral</c>).
/// Signed — a signed amount (+/− + magnitude, mint up / coral down).
/// </summary>
public enum OdsDeltaMode { Variance, Directional, Signed }

/// <summary>Donut layout — Row (ring beside legend) or Stack (ring above legend, two-up).</summary>
public enum OdsDonutLayout { Row, Stack }

/// <summary>Column alignment — Start (default) or End (right-aligned, monospace tabular figures).</summary>
public enum OdsAlign { Start, End }

/// <summary>Sort direction for a controlled <see cref="OdsTable{TRow}"/> column.</summary>
public enum OdsSortDirection { Asc, Desc }

/// <summary>
/// Data type of a sort field (Odyssey Design System · components/SortSelect). Drives the field's
/// natural default direction and its typed direction label (§4.4/§5 of the per-page sorting spec):
/// Text → Asc (A → Z) · Number → Desc (High → Low) · Date → Desc (Newest first) ·
/// Status → Asc (Defined order, over the enum's declared member order).
/// </summary>
public enum OdsSortType { Text, Number, Date, Status }

/// <summary>Lead-tile tint for an <c>OdsModal</c> header icon. Brand-tide by
/// default; Warning / Error for destructive or confirm dialogs.</summary>
public enum OdsModalTone { Brand, Warning, Error }

/// <summary>Where an <c>OdsModal</c> puts focus when it opens (Odyssey Design System · Modal
/// <c>initialFocus</c>). <c>Cancel</c> opens a destructive confirmation on its safe choice.</summary>
public enum OdsModalInitialFocus
{
    FirstField,
    Cancel,

    /// <summary>The dialog itself — for a body that is still loading and has no field yet.</summary>
    Dialog,
}

/// <summary>An <c>OdsModal</c>'s role (Odyssey Design System · Modal <c>role</c>, issue #383): a destructive
/// confirmation is an <c>AlertDialog</c>, opened on Cancel.</summary>
public enum OdsModalRole { Dialog, AlertDialog }

/// <summary>Live-region role of an <c>OdsAlert</c> (Odyssey Design System · Alert <c>live</c>):
/// <c>Alert</c> interrupts, <c>Status</c> is polite — for a persistent banner that renders on load.</summary>
public enum OdsAlertLive
{
    Alert,
    Status,

    /// <summary>
    /// No live role (design system · Alert <c>live="none"</c>). For a banner whose message a page
    /// announcer has already spoken, so the alert itself must not announce it a second time — the
    /// location map's <c>degraded</c> notice (issue #371).
    /// </summary>
    None,
}

/// <summary>Signal level for an <c>OdsSeverityIcon</c> — the glyph shared by Alert
/// blocks and the PageHeader problem-rollup toggle. Renders in currentColor so the
/// parent supplies the tint (amber / coral / sea).</summary>
public enum OdsSeverity { Warning, Error, Info }

/// <summary>Provenance state for an <c>OdsMatchIndicator</c> — where a matched
/// merchant/category value came from, conveyed as text. <c>Suggestion</c> is the
/// interactive sub-threshold chip; the rest are static annotations.</summary>
public enum OdsMatchState { None, Ai, Created, Manual, Suggestion }

/// <summary>
/// The direction an <see cref="OdsSettingField"/> setting may move, shown as a marker in the field's
/// outline beside the label. For a setting whose opposite direction is refused rather than merely
/// discouraged — a cap whose cost survives being lowered back, or a control that fails open when its
/// table fills, so a smaller number weakens it instead of tightening it.
/// </summary>
public enum OdsSettingBound { None, LowerOnly, RaiseOnly }

/// <summary>
/// <see cref="OdsCapacityField"/> shape — Stacked (the OdsSettingRow control column: input over a
/// "No limit" switch) · Inline (the OdsSettingField frame: one line, value then an inverse-action pill).
/// </summary>
public enum OdsCapacityFieldVariant { Stacked, Inline }

/// <summary>
/// Why a page save is about to clear a stored credential, and therefore which copy variant
/// <c>OdsSecretClearOnSaveDialog</c> uses (issue #8 G4/G7).
///
/// <para>
/// The two are not interchangeable phrasings of one warning. <see cref="Host"/> is about the
/// credential reaching a relay it was not entered for — the SMTP client connects first and
/// authenticates second. <see cref="StartTls"/> is about it going over an unencrypted connection,
/// where passive network position alone is enough to harvest it. A reader who is told the wrong one
/// is being warned about a threat that is not the one they just created.
/// </para>
/// </summary>
public enum OdsCredentialClearReason { Host, StartTls }

/// <summary>
/// Colour role for an <see cref="OdsRecordCard"/>'s right-hand headline figure — the finance
/// vocabulary, never the record's own accent. Neutral leaves it in the default ink; Info and Muted
/// carry a status reading (upcoming, and a settled or unsigned state) where the figure follows one.
/// </summary>
public enum OdsRecordFigureTone { Neutral, Income, Expense, Pending, Info, Muted }

/// <summary>
/// Value tint for an <see cref="OdsInfoTile"/> whose value carries a state colour rather than the
/// neutral ink — an upcoming date in info blue, a lapsed one in expense coral, a superseded fact
/// muted. Distinct from the icon chip's accent, which follows the record's type.
/// </summary>
public enum OdsInfoTileTone { Default, Info, Pending, Income, Expense, Muted }

/// <summary>
/// The node an <see cref="OdsEventRailMarker"/> draws on the rail (mirrors the DS
/// <c>EventRailMarkerProps.tone</c>).
/// </summary>
public enum OdsEventRailTone
{
    /// <summary>A small divider dot — a year boundary between entries.</summary>
    Tick,

    /// <summary>A hollow ring — the present, or an end that is still open.</summary>
    Open,

    /// <summary>A solid dot — a closed end, such as the day the record was added.</summary>
    Filled,
}

/// <summary>
/// Which shape of "nothing here yet" an <see cref="OdsEmptyState"/> draws (mirrors the DS
/// <c>EmptyStateProps.variant</c>): the centered icon-and-CTA panel, or the thin muted sentence
/// that stands in for an empty table frame or record section.
/// </summary>
public enum OdsEmptyStateVariant
{
    /// <summary>Centered icon tile, one-sentence title, optional description and a single CTA.</summary>
    Panel,

    /// <summary>The thin muted sentence — no icon, no action. Reachable directly as <c>OdsEmptyLine</c>.</summary>
    Line,
}

/// <summary>Text alignment of the empty sentence — leading inside a frame, centered for a whole list.</summary>
public enum OdsEmptyLineAlign { Start, Center }

/// <summary>
/// Tone of an <see cref="OdsRecordSection"/> notice band — Warning for a REVERSIBLE state the
/// reader can undo, Default for a cap or another standing limit (mirrors the DS
/// <c>RecordSectionProps.notice.tone</c>).
/// </summary>
public enum OdsRecordSectionTone { Default, Warning }
