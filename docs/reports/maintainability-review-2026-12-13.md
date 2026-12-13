# Maintainability review — 2026-12-13

A static review of the whole solution (Mode 4, no running stack), by the senior architect reviewer agent.
It looks for **dead code** first, then **duplication**, then any other maintainability or quality
problems. No code was changed, and no GitHub issues or comments were created.

**How the findings were verified.** Scripts indexed every identifier in the tracked
`.cs`/`.razor`/`.js`/`.json`/`.yml`/`.css` files. They reported types and members whose name appears only at
the declaration, or only in test projects. They also reported DI registrations that nothing resolves, CSS
classes no markup uses, and code blocks that repeat with the identifiers normalised. Every candidate was then
checked by hand with `git grep` before it went into this report. A reference counts if it is in Razor markup,
reflection, a route, DI, JSON or a test. Findings that CLAUDE.md or `docs/architecture/*.md` declare
deliberate were left out or labelled as a "rule-cost" suggestion. Where something is speculation, the text
says so.

Sizes, for scale: ~338k lines of production C#/Razor (migrations excluded), ~309k lines of tests,
11,660 test methods.

---

## Executive summary — top recommendations (value ÷ effort)

1. **Move `DbErrors` out of `Odyssey.Core.Journal` (DU-4, S).** It is a provider helper that 21 files in
   8 modules use. Its namespace is the **only** reason the Finance→Journal allow-list in
   `StoredFilesSourceLintTests` still has its three entries, and why `InstrumentDbErrors` exists as a copy.
   Moving it to the root `Odyssey.Core` namespace empties the allow-list and deletes the copy. This is the
   best value-for-effort item in the report.
2. **Delete the unused members and dead registries (DC-1, DC-2, DC-3, S).** That is 11 members nothing calls,
   ~6 production members that only tests call, and ~20 lines of unused CSS. This is quick, carries no risk
   and is verified.
3. **Make the tag CRUD generic (DU-1, M/L).** Seven near-identical module-local tag services (~1,660 lines)
   and ten controllers (902 lines) re-implement one shape. The typed client already treats that shape as
   generic (`ITagsApiClient<TTag>`, `TagWrite`). `JournalTagService` and `JournalTaskTagService` differ only
   in names.
4. **Collapse the per-area "limits" stack (DU-2 + DU-6, M).** Account/Contract/Property limits are each a
   lookup, a controller, an API client and a client cache. The three copies differ by 6–10 lines per layer.
   A generic single-flight client cache would also absorb the Import, Upload and MapStyles caches.
5. **Give the streaming-download headers one helper (DU-5, S).** The block that sets `nosniff`,
   `Content-Disposition` and `X-Odyssey-Export-Rows` is copied in 5 controllers, and the copies have already
   drifted (only calendar sets `Cache-Control: no-store`). The header name is a string literal in 10 places
   across the API and the API client.
6. **Remove leftover test infrastructure (DC-5 + DU-10, S).** 14 `OdysseyApiFactory` subclasses re-register
   the in-memory context that the base already isolates, and in doing so drop the base's shared-store root
   and transaction-warning settings. Five test files still alias `CalendarContext = OdysseyContext`. Three
   test projects hand-roll a repository-root walk although `TestShared/SourceTree.cs` is already linked
   into each of them.
7. **Register `OdysseyContext` once (DU-7, S).** Three hosts each pin `MariaDbServerVersion(11, 4)` and
   wire up the context their own way. One `AddOdysseyDbContext()` in `Odyssey.Context` would make any
   difference between hosts (for example the news query interceptor) a deliberate choice rather than an
   accident.
8. **Merge the owned sub-resource pairs (DU-3, M).** Account/Property estimates are declared "behaviourally
   identical" in a doc comment yet ship as two controllers and two services. The Contract/Property
   smart-tag services differ by 17 lines, the event services share one table but not their code, and the
   ContactEmails/ContactPhones controllers differ by 12 lines.
9. **Make the source-text test tier explicit (OT-4, M).** 142 of 385 `Odyssey.Client.Tests` files read
   source text, and at least 113 assertions match literal code or markup substrings. Give them a trait,
   prefer behavioural bUnit tests, and move structural rules into analyzers.
10. **Replace literal bounds with their constants (DU-9, S).** 31 numeric `Min`/`Max` literals in
    `Settings.Catalogue.cs` restate `SystemSettingsBounds` values that already exist. A reflection test
    catches drift today, but using the constant makes the test and the duplicate unnecessary.

---

## Summary table

| ID | Category | Title | Impact | Effort | Confidence |
|---|---|---|---|---|---|
| DC-1 | Dead code | 11 production members with zero references | Low–Med | S | High |
| DC-2 | Dead code | Production members reachable only from tests | Low | S | High (usage) / Med (intent) |
| DC-3 | Dead code | Unused CSS rules (`.trm-chart*`, `.trm-delta*`, `.wx-advisories`, `.wx-nopoints`) | Low | S | Medium |
| DC-4 | Dead code (rule-cost) | Nine "DS parity — no consumer yet" components (~570 lines) | Low | S | High (unused) |
| DC-5 | Dead code / test hygiene | Redundant per-class DB isolation in Api.Tests; stale `CalendarContext` alias | Medium | S | High |
| DU-1 | Duplication | Module-local tag CRUD copied ×7 services, ×10 controllers | High | M/L | High |
| DU-2 | Duplication | Per-area limits slice (lookup → controller → API client → cache) ×3 | Medium | M | High |
| DU-3 | Duplication | Owned sub-resource pairs (estimates, smart tags, events, contact methods) | Medium | M | High |
| DU-4 | Duplication / layering | `DbErrors` in the Journal namespace forces a Finance allow-list and a copy | Medium | S | High |
| DU-5 | Duplication / drift | Streaming-download header block ×5, header literal ×10 | Medium | S | High |
| DU-6 | Duplication | Client single-flight caches written six times | Low–Med | S | High |
| DU-7 | Duplication | `OdysseyContext` registration and MariaDB pin ×3 hosts | Medium | S | High |
| DU-8 | Duplication (rule-cost) | 21 mirrored enum pairs Context↔Dtos, with knock-on rule copies | Medium | L | Medium |
| DU-9 | Duplication | Literal bounds in the settings catalogue despite `SystemSettingsBounds` | Low–Med | S | High |
| DU-10 | Duplication | Three hand-rolled repository-root locators in tests | Low | S | High |
| DU-11 | Duplication | VJOURNAL/VTODO import dialogs are near copies | Low–Med | M | Medium |
| DU-12 | Duplication / config | Rate-limit defaults stated twice; 5 policies missing from appsettings | Low–Med | S | High |
| OT-1 | Structure | `Program.cs` is 972 lines with 119 inline registrations | Medium | M | High |
| OT-2 | Complexity | 45 production files over 800 lines | Medium | L | High (facts) |
| OT-3 | Readability | Comment volume (22 % of lines, 4,275 issue refs), comments used as a changelog | Medium | M (policy) | Medium |
| OT-4 | Test structure | Source-text assertions are a large, refactor-hostile tier | Medium | M | High (facts) / Med (remedy) |
| OT-5 | Docs drift | CLAUDE.md layout tables are stale; a parallel `copilot-instructions.md` | Low | S | High |
| OT-6 | Organisation | Namespace and folder placement (Weather/Location DTOs, client page folders, `*Card` pages) | Low | M | Medium |
| OT-7 | Consistency (nits) | Positional DTO records, literal decimal precisions, hand-rolled toasts | Low | S | High |

