# MudBlazor v9 + Ods component gotchas

The traps that compile cleanly and break at runtime, plus the project conventions that are easy to
undo by accident. Read this before creating or editing anything under
`Odyssey.Client/Components/Ods*.razor` or any page that consumes them.

This file is the **single copy** of these rules. The design-system skills
(`.claude/skills/odyssey-design-system/`, `.claude/skills/odyssey-design-system-changes/`) and the
`ds-frontend-sync` agent all link here rather than restating them — a second copy is how the three
drifted apart in the first place.

## Version reality

**MudBlazor 9.x**; the exact version is pinned in `Directory.Packages.props`. Some prose in the design-system artifact
(`project/README.md`) still says "MudBlazor v8"; that text is stale and the pin is authoritative. The
fix belongs in the artifact (see `.claude/design-system-artifact.md`), not in a client-side note.
Until then, treat **v9** as the truth.

## Razor traps that compile and then fail

| Trap | Symptom | Fix |
|---|---|---|
| **String params passed as literals** | Value renders as the literal source text | Prefix with `@`: `Label="@title"`, not `Label="title"` |
| `MudButton.StartIcon` / `MudIcon.Icon` / `MudIconButton.Icon` (so `OdsIconButton` and `OdsRowAction.Icon`) given a Material **ligature** | Nothing renders, no error — an icon button stays clickable but blank | Pass an SVG constant (`Icons.Material.Filled.Add`), or render a `material-icons` span |
| `< N` inside a switch pattern | Razor parse error | Parenthesize or restructure the expression |
| `MudFileUpload` `ActivatorContent` | Does not exist in v9 | Use `CustomContent` |
| `MudMenu` with custom `ActivatorContent` | MudMenu wraps it in its own `<div tabindex="0" role="button" aria-expanded>`, so a button inside is a button nested in a button: two tab stops, `aria-expanded` on the unnamed div (issue #255). It also never opens unless the content forwards `context.ToggleAsync` | Don't use it — a source lint fails the build. An icon menu uses MudMenu's built-in `Icon` + `AriaLabel` (`OdsMenu`); a select-style control with its own trigger uses `OdsPopupMenu` — one real button beside a `MudPopover`, whose panel role (`menu` of `menuitemradio` rows, or a `dialog` for a checkbox/search panel) always matches the trigger's `aria-haspopup`. MudMenu is unusable there anyway: it hard-codes `role="menu"` on its list |
| `ShowMessageBox` | Removed | Use `ShowMessageBoxAsync` |
| `MudAutocomplete` free text discarded | Typed value lost on blur | Set `CoerceValue="true"` |
| `MudAutocomplete<T>` over a record type (`OdsCombobox`) reading typed text in `OnBlur` | Text is already empty: `CoerceText` (default on) resets it to the old value *before* `OnBlur` fires, so a free-text commit sees nothing | Turn `CoerceText`/`CoerceValue` off and commit yourself — `OdsCombobox FreeText="true"` does exactly this. Do it from a wrapper's bubbled `input` (capture) and `focusout` (commit) events, not from the component: its `Text` updates and its `OnBlur` fires asynchronously, so a quick Tab (or a loaded CI runner) moves on before the commit lands. In bUnit, drive it with `.FocusOut()`, since `.Blur()` does not bubble |
| `OdsCombobox` in async mode (`SearchAsync`, issue #383) | MudAutocomplete's own `MinCharacters` closes the popover and never calls the search below the minimum, so nothing could announce *Type at least 2 characters* | Leave `MinCharacters` unset: `OdsAsyncSearch` owns the minimum, the debounce and latest-wins cancellation, and reports its state on the combobox's own polite status line outside the portaled popover. Test the timing on `OdsAsyncSearch`, not through MudBlazor's popover |
| Grouped rows or a footer row in `MudAutocomplete` (`OdsCombobox` `Groups` / `FooterOption`, issue #383 v5) | `MaxItems` defaults to **10**, so the last group and the always-last footer row are silently cut off; and the listbox is flat, so a nested `role="group"` cannot be rendered | `OdsCombobox` sets `MaxItems="null"` whenever either is set, draws each heading as an unpickable row (`ItemDisabledFunc`) and opens the group's first row's accessible name with the group's name. A footer pick hands over the typed text and restores the value; NoItemsTemplate never shows (the footer is always a row), so the empty/short text goes in `BeforeItemsTemplate` |
| `MudAutocomplete` as a dialog's first field | `OpenOnFocus` defaults to **true**, and `OdsModal` focuses the first field on open, so the list drops over every field below before the user touches it | Set `OpenOnFocus="false"`: it still opens on a click, typing or the arrow keys. `OdsCurrencySelect` and `OdsCombobox` both do; a new `MudAutocomplete` wrapper must too |
| A test selecting `fieldset` to find `OdsRadioGroup` | Every outlined `MudTextField` renders its notch as a `<fieldset>`, so a bare `fieldset` selector matches the text fields first | Select `fieldset.odc-radiofield` |
| A dialog whose save runs from `OdsFormDialog`'s `OnSubmit` and sets state for its own `OnAfterRenderAsync` (focusing an error summary) | The submit is the form dialog's event, not the host component's, so the host does not re-render and its after-render work never runs | Call `StateHasChanged()` before returning `false` from the submit |
| `OdsModal` head/content/foot CSS override ignored | Base MudBlazor rule wins on source order | Prefix the selector with `.mud-dialog ` |
| `@*…*@` **inside a component's attribute list** | Attributes after it are silently dropped | Put the comment on the line *above* the tag (`RazorAttributeCommentTests` fails the build on this) |
| `continue` / `break` **inside an `@foreach` body** | Razor parse error, or control flow that does not compile | Restructure as `@if`/`else` — a code block in a markup region cannot jump out of the loop |
| **Two `@(…)` expressions side by side in one attribute value**, inside a `@<text>` **RenderFragment lambda** | `error CS1026: ) expected` at the second `@(`, with no hint that the lambda is what makes the difference — one conditional plus a literal suffix compiles fine in the same place | Build the string in the code-behind and interpolate once: `class="@RoleClass(role)"` |
| A `[Parameter]` named **`Assets`** | `CS0108 … hides inherited member 'ComponentBase.Assets'` — .NET 10 added `ComponentBase.Assets` (static-asset mapping), so a design prop called `assets` cannot keep its name | Rename it (`OdsAllocationDonuts` uses `AssetSlices` / `LiabilitySlices`) and say why on the parameter |
| A page-state **record with a derived member of its own type** (`public MyState Normalized => …`) | `QueueSave` silently writes nothing — System.Text.Json serializes every public getter, recurses into the derived member and throws `JsonException` (object cycle), which the service swallows | `[JsonIgnore]` every derived member, and pin the round trip in a test (`NetWorthRangeTests`) |
| An Esc handler on an input inside an `OdsModal` ("first Esc clears the field") | The dialog closes anyway — MudDialog's own Esc listener closes it before any Blazor `@onkeydown` runs, and `OdsModal` has already set `Open = false` by the time `OnClose` fires, so neither can veto it | Stop the key at the input in JS: `odsComboboxKeys(id)` (`wwwroot/index.html`) clears a filled input, hands the value back through an `input` event and swallows that Esc; the next one closes the dialog (`LocationSearch`) |
| A key-dependent `preventDefault` (stop ArrowUp/ArrowDown moving the caret only while a list is open) | Either every key is prevented, typing included, or none is — `@onkeydown:preventDefault` is fixed at render time and cannot look at which key was pressed | Do it in a JS `keydown` listener that reads the key and the control's state (`odsComboboxKeys` checks `aria-expanded`), and leave the Blazor handler to update state |
| `MudDatePicker` (so `OdsDatePicker`) whose `Value` the host sets from code | `ValueChanged` fires with that same date, so a host that treats every change as the user's pick acts on its own update — the Temperature history window flipped to *Custom* whenever a preset moved it | Ignore a value equal to the one the host already holds (`WeatherHistorySection.PickFrom` / `PickTo`, `Odyssey.Client/Pages/Weather/WeatherHistorySection.razor.cs`) |
| `.odc-sr-only` on a **`<table>`** | The caption and cells still take up width and the page scrolls sideways at phone size: a table box is not clipped by its own `overflow`, so the 1px/`overflow: hidden` rule does not hide it | Put the class on a wrapping `<div>` (`WeatherHistoryChart.razor`) |
| A `<caption>` on `MudTable` | MudTable 9 has no caption slot; `ColGroup` lands inside `<colgroup>`, and splatted attributes land on the outer `<div>`, not the `<table>`. Inserting a `<caption>` from JS puts a node Blazor does not own at the front of a `<table>` whose children Blazor patches by position | Don't. `OdsTable` and `OdsRecordTable` are native `<table>` markup and render `Caption` / `RowHeader` themselves (issue #451, PR #457 review). A row header is `RowHeader`, never a hand-built `<th>` in a cell renderer |
| A clickable row drawn as `<div role="button" tabindex="0">` | Space scrolls the page before the handler runs — `@onkeydown:preventDefault` is resolved *before* the handler, so it can only reflect the previous keystroke | Use a real `<button type="button">` and reset its styles in CSS; Enter, Space, focus and the role all come free |
| Moving focus to a field inside an `OdsModal` body from the host's `OnAfterRenderAsync` (a wizard's next step, a row just added) with `odsFocusById` | Nothing is focused, no error — the body is teleported into `MudDialogProvider`, which renders *after* the host component, so on the host's after-render the new element is not in the DOM yet and `getElementById` finds nothing | Defer the move: `odsFocusFirstIn(id, true, 2)` (`wwwroot/index.html`) waits two animation frames, then focuses the first visible control inside the element, else the element itself (`RecipeDialog.OnAfterRenderAsync`) |
| `OdsSpinner` on a brand-coloured ground (a busy play toggle), recoloured with `color:` | The spinner is invisible: `OdsSpinner` is `MudProgressCircular Color="Color.Primary"`, whose `.mud-primary-text` sets `color` with `!important`, so the stroke stays primary on primary | Set the stroke on the circle itself: `.my-host .mud-progress-circular-circle { stroke: var(--mud-palette-surface); }` (`.odc-mplayer-toggle`) |

## Project conventions

- **Component library:** `Odyssey.Client/Components/` — the `Ods*.razor` atoms. Shared model
  types live in `OdsModels.cs`; enum icon/colour/label metadata belongs in `OdsTypeRegistries.cs`
  (and the `*Visuals` types beside it), never hardcoded at a call site.
- **A registry `Icon` may be one typographic glyph, not a ligature** — `ContractEventTypes`'
  `TermChanged` is `§`. It renders because `.material-icons` (`wwwroot/css/fonts.css`) takes
  `var(--font-icons)`, whose text-font fallback draws any character Material Icons lacks. So it works
  only in a `material-icons` span (`OdsMIcon`, the Ods pickers and rails) — never in `MudIcon.Icon`.
- **Attaching a file or a photo goes through ONE dialog per medium**, never a per-surface upload
  dialog: `Pages/Attachments/AttachDocumentsDialog` (Upload new · From Files) for accounts,
  transactions, tax statements, contracts, properties, journal entries, tasks and books, and
  `AttachPhotosDialog` (Upload new · From Photos) for journal entries, albums, books and the Photos page
  (DS `ui_kits/web/AttachDocumentsModal.jsx` / `AttachPhotosModal.jsx`). They live under `Pages/`,
  not `Components/`, because they inject API clients — no `Ods*` atom does. The dialog uploads and
  hands each file to the host's `Attach` callback; the host owns the link, its request shape and
  its failure toast. A surface's differences are parameters (`Kinds`, `GuessKind`, `Validity`,
  `RestrictToDocumentTypes` for the server-enforced `DocumentContentTypes`, `SurfaceMaxMegabytes`),
  and the tabs follow the caller's claims (`files.create` / `files.read`, `photos.read`). The Attach documents
  dialog's body is `DocumentSourcePanel` (DS `AttachDocumentsModal.jsx` · DocumentSourcePanel): a surface that already
  is a dialog — the AI recipe import composer — shows that panel inline with its own `Pool`, `Cap` and `Counts`
  instead of opening a dialog on top of a dialog.
- **A field shows its help and its error together, and its control is described by both.**
  `OdsFieldShell` renders the help line, then the error line on its own `{id}-help-error` id when
  help is present (on `{id}-help` when it is not), so a wrapper that owns its input lists both ids in
  `aria-describedby` — `OdsMoneyField` is the reference. The two wrappers built on `MudTextField`,
  `OdsField` and `OdsCurrencySelect`, are the deliberate exception: MudBlazor swaps `HelperText` for
  `ErrorText`, so there the error replaces the help. Matching the design system would mean drawing
  both lines outside MudBlazor's helper slot, which was judged not worth it (October 2026).
- **Foundation tokens:** `Odyssey.Client/wwwroot/css/app.css`. Global component CSS:
  `wwwroot/css/odyssey-components.css`. Palette wiring: `Odyssey.Client/Theme/OdysseyTheme.cs`.
- **Scoped CSS travels with its component.** Moving markup into a child means moving the matching
  `.razor.css` rules too, or they silently stop applying.
- **Spacing tokens are `--space-1` … `--space-16`** on a 4px base. MudBlazor's `pa-N` / `ma-N`
  utilities map 1:1. There is no `--spacing-*` family — a `var(--spacing-md)` will simply resolve to
  nothing.
- **No raw hex, no raw `px`** in component or page CSS. Values flow from tokens.
- **Glyph and small-type sizes have their own scales.** A Material Icons glyph takes `--icon-xs` …
  `--icon-2xl` (14 / 16 / 18 / 20 / 24 / 28px), and type below the MudBlazor steps takes `--fs-micro`
  (10px), `--fs-label` (13px), `--fs-figure` (22px) or `--fs-amount` (30px). An odd size snaps to the
  scale rather than getting a literal. Control geometry reads `--control-h`, `--control-pad-y`,
  `--iconbtn-size` and `--cell-pad-y`, which `[data-density='compact']` switches to the dense step.
- **`.material-icons` sizes at zero specificity** (`:where(.material-icons)` in `wwwroot/css/fonts.css`,
  mirroring the design system's `icons.css`), so any component rule that sizes a glyph wins without
  `!important`. Don't add one back.
- **Every `*-soft` / `*-border` tint is derived**, not written: `color-mix` of its base colour at the
  theme's `--tint-soft` / `--tint-border` strength (`app.css`, "Derived tints"). Change the base or the
  strength, never the tint, and don't reintroduce an `rgba()` literal for one.
- **Text on an amber tint is `--warning-text`, never `--pending-text`.** With the light
  `--finance-pending` at amber-600, amber-700 (`--pending-text`) on `--finance-pending-soft` — or on
  `--status-closed-soft`, derived from the same stop, and whether the tint is on the rule or its container — measures
  ~4.4:1 on white — under WCAG 1.4.3's 4.5:1 — while amber-800 (`--warning-text`) clears ~6.2:1. This
  deliberately diverges from the design system's chip rules. `--pending-text` stays right for text on a
  plain surface, and `--finance-pending` for fills, dots and glyphs. `DerivedTintTokensTests` fails on the
  pairing anywhere in the client CSS, following a container's tint through its class prefix.
- **`--rec` / `--rec-soft` are component API, not tokens.** `OdsRecordCard` / `OdsRecordBody` publish
  them from the record's type colour and nothing declares a default, so every use site writes the
  brand fallback: `var(--rec, var(--brand-text))`,
  `var(--rec-soft, color-mix(in srgb, var(--brand-text) 16%, transparent))`.
- **Brand colours are brand only.** Tide (teal) and Sea (cyan) never encode income or expense — mint
  and coral do. No emoji, no gradients in product chrome. Numbers tabular; negatives use `−` plus
  the expense colour.
- **Money is the amount followed by its ISO 4217 code — `1,234.56 USD`, never `$1,234.56`** — and
  every figure goes through `OdsMoney`, the one formatter. Several shipped currencies share a glyph
  (`$` for USD and CAD, `kr` for NOK and SEK), so a symbol is ambiguous exactly where the figure
  matters. Do not build a `NumberFormatInfo` with a `CurrencySymbol`: the currency's row supplies
  only its decimals now (`OdsMoney.MinorUnitsOf`, so JPY renders none). `Format` marks a negative
  and leaves a positive unpadded; `Signed` is for a figure whose direction is the point (a net, a
  delta) and fills the same slot with a real `+` — never glue one onto a `Format` string, it lands
  outside the slot and breaks the column. The lead is U+2212 then a **figure space** (U+2007), which
  is digit-width and non-collapsing where an ordinary space is neither. A figure with no currency —
  a naive cross-currency aggregate — carries **no code at all**, rather than a generic `$` asserting
  a denomination it is not in. The one place a symbol still belongs is the Currency admin record,
  where `Symbol` is a stored field being edited.
- **Deliberate exception:** the picker `oklch(...)` literals mirror the design system on purpose and
  are **not** tokenized. Don't "fix" them. The exception covers a **glyph on its soft ground** only:
  those hues sit at L ≈ 0.77 and read ~2:1 on the light theme as authored, so none may become a
  **chart line**. A term's figure and chart line take its direction's finance hue instead
  (`TermVisuals.ValueColor`); the per-theme term ink tokens that once served account terms (which
  stated no direction) were retired with them in issue #190.
- **A registry colour is never painted raw — it goes through the light-theme lightness cap** (issue
  #164; DS `handoff/README.md` → *Registry glyph lightness*). The constants stay as authored; on light
  `--glyph-l` caps a glyph at L 0.58 (3:1) and `--glyph-text-l` caps a colour used as text at L 0.50
  (4.5:1), keeping chroma and hue; dark passes `l` through. In markup or code write
  `OdsGlyphInk.Glyph(color)` / `OdsGlyphInk.Text(color)`; in CSS reading a published colour
  (`--rec`, `--odc-infotile-accent`, `--odc-er-node-fg`, `--odc-cardsel-accent`) write
  `color: oklch(from var(--rec, var(--brand-text)) var(--glyph-l, l) c h)`. Soft tints keep the
  authored colour. Pick the cap by what is painted, not by where: a colour drawn as **text** (a chip
  label, a value figure, a "Scheduled" tag) takes `Text` — `Glyph`'s 0.58 clears 3:1 but not 4.5:1.
  The same applies to a pale authored `oklch(...)` literal in CSS (e.g. `--ods-amber`): wrap it as
  `oklch(from oklch(…) var(--glyph-text-l, l) c h)`, never paint it raw. `OdsGlyphInk` is for trusted
  colours and shape-checks its input (hex, `oklch`/`rgb`/`hsl`, `var(--…)`), painting `inherit`
  otherwise. **Fallback:** a browser without relative colour syntax drops the whole declaration, so
  the glyph or text inherits the surrounding text colour — contrast kept, hue lost. That is the
  accepted degradation; don't add a raw-colour fallback declaration before the wrap, which would
  re-open the light-theme failure on exactly those browsers. `RegistryGlyphContrastTests` measures
  every registry (clipped and CSS gamut-mapped), and `RegistryGlyphInkSourceTests` fails on a raw
  site, a `Glyph` at a text site, or a pale literal; chart series are out of scope.
- **An unavailable action is ABSENT from a menu, never dimmed.** `OdsMenuItem.Disabled` makes
  `OdsMenu` skip the item entirely, along with any divider or header the omission orphans — there is
  no `Description`/note property any more, and no disabled-item styling to reach for. Where the user
  needs to know *why* a capability is missing, the surface says so in its own copy: an
  `OdsRecordSection` notice band or a helper line, which is readable without opening anything.
  `OdsMenuUnavailableItemTests` pins the filter and all four orphan shapes.
- **A money / amount field's LEAD is a vocabulary, not a sign.** `OdsMoneyField` and
  `OdsAmountField` take `DirectionOptions` — exactly two `OdsDirectionOption`s — and show each
  state's own `Short` word where the sign would be, tinting from the option's **`Tone`** rather than
  from its `Value`. That last part is the trap: a vocabulary whose values are `Outgoing`/`Incoming`
  emits `tone-Outgoing` if the tone is derived from the value, which matches no CSS rule and leaves
  the figure the wrong colour with nothing failing. Prefer `Short` to `Icon` for an in/out
  vocabulary: an arrow beside a figure reads as that figure rising or falling. Registries supply the
  pair (`TermDirectionVisuals.LeadOptions`); a call site never hand-rolls one.
- **`OdsBreakdownTile`'s total row is ON by default**, as it is in the design system — the earlier
  opt-in divergence is retired. A new tile therefore closes with a total unless you say otherwise.
  Pass `TotalValue` for a figure the arithmetic cannot produce (a net, or rows whose counts are
  rendered nodes — it wins over the sum and needs no `Total`), and `Total="false"` for a
  distribution whose sum means nothing. There are three shapes of that, and all three are live in
  the tree: rows that **overlap** (a photo sits in several albums and carries several tags, so
  per-tag counts sum one photo many times — Photos, Journal); rows that are a **slice** of one
  another (contracts' "Ending soon" is inside Active, so that tile passes the real
  `Summary.TotalContracts` as `TotalValue`); and rows that **omit a bucket the data can hold**
  (Accounts "By type" renders `AccountTypeVisuals.Selectable`, which excludes the persistable
  `AccountType.Unknown`, so its rows partition what is drawn but not what exists).
- **An empty section or table frame is `<OdsEmptyLine>`, not a hand-rolled `<div>`.** The retired
  `.empty-line` / `.con-empty-line` classes are gone; `Align="Center" Pad="Lg"` is the whole-list
  form. `OdsEmptyState` still owns the panel shape (icon + title + one CTA) and reaches the line
  through `Variant="OdsEmptyStateVariant.Line"` when a surface chooses between the two.
  `OdsRecordSection` wraps a record band's divider, its optional refused-write notice and that empty
  line, so a section stops re-deciding what "nothing here" looks like.
  **Inside an expanded record that line is never framed.** The card frame (`.acct-table-frame`) belongs
  to the rows: the section component renders it around its table only when there are rows, and the host
  never wraps the section in it. A section whose empty state has its own controls (Smart tags, a map
  with *Try again*) keeps its frame.
- **An unavailable control that may hold focus is `AriaDisabled`, never `Disabled`** (issue #351).
  A native `disabled` drops focus to `<body>`, so a button that becomes unavailable *because it was
  pressed* (Run now) loses the user's place. `OdsButton.AriaDisabled` and `OdsSwitch.AriaDisabled`
  keep the control focusable, set `aria-disabled` and swallow the click or change; put the reason
  beside it as visible text. `OdsSwitch.Busy` is the same plus `aria-busy`, for a save in flight.
  `OdsButton.Loading` alone is natively disabled; pass `AriaDisabled` with it on a button the user
  presses to start the work it then shows as busy (Save, Refresh status), so a failure leaves focus there.
- **A non-optimistic `OdsSwitch` is reset with `ResetKey`, not by re-assigning `Value`.** MudSwitch
  keeps its own checked state, so a refused save would leave the thumb where the user put it. Bump
  `ResetKey` and the switch rebuilds from the model and takes focus back.
- **A dialog opened from a row's `⋯` menu passes `ReturnFocusToId="@ctx.MenuTriggerId"`.** The menu
  item that opened it unmounts with its popover, so the modal's captured opener is gone by close;
  the fallback chain is that id → the opener → the page `<h1>`. A destructive confirmation also
  passes `InitialFocus="OdsModalInitialFocus.Cancel"`. A card that is not an `OdsRecordTable` row names its trigger
  with `OdsMenu.TriggerId` (an id on the menu root, as `PageHeader.ActionMenuId`; `NewsFeedCard.MenuTriggerId`).
- **Keep a closed dialog MOUNTED until the next open.** `OdsModal` restores focus on its own open→closed render; a host
  that nulls the dialog's record in `OpenChanged(false)` unmounts it first, and focus falls to `<body>`. Guard the
  close work with the previous `Open` value instead (issue #648, `NewsFeedsPage.Images.cs`).
- **A dialog that closes because the page is navigating away passes `RestoreFocusOnClose="false"`** to `OdsModal`
  (issue #614: the OPML report's "Review them under Podcasts"). The route change's `FocusOnNavigate` places focus;
  a return to the trigger would race it and leave focus on a control of the page being left.
- **`OdsLiveAnnouncer.Announce(text)` re-announces identical text; setting `Message` does not.** A
  screen reader ignores a live region whose content did not change, so two "Rate deleted" in a row
  would be heard once. `Announce` clears, waits a frame and sets. `OdsAlert.Live` picks
  `alert`/`status` explicitly when the severity's default role is wrong for the surface.
- **`OdsRecordTable` ignores a row click that lands inside an interactive element**, so a switch or
  link in a cell no longer also expands the row. Focus follows expand/collapse and edit start/end,
  and `OdsRecordEditContext.Done()` ends an edit the template saved itself.
- **A tag or calendar colour reaches a style only through `Theme/UserColor`** (issues #392, #394).
  It is user data, so `UserColor` re-validates it with `HexColor.IsValid` and rebuilds the CSS from the
  parsed bytes; `OdsAvatar.UserColor` and `OdsChip.UserColor` are the typed entry points. Never put
  `tag.Color`, `calendar.Color` or `DisplayColor` into `style`, `Bg` or `Fg` directly —
  `UserColorSinkLintTests` fails on it. Code-constant registry colours (`OdsGlyphInk`, charts) are out
  of that rule's scope.
- **An album's icon and colour are drawn only through `Pages/Photos/AlbumVisuals`** (issue #406):
  `Glyph(icon)` for the glyph (an unknown key falls back to `PhotoAlbumIcons.Default`) and
  `Ink` / `GlyphStyle` for its ink, which go through `UserColor.Glyph`. Never spell the album glyph as a
  `"photo_album"` literal, and never build an `UpdatePhotoAlbum` by hand outside the album form — start a
  partial edit from `AlbumWrites.From(album)`, because the album `PUT` is full replacement and a missing
  icon or colour is cleared. `AlbumSourceLintTests` and `UserColorSinkLintTests` enforce all three.
- **A form dialog whose design puts an error summary in its footer hosts `OdsModal` directly**, not
  `OdsFormDialog`, which has no footer slot (`RecipeDialog`, `BookDialog`).
- **A confirmation whose body needs markup passes `OdsConfirmDialog.BodyContent`**, which renders in
  place of the string `Body` inside the same described paragraph (the podcast Remove dialog's bold
  episode title, wrapped in `<bdi>` with the feed's `lang`).
- **A surface whose design names its own copy-failure text calls the three-argument
  `IClipboardService.CopyAsync(text, success, failure)`** (News "Copy link"); the two-argument form
  keeps the generic error. It is an overload, not an optional parameter, so Moq setups of the
  two-argument form keep compiling.
- **Chips in a record card's name row are default size** on News, Podcasts and Books, as in the design
  system — no `Class="sm"`, no `PodcastAudioStateChip Compact`. Info tiles inside those cards stay
  neutral through the `.nw-feed` / `.nw-card-wrap` / `.pod-card-wrap` wrappers, which reset
  `--odc-infotile-accent`; only the record itself carries the type colour.
- **Filter-bar triggers carry their name only**, even where a design-system kit file still passes an
  `icon` to a filter multi-select (Background jobs): `DropdownConsistencyTests` fails on a trigger glyph.
- **`OdsFieldShell.ErrorIsAlert="false"`** keeps an error line out of `role="alert"` when the surface
  announces it another way (the tag colour picker's submit-time errors, which focus the field instead).
- **`MudPopover` flips vertically, never sideways.** A panel anchored beside a narrow element runs off the right
  edge of a phone and widens the page. Below 600 px pin it to the gutters with `left: 8px !important` and a
  `calc(100vw - 16px)` width on its `PopoverClass` (the journal weather popover, `weather.css`); `!important` is what
  beats the inline position MudPopover writes. MudBlazor's sheet also loads after ours, so a panel's padding goes on
  `.mud-popover.<paper-class> .<panel-class>`, or `.mud-list` wins at equal specificity.

## Running the client while iterating

**Do not `dotnet build` or `dotnet run` `Odyssey.Client` while the dev server is up** — it desyncs
the `blazor.boot.json` hashes and the app fails to start. Stop the dev server first, or verify
through the running server instead of rebuilding.

Drive the live app on **`localhost:5199`**, not `127.0.0.1` — the auth cookie is host-scoped, so the
IP form silently fails to authenticate. Seeded credentials are in `Odyssey.TestData/DemoDataDefaults.cs`; see the `run-odyssey`
skill for bringing a stack up.