---

## Dead code

### DC-1 — Production members with zero references

**Problem.** `git grep -w` finds only the declaration for each of these:

| Member | Location | Note |
|---|---|---|
| `BackfillScanDays` (private const) | `Odyssey.Core/Weather/WeatherFeedFetchService.cs:83` | Unused private constant; the compiler doesn't warn on it. |
| `NewsArticleExtraction.EndedText` | `Odyssey.Client/Pages/Internet/NewsArticleExtraction.cs:395` | Its doc says "the notice text the announcer says once when a run ends". Nothing calls it. *Speculation:* either a refactor dropped the screen-reader announcement, or the announcement moved elsewhere. Check before deleting. |
| `WeatherVisuals.KmAway` | `Odyssey.Client/Pages/Weather/WeatherVisuals.cs:374` | Sits next to `Km`, which is used. |
| `NewsArticleBody.ParagraphCount` | `Odyssey.Client/Components/NewsArticleBody.razor:64` | Public property; no test reads it either. |
| `OdsLocationMap.ShownMarkers` | `Odyssey.Client/Components/OdsLocationMap.razor.cs:105` | An `internal` test seam that no test uses. |
| `RecipeImportFailureCodes.BeforeSend` | `Odyssey.Dtos/Recipes/RecipeImportDtos.cs:359` | Neither the server nor the client reads it. |
| `RecipeImportWarningCodes.TruncatableFields` | `Odyssey.Dtos/Recipes/RecipeImportDtos.cs:379` | Same. |
| `IsbnRules.IsValidOrEmpty` | `Odyssey.Dtos/Books/IsbnRules.cs:88` | Its doc calls it "the client's field rule", but the client uses `IsbnRules.Check`/`Message` (`Pages/Library/BookVisuals.cs:107`). |
| `BookLimits.MaxIsbnLength` | `Odyssey.Dtos/Books/BookLimits.cs:12` | `MaxIsbnInputLength` is the one in use. |
| `NewsFeedKindChoices` | `Odyssey.Dtos/Internet/PodcastEnums.cs:170` | Only tests use it (see DC-2). |
| `OdsTypeRegistries.ExchangeRateBackfillState` enum + `ExchangeRateBackfillStates` map | `Odyssey.Client/Components/OdsTypeRegistries.ExchangeRateSync.cs:65-73` | Superseded by `CurrencyStatuses` in the same file. Only `ExchangeRateSyncSurfaceTests.cs:39` reads it. |

**Suggested fix.** Delete them. Remove the matching test lines for the two that only tests use.

**Recommendation.** One `refactor` commit. Look at `EndedText` first, in case a live-region announcement was
lost (a possible accessibility regression rather than dead code).

**Risk/notes.** The Dtos members are public, but `Odyssey.Dtos` ships only inside this solution, so removing
them breaks no external consumer.

### DC-2 — Production members that only tests call

**Problem.** These members are referenced only from test projects:

- `NewsFeedKindChoices.ToChoice` (`Odyssey.Dtos/Internet/PodcastEnums.cs:170-178`): 4 call sites, all in
  `Odyssey.Api.Tests/News/*`. A test helper living in the wire-contract assembly.
- `OdsTypeRegistries.ExchangeRateSyncTriggers` (`OdsTypeRegistries.ExchangeRateSync.cs:58`) and
  `OdsTypeRegistries.ContractPartyRoleOptions` (`OdsTypeRegistries.cs:912`): registries that no screen renders.
- `ContactService.ListAllMatching` (`Odyssey.Core/Journal/ContactService.cs:104`): its doc admits "tests keep
  it as a lookup helper, hence internal".
- `TiingoPriceSource.AllowedQueryKeys` (`…/Tiingo/TiingoPriceSource.cs:50`, "The only query keys a request may
  carry"): only tests read it, so the production request builder does **not** enforce it. Its value comes
  from tests comparing the built URL against it. That is acceptable, but the doc implies enforcement.
- `JobCatalogue.IsWorkDriven` / `ReadBaseClaim` (`Odyssey.Core/Jobs/JobCatalogue.cs:65,75`),
  `LocationNaming.IsExactLetterMatch` (`Odyssey.Core/Locations/LocationNaming.cs:97`),
  `MoneyBounds.ExchangeRatePrecision` (`Odyssey.Dtos/MoneyBounds.cs:48`; the entity configuration uses the
  literal `HasPrecision(18, 8)`, see OT-7).

Explicit test seams marked "for tests" (`PendingSaveCount`, `RelativeTimeTicker.Subscribers`,
`BookDialog.UseContext`, `CalendarSeriesTransactions.UseTestPolicy`, `NewsFetchSession.CurrentFence`,
`BackgroundJobToastHost.Toasts`) are deliberate and **not** part of this finding.

**Suggested fixes.** (a) Move the pure test helpers (`ToChoice`, `ListAllMatching`) into the test projects.
(b) Delete the registries no screen renders, with their tests. (c) For the "declaration a test pins" members
(`ExchangeRatePrecision`, `AllowedQueryKeys`), make production use them, for example
`HasPrecision(MoneyBounds.ExchangeRatePrecision, MoneyBounds.ExchangeRateScale)`, so the constant does work.

**Recommendation.** (a) and (b) now; fold (c) into OT-7.

**Risk/notes.** None at runtime. A test that loses its subject must be deleted together with the member.

### DC-3 — Unused CSS rules

**Problem.** A selector scan of all non-vendored client CSS against every `.razor`/`.cs`/`.js`/`.html` file
found the client CSS largely clean (19 hits, most of them generated MapLibre or Blazor classes). These four
families have no markup that uses them:

- `.trm-delta` (+ `.up/.down/.flat`) and `.trm-chart` with its 8 child rules:
  `Odyssey.Client/wwwroot/css/odyssey-components.css:2292-2312`. They look like what is left of an earlier
  term step chart that `trm-seriesplot`/`odc-lc` replaced.
- `.wx-advisories` and `.wx-nopoints`: `Odyssey.Client/wwwroot/css/weather.css:340,344`.

**Suggested fix.** Delete them, or confirm against the design-system artifact first. If the artifact still
ships these as parity CSS, the rule there is "fix the artifact, not the client".

**Recommendation.** Delete them in the next design-system sync PR, so the parity check runs against the change.

**Risk/notes.** A class name could be built from pieces in a way the scan can't see. The scan already excluded
every literal prefix it found (`"trm-"` does not appear as one), hence medium confidence.

### DC-4 — The nine "DS parity — no consumer yet" components (rule-cost suggestion)

**Problem.** `OdsStatTile`, `OdsTimeline`, `OdsTimelineItem`, `OdsFileTypeMultiSelect`,
`OdsBudgetCategoryTypeSelect`, `OdsCustodianChip`, `OdsTabs`, `OdsBadge` and `OdsAccountTypeChip` (~570
lines of `.razor` and `.razor.cs`) have no consumer. This is **deliberate**:
`Odyssey.Client.Tests/SourceConventionTests.cs:188-207` requires the parity marker, and the list of
components pending removal is empty.

**Suggested fix (a rule-cost suggestion, not a defect).** Parity components cost bundle size, compile time
and test time on every build, and they rot silently because no screen uses them. One alternative: keep the
design-system artifact as the only source of an unused component, and build the Blazor version when the first
consumer arrives (the artifact already holds the reference). The other: keep today's rule, but add a
revisit date to the marker.

**Recommendation.** Raise this with the maintainer. Do not delete anything under the current rule.

### DC-5 — Redundant per-class DB isolation in `Odyssey.Api.Tests`; stale `CalendarContext` alias

**Problem.** `OdysseyApiFactory` already gives each factory its own in-memory store
(`Infrastructure/OdysseyApiFactory.cs:42`, registered at `:206-216`). It uses a shared `DatabaseRoot` and
ignores `TransactionIgnoredWarning`. Even so, 14 subclasses of `OdysseyApiFactory`
(`JournalTagsApiTests.cs:209`, `CalendarsApiTests.cs:234`, `JournalEntriesApiTests.cs:1058`, the
Calendar*/Journal*/Task*/RecurrencePatterns files, …) pass a `configureServices` that does
`RemoveAll<DbContextOptions<…>>()` followed by `AddDbContext(UseInMemoryDatabase($"…-{Guid}"))`. This
callback runs **after** the base (`:234`), so these hosts lose both the shared root (which breaks
`sharingStoreWith`) and the transaction-warning suppression. Any of them that reaches an import or
user-delete transaction would throw where the base factory would not. The pattern dates from the
multi-context era. Five files still declare `using CalendarContext = Odyssey.Context.OdysseyContext;`
(for example `CalendarEventsIcsApiTests.cs:5`).

**Suggested fix.** Delete the `Isolate*Context` overrides from the `OdysseyApiFactory` subclasses, and the
alias. Leave alone the factories that derive directly from `WebApplicationFactory<Program>`
(`TwoFactorAuthenticationTests`, `PasswordGateFactory`, `LegalLoginFactory`, …); they need their own
registration.

**Recommendation.** Do it, and run `Odyssey.Api.Tests` to confirm. Isolation stays per factory, so tests
should not cross-pollute.

**Risk/notes.** A test that relied on *not* sharing a store with a `sharingStoreWith` sibling would show up
straight away as a failure.

---

## Duplication

### DU-1 — Module-local tag CRUD written seven times

**Problem.**

| Service | Lines | Controller | Lines |
|---|---|---|---|
| `Core/Journal/JournalTagService.cs` | 201 | `JournalTagsController.cs` | 90 |
| `Core/Journal/JournalTaskTagService.cs` | 201 | `JournalTaskTagsController.cs` | 90 |
| `Core/Journal/PhotoTagService.cs` | 155 | `PhotoTagsController.cs` | 90 |
| `Core/Recipes/RecipeTagService.cs` | 191 | `RecipeTagsController.cs` | 73 |
| `Core/Books/BookTagService.cs` | 178 | `BookTagsController.cs` | 71 |
| `Core/Internet/News/Reading/NewsTagService.cs` | 438 | `NewsTagsController.cs` | 75 |
| `Core/Finance/TransactionTagService.cs` | 302 | `TransactionTagsController.cs` | 116 |

Each one has `ListAsync` (search over Name/Description, Active/Archived/All status, sort by Name or Status,
tie-break on id), `Get`, `Create`, `Update`, `Delete` (409 when the tag is in use), `EnsureNameAvailable`
(case-insensitive across archived and active) and `SaveGuardingDuplicateName` (catches 1062 and explains
it). With entity names normalised, `JournalTagService` and `JournalTaskTagService` differ **only** in the
names, the in-use link table and the noun in two messages. A clone detector with identifiers normalised
matched 60 consecutive 25-line windows between them. The DTOs repeat the same way:
`New*/Update*/Existing*Tag` and `*TagsQueryParams` exist seven times in `Odyssey.Dtos`. The typed client
already models all of this as one shape (`Odyssey.ApiClient/Resources/TagsApiClient.cs`: `TagWrite`,
`ITagsApiClient<TTag>`), and the client pages are thin wrappers over `OdsTagAdmin`. **Only the server is not
generic.**

**Suggested fixes.**
- (a) **A generic base service.** Add a small entity interface in `Odyssey.Context`, for example
  `IModuleTag { Guid Id; string Name; string? Description; DateTime? Archived; string? Icon; string? Color }`,
  and a `TagCrudService<TEntity, TExisting, TNew, TUpdate>` in `Odyssey.Core` (root, not Journal) that takes
  the `DbSet`, an "is in use" predicate and the noun for messages. Each module's service becomes a ~20-line
  subclass that keeps its public type name, so DI, controllers and tests don't change.
- (b) **A generic controller base** `TagsControllerBase<…>` with the five actions. Subclasses keep the route
  and the `[Authorize(Policy = …)]` claims. Attributes on overrides keep per-module OpenAPI names.
- (c) Make the DTOs generic too. **Not recommended:** DTOs must stay `sealed record` and are a wire contract.
  Keep them per module.

**Recommendation.** (a) first, starting with JournalTag/JournalTaskTag/PhotoTag, which are pure CRUD. Then
Recipe and Book. Then News and Transaction, which add behaviour such as smart-tag links and icon/colour
rules. (b) can follow. Expect to remove about 900 lines.

**Risk/notes.** The per-module error messages ("…in use by one or more tasks") are asserted by API tests,
so keep the noun configurable. The database uniqueness (`UniqueJournalAndTaskTagNames`) is per entity and
doesn't change.

### DU-2 — The per-area "limits" stack written three times

**Problem.** Account, Contract and Property each have a four-layer stack for one or two integer settings:

| Layer | Account | Contract | Property | Divergence |
|---|---|---|---|---|
| `Odyssey.Api/SystemSettings/*LimitsLookup.cs` | 58 | 55 | 55 | 6 changed lines Contract↔Property |
| `Odyssey.Api/Controllers/*LimitsController.cs` | 66 | 65 | 62 | names only |
| `Odyssey.ApiClient/Resources/*LimitsApiClient.cs` | 24 | 29 | 26 | names only |
| `Odyssey.Client/Services/*LimitsCache.cs` | 82 | 93 | 93 | 10 changed lines Contract↔Property |

Each area also adds its own registration lines in `Program.cs:422-426` and in the client's DI.

**Suggested fixes.**
- (a) **Generic implementation, same contract.** Keep the three claim-free endpoints, as CLAUDE.md requires
  ("the client either reads the effective value from a claim-free lookup endpoint"). Back them with one
  generic `IntLimitsLookup` and one generic client `LimitsCache<T>` (DU-6).
- (b) **One endpoint.** `GET /api/limits` returning `{ account, contract, property, … }`. That cuts three
  controllers to one, but it is a contract change and also exposes limits from all three areas to whoever
  can call it.

**Recommendation.** (a). It changes no wire contract and removes ~400 lines.

**Risk/notes.** Each lookup has its own cache key on purpose ("sharing an entry would make an unrelated save
evict it", `Program.cs:420`). Keep the key a parameter of the generic lookup.

### DU-3 — Owned sub-resource pairs

**Problem.** These pairs differ only in their owner, measured by `diff` after the owner names were
normalised:

- **Estimates:** `AccountEstimatesController.cs` (127) and `PropertyEstimatesController.cs` (128) differ by 43
  lines, almost all of them summaries and comments. The Property controller's doc comment reads:
  "behaviourally identical to `AccountEstimatesController`". `AccountEstimateService.cs` (190) and
  `PropertyEstimateService.cs` (188) differ by 96 lines. They already share `EstimateEffectiveDating` and
  `IEffectiveDated`.
- **Smart tags:** `ContractSmartTagService.cs` (144) and `PropertySmartTagService.cs` (149) differ by 17 lines.
  `AccountSmartTagService.cs` (123) has the same shape.
- **Events:** `ContractEventService.cs` (352) and `PropertyEventService.cs` (307) differ by 237 lines. The two
  entities already share a TPH base, `OwnedEvent` (docs/architecture/properties.md §"event log"). The client
  sections `ContractEventsSection.razor.cs` and `PropertyEventsSection.razor.cs` differ by 202 lines out of
  ~736. `AddContractEventDialog` and `AddPropertyEventDialog` share blocks too.
- **Contact methods:** `ContactEmailsController.cs` and `ContactPhonesController.cs` (81 lines each) differ
  by 12 lines.

**Suggested fix.** Write owner-generic services over the interfaces that already exist (`IEffectiveDated`,
`OwnedEvent`), and add a small `IOwnerExists` delegate. A generic controller base can then serve each pair,
in the same way as DU-1(b). The events pair keeps its per-owner type matrices (`PropertyEventTypeMatrix`,
ordinal bands): those are data the generic code is given as a parameter.

**Recommendation.** Do the estimates first: the services are near copies and the doc already promises
identical behaviour. Then the smart tags. Do the events last, because their divergence includes real rules
(automatic transition events, disclosure limits).

**Risk/notes.** The events rules in `properties.md` (disjoint ordinals, `CK_Events_*`, no automatic estimate
events) must stay owner-specific. Every rule should be passed in explicitly, not inferred.

### DU-4 — `DbErrors` lives in the Journal namespace

**Problem.** `Odyssey.Core/Journal/DbErrors.cs:4` declares `namespace Odyssey.Core.Journal`, but the helper
is used by 21 files: Books (2), FileStorage (1), Finance (3), Jobs (1), Journal (6), Locations (1), Recipes (3)
and Weather (4). The consequences:

- `Odyssey.Core/Finance/BudgetItemService.cs:4`, `TransactionTagService.cs:3` and
  `ExchangeRateSync/ExchangeRateSyncService.cs:7` import `Odyssey.Core.Journal` **only** for `DbErrors`.
  These are exactly the three entries in the Finance→Journal allow-list that CLAUDE.md says "may only shrink".
- `Odyssey.Core/Finance/Instruments/InstrumentErrors.cs:39-47` copies `IsDuplicateKey` as
  `InstrumentDbErrors`. Its doc says so outright: "A local copy … because the shared helper sits in
  `Odyssey.Core.Journal` and Finance takes no new dependency on Journal."
- 17 more files test `MySqlException` numbers by hand (1062, 1205, 1451, …): for example
  `CalendarLinkService.cs:550`, `CalendarSeriesTransactions.cs:180`, `ContactAvatarService.cs:318` and
  `UserProfileImageService.cs:392` (the last two match `"1062"` against the message text),
  `PodcastAudioDownloadJob.cs:39`, and the News services.

**Suggested fix.** Move `DbErrors` to `Odyssey.Core` (root, next to `DomainException`, which is a
cross-cutting type) or to a new `Odyssey.Core.Persistence`. Delete `InstrumentDbErrors`. Drop the three
`using Odyssey.Core.Journal` lines and empty the allow-list. Then gradually route the hand-written number
checks through named predicates (`IsDuplicateKey(index)`, `IsLockWaitTimeout`, …).

**Recommendation.** Do the move now: it is a namespace change plus deletions. Treat the predicate
consolidation as follow-up hygiene.

**Risk/notes.** None at runtime. The guard test should then be tightened to "allow-list is empty".

### DU-5 — Streaming-download headers copied in five controllers, with drift

**Problem.** The same response-header block (`X-Content-Type-Options: nosniff`, `ContentType`, a
`ContentDispositionHeaderValue` with `SetHttpFileName`, and `X-Odyssey-Export-Rows`) is written by hand in:

- `Odyssey.Api/Controllers/JournalTasksController.cs:192-197`
- `Odyssey.Api/Controllers/JournalEntriesController.cs:234-239`
- `Odyssey.Api/Controllers/ContactVCardController.cs:109-117`
- `Odyssey.Api/Controllers/NewsFeedsController.cs:150-154`
- `Odyssey.Api/Controllers/CalendarIcsExportResponder.cs:32-38`

The copies have drifted: only the calendar one sets `Cache-Control: no-store`, so journal and task `.ics`
exports may be cached by an intermediary. The "body has started, so abort" catch of
`IcsExportSizeExceededException` appears three times (`JournalTasksController.cs:165`,
`JournalEntriesController.cs:243`, `CalendarIcsExportResponder.cs:46`). The header name is a literal in 10
places: the controllers above, `ExportConcurrencyFilter.cs:102`, the two CORS `WithExposedHeaders` calls
(`Program.cs:280,293`) and `Odyssey.ApiClient/IOdysseyApi.cs:296,309`. `CalendarIcsExportResponder`
already declares `ExportRowsHeader`, but nothing else uses it.

**Suggested fix.**
1. Add `public static class ExportHeaders { public const string Rows = "X-Odyssey-Export-Rows"; … }` to
   `Odyssey.Dtos`, so the API and `Odyssey.ApiClient` use one symbol, as CLAUDE.md requires for shared
   declarations. Use it in the CORS exposed-headers list too, and build that list once instead of twice.
2. Generalise `CalendarIcsExportResponder` into `StreamingDownload.ApplyAttachmentHeaders(response,
   fileName, contentType, rowCount)` plus `StreamAsync(…, Func<Stream, Task>)`, which owns the
   abort-on-overrun catch.

**Recommendation.** Do both. Decide on `no-store` once, in the helper. A security reviewer will probably
want it on every export.

**Risk/notes.** The content types differ per export (`text/calendar`, `text/vcard`, OPML), so make them a
parameter.

### DU-6 — Client single-flight caches written six times

**Problem.** `AccountLimitsCache`, `ContractLimitsCache`, `PropertyLimitsCache`, `ImportLimitsCache`,
`UploadLimitsCache` and `MapStylesCache` (all in `Odyssey.Client/Services/`) each implement the same pattern
by hand: `pending ??= LoadAsync(ct)`; clear `pending` when the result was a failure and it is still the same
task; return a fallback with `IsDegraded: true`; `Invalidate()`. `ContractLimitsCache` and
`PropertyLimitsCache` differ by 10 lines.

**Suggested fix.** Write
`SingleFlightCache<TValue>(Func<CancellationToken, Task<TValue?>> load, Func<TValue> fallback)` and have each
cache compose it (or replace the per-area interfaces with `ICachedLookup<TLimits>`). `MapStylesCache` must
keep "no fallback" (`maps.md`: "`MapStylesCache` has no fallback"), so allow `fallback: null`, which then
surfaces the failure.

**Recommendation.** Do it together with DU-2.

**Risk/notes.** The page tests that fake `IContractLimitsCache` and its siblings would need updating if the
interfaces merge. Keeping the interfaces as thin adapters avoids that.

### DU-7 — `OdysseyContext` registration and the MariaDB version pin, three times

**Problem.** `new MariaDbServerVersion(new Version(11, 4))` appears at `Odyssey.Api/DatabaseExtension.cs:13`,
`Odyssey.Worker/WorkerHost.cs:32` and `Odyssey.MigrationService/Program.cs:40`. The same pin is also in
`docker-compose.yml:21` and `Odyssey.IntegrationTests/MariaDbFixture.cs:42`. Each host writes its own
`AddDbContext` with `UseMySql(…, OdysseyDatabaseRetry.Configure)`, and the API and migration service each
write their own in-memory branch. The copies already differ: only the API adds
`NewsQueryCommandInterceptor`, and only the API ignores `TransactionIgnoredWarning` in memory.
*Speculation:* the worker probably never runs `.News()`-tagged queries, so leaving out the interceptor may
be correct. Nothing in the code records whether it was deliberate.

**Suggested fix.** Add `OdysseyDatabase.ServerVersion` and an
`AddOdysseyDbContext(this IServiceCollection, string connectionString, Action<DbContextOptionsBuilder>? extra = null)`
to `Odyssey.Context`, next to `OdysseyDatabaseRetry`. The API passes the interceptor in `extra`, which makes
the difference explicit. A source-lint (or the existing compose parity tests) can tie the compose and
Testcontainers image tags to the constant.

**Recommendation.** Do it. It is small, and it prevents a three-host mismatch when MariaDB is upgraded.

### DU-8 — 21 mirrored enum pairs between Context and Dtos (rule-cost suggestion)

**Problem.** These 21 enum names are declared in both `Odyssey.Context` and `Odyssey.Dtos`: AccountFileType,
AccountType, BudgetCategoryType, CandidateTransactionReviewStatus, ContractEventSource, ContractEventType,
ContractFileType, ContractPartyRole, ContractType, DaysOfWeekFlags, FileAnalysisJobStatus,
FileAnalysisMatchStatus, Interval, MatchMethod, PropertyEventType, PropertyFileType, RecurrenceFrequency,
TaxStatementFileType, TermDirection, TermValueUnit and TransactionFileType. Keeping them in step takes
`EnumMirror`, five `[ModuleInitializer]` Mapster configs (`Core/Finance/MapsterConfig.cs` and
`Core/Journal/{Calendar,Contact,Journal,Photo}MapsterConfig.cs`, whose summaries call the pairs "kept
byte-identical by hand") and `EnumMirrorParityTests`. `EnumMirror.cs` gives the reason as "so the wire
contract and the stored column can each be read without the other project". Yet `Odyssey.Context` already
references `Odyssey.Dtos` (`Odyssey.Context.csproj:10`), 48 Context files import it, and the newer modules
(News, Podcasts, Instruments) put **Dtos enums directly on entities** (for example
`ModelConfiguration/NewsConfiguration.cs`: `NewsFeedKind`, `NewsExtractionMode`). The codebase therefore
uses two conventions at once.

There is a knock-on duplicate. Which intervals are periodic is defined in `Odyssey.Context/Interval.cs:31`
(`IntervalCadence.IsPeriodic`) for the server, **and again** in
`Odyssey.Client/Pages/Finance/TermVisuals.cs:142`, because the client cannot see Context. CLAUDE.md calls
this kind of client copy of a server rule "a defect".

**Suggested fixes.**
- (a) **Minimum:** move `IsPeriodic` onto the Dtos `Interval` in `Odyssey.Dtos`, so both sides use it, and
  make `TermVisuals` delegate to it.
- (b) **Policy:** state in `Odyssey.Context/README.md` that new entities use the Dtos enum directly (the
  News convention). Retire the mirrors one at a time when a module is next touched: delete the Context copy,
  point the entity at the Dtos enum, and delete the Mapster registration.

**Recommendation.** Do (a) now. Propose (b) to the maintainer as a rule change.

**Risk/notes.** Columns stored as strings depend on the member names, which already match (the parity
test). Ordinals are pinned the same way. No migration is needed as long as the names and ordinals are
unchanged, but each step must be checked against the schema fingerprint.

### DU-9 — Literal bounds in the settings catalogue

**Problem.** `Odyssey.Client/Pages/Settings.Catalogue.cs` uses `SystemSettingsBounds.*` 63 times, but 31
numeric `Min:`/`Max:` arguments are still literals whose constant already exists. Examples: `:213`
`Min: 1, Max: 3650` (= `FileAnalysisMaxFutureTransactionDaysMin/Max`, `SystemSettingsBounds.cs:73-74`), `:238`
`Min: 1024, Max: 64000` (`:169-170`), `:245` `Min: 5, Max: 600` (`:172-173`). A reflection test,
`Odyssey.Client.Tests/SettingsBoundsCatalogueTests.cs`, compares the values, so drift is caught. That
leaves a copy plus a test whose only job is to police the copy. Every new setting also repeats its key
string three times (`Key`, `Load`, `Write`).

**Suggested fix.** Replace each literal with its constant. Optionally, add a tiny factory that derives
`Load`/`Write` from one key and a property selector. Keep explicit delegates, not reflection, as the file
asks.

**Recommendation.** Replace the literals (mechanical). Keep the test, since it also covers new rows.

### DU-10 — Three hand-rolled repository-root locators in tests

**Problem.** `TestShared/SourceTree.cs` ("so the source-lints … share one repository-root lookup instead of a
hand-written walk per file") is linked into Client.Tests, MigrationService.Tests and IntegrationTests
(csproj lines 17, 29 and 44). Each of those projects still contains its own walk to `Odyssey.sln`:
`Odyssey.Client.Tests/FeedCardTests.cs:537-545`, `Odyssey.MigrationService.Tests/RepositoryFiles.cs:6-23` and
`Odyssey.IntegrationTests/ParityFingerprint.cs:42-52`.

**Suggested fix.** Replace each with `SourceTree.File(...)` / `SourceTree.Root`, and delete
`RepositoryFiles.Root` (keep `SourceFiles` or move it into `SourceLint`).

**Recommendation.** Do it. Five minutes' work.

### DU-11 — VJOURNAL/VTODO import dialogs

**Problem.** `Pages/Journal/ImportJournalEntriesDialog.razor(.cs)` (431 lines) and
`Pages/Journal/ImportTasksDialog.razor(.cs)` (391 lines) differ by ~180 lines once names are normalised
(131 in code-behind, 53 in markup). `ImportCalendarDialog` and `ContactImportDialog` share the same
result-table and summary markup blocks.

**Suggested fix.** Write an `OdsIcsImportDialog<TResult>` shell with slots for the per-kind options and
result rows. Alternatively, extract just the shared result summary and table into a component.

**Recommendation.** Extract the shared result component first (low risk). Merge the two journal dialogs
only when they next change.

### DU-12 — Rate-limit configuration stated twice and incompletely

**Problem.** The per-user fixed-window policies already share a base (`PerUserFixedWindowRateLimit.cs`).
Their defaults, however, appear twice: in each options class's constructor (for example
`ProfileImageWriteRateLimitOptions() : base(permitLimit: 12, windowSeconds: 300)`) **and** in
`Odyssey.Api/appsettings.json`'s `RateLimiting` section, where the same numbers are repeated. Five policies
bound in code have no appsettings entry: `NewsExtractionAi`, `NewsExtractionStandard`, `NewsSearch`,
`RecipeImportCreate` and `SecretWrite`. Operators reading appsettings therefore see an incomplete list. The
registration is spread over 13 files (~1,200 lines, mostly rationale comments).

**Suggested fix.** Pick one source for the defaults. The C# constructor is the better choice because it is
typed and validated. Remove the duplicated numbers from `appsettings.json`, and document the full list of
keys once (for example in `docs/deployment.md`). Optionally, gather the small registrations into one
`RateLimitingRegistration.cs` table.

**Recommendation.** Remove the duplicates from appsettings, document the keys, and leave the files as they
are.

**Risk/notes.** A deployment that overrides these values through environment variables is unaffected.

---

## Other findings

### OT-1 — `Program.cs` is 972 lines and registers services inline

**Problem.** `Odyssey.Api/Program.cs` has 972 lines, 345 of them comments, and 119 inline
`builder.Services.Add{Scoped,Singleton,…}<…>` calls (for example `:380-470`). Some modules have
`AddXxx()` extension methods (Weather, Instruments, ExchangeRateSync, FileAnalysis, StoredFiles, News,
Recipes) and others don't: Contracts, Journal, Photos and Contacts are listed by hand. `WorkerHost.cs` calls
several of those extensions as static methods
(`Odyssey.Core.Internet.News.NewsServiceCollectionExtensions.AddNewsReader(services)`), which suggests
namespace clashes are steering the call style.

**Suggested fix.** Add one `Add<Module>()` per Core folder (`AddFinance`, `AddJournal`, `AddContracts`, …)
in `Odyssey.Core`, so `Program.cs` reads as a list of modules plus the host-only bindings (lookups, identity,
email). Move the long rationale comments onto the extension methods.

**Recommendation.** Do it gradually, one module per PR, starting with Journal and Contracts.
`ProductionServiceGraph`-style tests in `Odyssey.Worker.Tests` already prove that a host's service graph
resolves.

### OT-2 — Oversized files

**Problem.** 45 production files are over 800 lines. The largest: `Dtos/Journal/WeatherDtos.cs` (1,390, 55
types), `Core/Journal/JournalEntryIcsService.cs` (1,284), `Core/Finance/FileAnalysisService.cs` (1,246),
`Client/Pages/Settings.Catalogue.cs` (1,218), `Client/Pages/Calendar/CalendarEventDialog.razor.cs` (1,200),
`Client/Pages/Finance/FileAnalysisDialog.razor.cs` (1,183), `Core/Weather/WeatherPointService.cs` (1,162),
`Client/Pages/Internet/NewsFeedsPage.razor.cs` (1,160), `Core/Journal/ContactVCardService.Import.cs` (1,135)
and `Core/Finance/ContractService.cs` (1,077).

**Suggested fix.** Split along seams that already exist, as `CalendarIcsService.{Export,Import,ImportApply}`
and `NewsFeedsPage.{BulkActions,DownloadAll,Images}` have done: export vs import, read vs write, and the
dialog's sub-forms as child components. Split `WeatherDtos.cs` by feature (forecast, history, points,
preferences).

**Recommendation.** Don't do it as a big-bang change. Adopt a soft limit, for example "a file over 800 lines
needs a reason in the PR", and split a file when a feature touches it.

### OT-3 — Comment volume, and comments used as a changelog

**Problem.** In production C#, 53,559 lines are comments and 191,551 are code (22 %). 4,275 comments cite
`issue #NNN`. CLAUDE.md asks for "comments used sparingly, self-documenting code preferred". Many comments
record history rather than intent. The worst case is a doc comment that grows with each change:
`Odyssey.Client.Tests/SettingsBoundsCatalogueTests.cs`, whose `<summary>` has become a running count ("68 int
rows since issue #665 …; 67 with …; 65 int rows since issue #606 …; 59 …"). Similar history paragraphs appear
in `SourceConventionTests.cs:180-186` and throughout `Program.cs`.

**Suggested fix.** Set a policy: comments explain *why the code looks like this now*. History lives in git
and in the issue. For the touched-file rule, keep one issue reference per rationale and drop "previously …,
then …" narratives. Assert counts like the one above in code, or delete them.

**Recommendation.** Write the policy into CLAUDE.md, and clean up opportunistically. This is a matter of
judgement: several of these comments carry real security rationale (rate limits, SSRF, the key ring) and
must stay.

### OT-4 — The source-text test tier is large and refactor-hostile

**Problem.** 142 of the 385 `Odyssey.Client.Tests` files (and 181 test files across the Client, Api and Core
suites) read checked-in source. At least 113 assertions match literal code or markup substrings, for
example `Assert.Contains("ProblemsOpen = _problemsOpen", code)` (`PropertyRateGapTests.cs:91`) and
`Assert.Contains("Compose(string processor)", text)` (`FileAnalysisDisclosureSourceTests.cs:120`). A rename or
reformat that keeps behaviour fails these tests, and a behaviour change worded differently passes them.
Many source-lints are valuable: architecture boundaries, the HTML sinks in `maps.md`, the client-copy rule.
The problem is the ones that pin implementation details.

**Suggested fixes.**
1. Put `[Trait("Category", "SourceLint")]` on every test that reads source, so the tier is visible and can
   be filtered.
2. Rewrite tests that pin implementation details as behavioural bUnit tests: render the component and assert
   on the outcome.
3. Move structural rules that hold across the codebase (no `_`-prefixed fields outside Blazor, no
   `using Odyssey.Core.Journal` in Finance, the HTML-sink bans) into a small Roslyn analyzer project. They
   then fail in the IDE with a location, rather than as a test-time string search.
4. *Speculative CI friction:* `ci.yml` runs every fast suite in one `dotnet test fast-tests.slnf` job.
   Running it as a matrix per test project would parallelise it and point to the failing tier sooner.

**Recommendation.** Do 1 now. Apply 2 whenever a source-text test breaks on a refactor. Do 3 for the 3–5
rules with the most text matches.

### OT-5 — Documentation drift

**Problem.**
- The "`Odyssey.Core` layout" table in CLAUDE.md lists no `Ai/`, `Books/` or `Recipes/`, though all three
  folders exist. The "`Odyssey.Dtos` layout" table lists no `Books/` or `Recipes/`.
- `.github/copilot-instructions.md` (275 lines) is a second rules file kept by hand alongside CLAUDE.md. Its
  content matches today (both were last changed in the same commit), but nothing keeps the two in step.
- `docs/test-environment-and-e2e-spec.md:29` still says "Synthetic data: None … `SeedDataAsync()` exists but
  is empty". Later sections mark this as historical, but the summary table at the top reads as current.

**Suggested fix.** Update the two tables. Shrink `copilot-instructions.md` to a pointer to CLAUDE.md, or
generate it from CLAUDE.md, or add a parity test for its key rules. Correct the dataset table row.

**Recommendation.** Do all three (S).

### OT-6 — Namespace and folder placement

**Problem.**
- The Weather and Location DTOs live in `Odyssey.Dtos.Journal` (`WeatherDtos.cs`, `WeatherFeedDtos.cs`,
  `WeatherHistoryDtos.cs`, `LocationDtos.cs`), while Core keeps `Weather/` and `Locations/` as their own
  modules.
- On the client, the contacts screens sit in `Pages/Finance/` (`ContactsCard`, `ContactImportDialog`)
  although contacts belong to the Journal module in Core. Some 20 account and admin pages sit loose in the
  `Pages/` root (`Account*`, `Roles`, `Users`, `Settings.*`, `BackgroundJobs*`), while a `JobRuns/` folder
  exists next to the root `BackgroundJobRuns.razor`.
- 11 routed pages are named `*Card` (`BudgetsCard` routes `/budgets`) while 20 are named `*Page`.
- `Odyssey.Client/Components/` is one flat folder of 250 files.

**Suggested fix.** Move the Weather and Location DTOs into `Odyssey.Dtos.Weather` / `Odyssey.Dtos.Locations`.
Group the client pages into `Account/` and `Admin/`, and the components into a few subfolders (`Forms/`,
`Chips/`, `Maps/`, `Tables/`). Rename `*Card` pages to `*Page` when they are next touched.

**Recommendation.** This is low value compared with its churn. Only do it file by file, alongside feature
work. `MergedProjectNamespaceLayoutTests` must stay green: a new namespace can shadow a root type.

### OT-7 — Consistency nits

- **Positional response records.** 21 DTOs, mostly in the Finance file-analysis area
  (`Odyssey.Dtos/Finance/FileDtos.cs:5-23`, `ExistingFileAnalysisJob.cs:3`, …), use positional
  `sealed record X(...)`, while the convention is `{ get; set; }` with annotations. They are responses only,
  so nothing breaks, but new code copies whatever it sees nearby.
- **Literal precisions.** `Odyssey.Context` writes `HasPrecision(18, 6)`/`(18, 8)` as literals 12 times
  (for example `ModelConfiguration/ExchangeRateConfiguration.cs:13`), although `MoneyBounds.AmountPrecision`,
  `AmountScale` and `ExchangeRatePrecision`/`Scale` exist and Context references Dtos. A test keeps them
  equal. Using the constants is cheaper.
- **Hand-rolled error toasts.** Five `Snackbar.Add($"Unable to …: {result.Error}", Severity.Error)` calls
  bypass `OrToast`/`Toast`: `Pages/Calendar/CalendarPage.razor.cs:731`,
  `Pages/Calendar/CalendarEventDialog.razor.cs:1144`, `Pages/AnalysisLog.razor.cs:46`,
  `Pages/Finance/AccountsCard.razor.cs:340` and `Pages/Finance/ContactsCard.razor.cs:628`. They miss the
  `requireInteraction` handling for WCAG 2.2.1 (issue #517) that the helper offers.
- **Mixed DTO file layout.** One type per file in `Dtos/Journal` (78 files, 234 types), grouped files
  elsewhere (`Dtos/Internet`: 14 files, 93 types). Either works; pick one for new code.

**Recommendation.** Fix the toasts and the precisions (S). Note the other two in the conventions.

---

## Suggested order of work

**Quick wins (an afternoon each, low risk):**
1. DU-4: move `DbErrors` to the root namespace; delete `InstrumentDbErrors`; empty the allow-list.
2. DC-1 + DC-2: delete unused and test-only members (look at `EndedText` first).
3. DU-10 + DC-5: test-infrastructure cleanup (root locators, redundant DB isolation, `CalendarContext` alias).
4. DU-9 + OT-7 (precisions, toasts): replace literals with existing constants.
5. DU-5: `ExportHeaders.Rows` in Dtos, one streaming-download helper, a decision on `no-store`.
6. OT-5: fix the CLAUDE.md tables and the e2e-spec row; decide how `copilot-instructions.md` stays in step.
7. DU-12: remove the duplicate rate-limit defaults from appsettings and document the keys.

**Medium (one PR each):**
8. DU-7: `AddOdysseyDbContext()` and one MariaDB version constant.
9. DU-6 → DU-2: the generic single-flight cache, then the generic limits lookup.
10. DU-8(a): `IsPeriodic` in Dtos; propose the enum-mirror policy (DU-8b) to the maintainer.
11. DU-1: generic tag CRUD, in three waves (Journal/Task/Photo → Recipe/Book → News/Transaction).
12. DU-3: owner-generic estimates, then smart tags; events last.
13. OT-4 step 1: trait the source-text tests; start the analyzer project for the top rules.

**Ongoing / policy:**
14. OT-1: one `Add<Module>()` per PR.
15. OT-2, OT-3, OT-6, DU-11: split, trim and move files when a feature touches them, under a written policy.
16. DC-3, DC-4: settle in the next design-system sync.
