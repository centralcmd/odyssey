# Test suite review — December 2026

**Mode:** Test Coverage Review (whole suite, read-only). **Reviewed at:** `a364498` (2026-12-13).
**Method:** static analysis of every test project plus `TestShared/` and the CI workflows, and a local run of the
six fast suites (`dotnet build Odyssey.sln`, then `dotnet test <project> --no-build`, Debug, 4-core container).
`Odyssey.IntegrationTests`, `Odyssey.E2ETests` and `Odyssey.E2ETests.Api` were **not run** for this review.
Each finding cites a file and line in the live tree. Where a finding rests on a heuristic count or is an
inference, the text says so.

## Summary

- **Size:** 1,120 test source files and about 315,000 lines across 9 test projects plus `TestShared` (21 files).
  Test attributes per project: Client 4,572, Core 3,203, Api 2,852, IntegrationTests 496, ApiClient 346,
  MigrationService 128, E2ETests.Api 57, E2ETests 56, Worker 52.
- **The fast tiers are green and fast.** The fast suites ran **17,490 test cases** (after theory expansion). There
  were **0 failures** and 49 skips, and every skip is legitimate. Wall time was about **7 minutes**: Core 185 s,
  Api 136 s, Client 56 s, MigrationService 27 s, Worker 10 s, ApiClient 3 s.
- **One test class decides how long Core.Tests takes.** `WeatherFeedServiceTests` uses **174 s of Core's 348 s**
  of summed test time, and it runs serially, so it is the whole 3-minute wall time.
- **The browser and API-over-HTTP tiers never run on their own.** `e2e.yml` is `workflow_dispatch` only, and
  `release-please.yml` does not dispatch it. That leaves 113 test attributes with no automatic gate, not even on
  the Release PR.
- **Client tests are coupled to source text.** 143 of 385 `Odyssey.Client.Tests` files read `.razor`/`.cs` source,
  and **78 only read source and never render**. Some pin exact lines of code, so a behaviour-preserving refactor
  turns them red.
- **Tests synchronise on wall-clock time.** There are 48 `Task.Delay`/`Thread.Sleep` sites and 4
  `WaitForTimeoutAsync` sites. At least 9 of them use a fixed sleep as synchronisation. One sleeps even though the
  code under test already takes a `TimeProvider`.
- **Helpers are duplicated.** There are **12 hand-rolled `TimeProvider` fakes**, although 6 test projects already
  reference `Microsoft.Extensions.TimeProvider.Testing`. There are also 25 `HttpMessageHandler` stubs, two diverged
  `TestContextFactory` classes, and 16 E2E classes that each launch their own Playwright browser.
- **Coverage gaps (all verified):**
  - Nothing checks that every controller action carries a claim policy or sits on an explicit claim-free list.
    10 controllers have actions with no policy today.
  - `RecipeImportQueue.ClaimNextAsync` has **no test caller at any tier**.
  - 90 of 449 client components (5,763 lines) are never named by a test, among them the 2FA section.
- **Copy-paste is low.** Only 23 `[Fact]`s fall into structurally identical groups (heuristic), and there are
  1,496 `[Theory]`s. Core, Api and ApiClient tests use **no Moq at all**, so over-mocking is not a problem.

## What's good

- **Tier gating says what ran.**
  - `TestShared/TestTierGate.cs` skips only when a prerequisite is absent and fails when one is present but broken.
  - It throws on an unknown tier name, so a typo in a workflow cannot silently leave a tier unrequired.
  - Every CI job that means to run a tier sets `ODYSSEY_REQUIRE_TIER` (`ci.yml:184`, `e2e.yml:48`, `e2e.yml:57`,
    `perf.yml:56`).
  - `perf.yml:64-65` also fails when the filter matched nothing.
- **CI is built to resist rot.**
  - The fast-test job builds its solution filter from `Odyssey.sln` (`ci.yml:105-112`), so a new test project is
    picked up with no edit.
  - `--blame-hang-timeout 15m` (`ci.yml:118-119`) names the test that hung.
- **Hosts are shared and isolated in the API tier.**
  - `OdysseyApiFactory` (`Odyssey.Api.Tests/Infrastructure/OdysseyApiFactory.cs:26-31`) documents a
    one-host-per-class pattern, and **137 classes** derive from `SharedApiHostTests<>`.
  - Each host has its own data-protection key ring and file volume, so CI and laptops behave the same.
  - With 4,190 tests, Api.Tests still finishes in 136 s.
- **The MariaDB tier is well designed.**
  - One container serves the whole tier, and migrated-schema templates are copied per database
    (`MariaDbFixture.cs:92-139`).
  - Four collections run in parallel, and only the shared-database collection shares state
    (`MariaDbFixture.cs:270-306`).
  - `DatabaseNameUniquenessTests` keeps private database names private.
- **Negative tests carry positive controls.** For example:
  - `AccountTransactionsRouteRemovedTests.cs:25` proves the 404 is specific to the removed route.
  - `PropertyNetWorthTests.cs:265` (`Included_ThePoisonedContextFires_SoTheNegativeTestIsNotVacuous`) proves the
    poison context would fire.
- **Real collaborators over mocks.**
  - Core and Api tests use real services on EF InMemory with 0 `new Mock<`.
  - Client tests mock only the API-client boundary (252 mocks in 97 files).
- **Shared corpora instead of copies.** `TestShared/HexColorNegativeCorpus.cs`, `CalendarZoneGoldenCases.cs` and
  `MapOriginVectors.json` are linked into every layer that needs them.
- **Theories are used well.** 1,496 `[Theory]`s, and only 11 small groups of copy-pasted `[Fact]`s (next section).

## What's bad (ranked by impact)

### 1. The E2E and E2E-API tiers have no automatic trigger (high)

- `.github/workflows/e2e.yml:6-7` triggers only on `workflow_dispatch`.
- `release-please.yml:61-62` dispatches `ci.yml` and `perf.yml` on the Release PR, but not `e2e.yml`.
- So the 56 Playwright and 57 API-over-HTTP test attributes run only when someone remembers to start them.
- These are the only tests that check real sign-in, `RoleClaimSeeder`-reconciled claims and the NGINX/Compose
  wiring (`Odyssey.E2ETests.Api/AuthorizationMatrixTests.cs:9-14`).
- `ODYSSEY_REQUIRE_TIER=e2e` protects a run that happens. Nothing makes a run happen.

**Fix:** add `gh workflow run e2e.yml --ref "$release_branch"` next to `release-please.yml:62`, so the Release PR
gets an `e2e` status. Optionally add a nightly `schedule:` trigger.

### 2. Client tests coupled to source text (high, maintainability)

- 143 of 385 `Odyssey.Client.Tests` files read source through `ClientSource`, `SourceTree` or `File.ReadAllText`.
  78 of them never render a component.
- Many are legitimate cross-cutting lints that CLAUDE.md asks for, such as "a client-side copy of a server rule is
  a defect" (`UploadCapSourceTests`, `SourceConventionTests`).
- Others pin implementation lines. Example: `DashboardAllocationCurrencyTests.cs:127-140` asserts the literal
  statement `pick.CurrencyCode = DashboardFigures.KeptCurrency(code, _currencyOptions, _mainCurrencyCode);` (line 138),
  plus `SavePageState();` and `await LoadAllocationAsync(pick);` inside a method sliced out by text markers.
- Renaming a field, reordering arguments or extracting a method breaks that test while behaviour stays correct.
  A real regression written differently passes it.
- Across the project there are 2,769 `Assert.Contains/DoesNotContain("literal", …)` calls. This count also
  includes markup assertions, so it is an upper bound, not a count of source pins.

**Fix:**
- Triage the 78 source-only files into two groups.
  - **Keep:** cross-cutting lints that enforce a CLAUDE.md rule.
  - **Convert:** per-component pins. Rewrite each as a bUnit test that renders the component, acts, and checks
    the outcome. For `DashboardAllocationCurrencyTests`, pick a currency, then assert the `IPageStateService` mock
    received the saved state and the allocation reload ran.
- Ban new "slice method body by marker, assert code text" tests in review.

### 3. Fixed sleeps as synchronisation (high, flakiness)

There are 48 `Task.Delay`/`Thread.Sleep` sites. Many are legitimate: never-completing fakes
(`Task.Delay(Timeout.Infinite, ct)`) and retry back-off in `E2ESignIn.cs:64,74`. The ones below use a fixed sleep to
wait for something to happen:

| Site | Problem |
|---|---|
| `Odyssey.Core.Tests/TransactionServiceTests.cs:587,602` | Sleeps 20 ms so `StatusChangedAt` moves, then asserts `>` (line 616). `TransactionService` already takes a `TimeProvider` (`Odyssey.Core/Finance/TransactionService.cs:18`). Inject a `FakeTimeProvider` and `Advance()`. |
| `Odyssey.Core.Tests/LocationSearchTests.cs:415,435` | Assumes 5 concurrent searches reach the gate within 100 ms (or 50 ms). Under CI load a late caller makes a second provider call and `Assert.Single` fails. Wait on a counter of callers that have entered instead. |
| `Odyssey.Api.Tests/News/NewsOpmlApiTests.cs:472,497` | Assumes the held uploads took their permits within 300 ms. If they have not, the probe request is not refused and the test fails. |
| `Odyssey.Client.Tests/WeatherDayHoursTests.cs:363,377,505` | 200–300 ms sleeps for "the continuation runs on the renderer". `WaitForAssertion` or `InvokeAsync` would make this deterministic. |
| `Odyssey.Client.Tests/PageStateServiceTests.cs:87` | `SettleAsync()` waits `Debounce * 6` (360 ms) of real time, 5 call sites. `PageStateService` takes a debounce `TimeSpan` but no `TimeProvider` (`Odyssey.Client/Services/PageStateService.cs:30,47`). |
| `Odyssey.E2ETests/LocationMapRenderTests.cs:357,400,438,487` | `page.WaitForTimeoutAsync(400–800)` before reading `data-zoom`. Use `Expect(locator).ToHaveAttributeAsync` or `WaitForFunctionAsync` instead. |

There are also 777 `DateTime.UtcNow`/`Now` reads in tests. Most only build relative inputs.

- `Odyssey.Api.Tests/WeatherApiTests.cs:692,820,1277,1524,2060` take "today" from the wall clock while the host has
  its own clock.
- *Speculative:* a run that crosses UTC midnight could give one off-by-one day.

### 4. One class bounds the Core.Tests wall time (medium, speed)

`WeatherFeedServiceTests` takes 174.3 s of the 348 s summed test time. Its slowest tests:

| Test | Time |
|---|---|
| `A_tick_sends_at_most_thirty_feed_requests` | 30.3 s |
| `Sun_and_moon_fetched_forward_read_back_per_day` | 27.5 s |
| `A_forward_alert_fetch_stores_the_response_and_waits_out_the_interval` | 16.0 s |

- The class already uses fake time (`h.Time.Advance`). The cost is in setup or the job itself. *Not profiled:* it
  is probably the number of rows the job writes to EF InMemory per tick.
- The class runs serially, and the whole assembly finished at 2:59. **Speeding it up, or splitting it into 3–4
  classes so they parallelise, would cut Core.Tests from about 3 minutes to under 1.**
- The next-slowest class takes only 10.6 s (`TiingoPriceSourceTests`).

### 5. Duplicated test helpers (medium, maintainability)

- **`TimeProvider` fakes: 12 hand-rolled copies.** For example `EmailSendThrottleTests.cs:187`,
  `WeatherDayHoursTests.cs:47`, `LocationServiceTests.cs:351`, `ExchangeRateSyncTests.cs:1716`,
  `InstrumentPriceSyncTests.cs:570`, `PropertySmartTagServiceTests.cs:15`, `PropertyFileServiceTests.cs:27`,
  `ContractSmartTagServiceTests.cs:22`, `ContactServiceTests.cs:518`, `TiingoPriceSourceTests.cs:60`,
  `WeatherTestHarness.cs:50` and `Odyssey.Worker.Tests/ManualClock.cs:4`.
  - `Microsoft.Extensions.TimeProvider.Testing` (`Directory.Packages.props:72`) is already referenced by Api,
    Client, Core, Integration, MigrationService and Worker tests, and many files use its `FakeTimeProvider`.
  - One of the copies is even *named* `FakeTimeProvider` (`EmailSendThrottleTests.cs:187`), so it shadows the
    library type.
- **Two `TestContextFactory` classes have drifted apart.**
  - `Odyssey.Api.Tests/Infrastructure/TestContextFactory.cs:7-33` lacks the `TransactionIgnoredWarning` ignore that
    `Odyssey.Core.Tests/TestContextFactory.cs` has.
  - It has exactly one caller (`TransactionTagControllerTests.cs:17,37`), and its `CreateJournal()` is unused.
- **HTTP stubs:** 25 `HttpMessageHandler`/`DelegatingHandler` subclasses across 6 projects. Names repeat
  (`StubHandler` ×2, `ThrowingHandler` ×2, `TokenHandler` ×2), although `TestShared/Http/RecordingHttpHandler` is
  linked into 5 projects.
- **Playwright:** 16 E2E classes call `Playwright.CreateAsync()` themselves, and 3 keep the browser in `static`
  fields (`PhotoThumbnailRenderTests.cs:23-26`, `ContactAvatarRenderTests.cs:37-40`,
  `LocationMapRenderTests.cs:32-34`). `StackFixture` already launches Chromium for its probe
  (`StackFixture.cs:213-214`) and could own one browser for the collection.

### 6. Change-detector "magic count" tests (medium, maintainability)

- `AuthorizationPolicyTests.cs:85-87` asserts `Assert.Equal(144, DeclaredClaims().Count())`. Its doc comment
  (lines ~65-84) has turned into a changelog of every claim addition.
- The same shape appears in:
  - `SystemSettingsBoundsTests.cs:107` (71)
  - `SystemSettingsBoundsTests.cs:130` (104)
  - `SystemSettingsRegistryTests.cs:320` (36)
  - `PropertyAuthorizationApiTests.cs:48` (14)
- Each of them fails on every legitimate addition and says nothing about *what* changed.
- The real invariants are already asserted structurally: `Every_declared_permission_claim_is_granted_by_AllClaims`
  (`:41`) and `Every_role_claim_is_a_declared_permission_claim` (`:51`).

### 7. Per-test host construction persists in Api.Tests (low–medium, speed)

- There are 258 `new …Factory(` sites in 97 files, against the documented "prefer one host per test class"
  (`OdysseyApiFactory.cs:26-31`). The biggest is `LocationsApiTests.cs` with 12, then `DisableRevokesSessionsTests.cs`
  with 7.
- Some genuinely need their own configuration. The rest are migration candidates.
- Api.Tests is already 136 s, so this is a cost and memory issue, not a correctness one.

### 8. Static mutable test state (low)

- `Odyssey.Api.Tests/SystemSettingKindTests.cs:53-54` keeps `static Captured`/`CapturedDecimal`, written by one
  theory row and read by a lambda. It is safe only because xUnit runs a class's tests serially.
- `Odyssey.Api.Tests/News/NewsOpmlApiTests.cs:653` has a `static int Sends` that is never reset. It is asserted
  `== 0` at line 383, so it is cumulative across tests. It is correct today only because every test expects 0.
- Make both instance state on the fixture or test.

### 9. Oversized files and naming drift (low)

- 25 test files exceed 970 lines. The largest are:

  | File | Lines |
  |---|---|
  | `Odyssey.Api.Tests/WeatherApiTests.cs` | 2,217 |
  | `Odyssey.Core.Tests/FileAnalysisServiceTests.cs` | 1,882 |
  | `Odyssey.Core.Tests/ExchangeRateSyncTests.cs` | 1,855 |
  | `Odyssey.Api.Tests/LocationUnificationApiTests.cs` | 1,841 |
  | `Odyssey.IntegrationTests/RelationalIntegrationTests.cs` | 1,693 |

- The `partial` split already used in `WeatherPointsUiTests.*.cs` is the model to follow.
- Method naming is about two-thirds `Sentence_case_words` and one-third `Method_Condition_Result`. This is a
  heuristic over all public methods, helpers included. Pick one for new files and don't churn existing ones.

### 10. Weak or indirect assertions (low)

- A heuristic found 49 test bodies with no visible assertion. Most are legitimate "does not throw" tests, such as
  `OdsSortableListTests.cs:286`, `QuickCreateServiceTests.cs:435` and `DemoTermSeedTests.cs:35` (the service
  throws on drift), or tests that assert through helpers.
- One worth tightening: `ImportNewsFeedsDialogTests.cs:259` only waits for the result heading. Its sibling at line
  252 uses `Verify(..., Times.Never)`. The positive case should `Verify(n => n.ImportOpmlAsync(It.Is<ApiUpload>(u
  => u.FileName == name), …), Times.Once)`.

## Candidates for removal or consolidation

| Candidate | Action | Why it is safe |
|---|---|---|
| `Odyssey.Api.Tests/Infrastructure/TestContextFactory.cs` | Delete. Move its one caller (`TransactionTagControllerTests`) onto Core's factory, or rewrite it as two HTTP tests on the shared host. | One caller (grep). `CreateJournal()` has zero callers. It has already diverged from the Core copy. |
| `AuthorizationPolicyTests.Permission_claim_vocabulary_has_the_expected_size` (`:85-87`), and the counts at `SystemSettingsBoundsTests.cs:107,130` and `SystemSettingsRegistryTests.cs:320` | Replace each with a sorted, committed snapshot of the values (a diff shows *which* claim or setting changed), or delete it. | Structural invariants (`:41`, `:51`) already cover membership. The only extra signal is "a constant disappeared", which a snapshot keeps. |
| `AuthorizationPolicyTests.No_role_holds_a_retired_weather_claim_value` (`:273`) plus `RetiredWeatherClaimLintTests.cs` | Merge into one *RetiredClaimValues* (proposed) list, checked once against `PermissionClaims` and once against the client/docs text. | Its first two assertions follow from `Every_role_claim_is_a_declared_permission_claim` (`:51`) plus its own third assertion. The text scan keeps the unique part. |
| `AccountTransactionsRouteRemovedTests.cs` and `AccountTermRoutesRemovedTests.cs` | Merge into one *RemovedRoutesTests* (proposed) theory. **Do not delete.** | Cheap, and they guard a security property: the removed route bypassed `transactions.read`/`contacts.read` (`AccountTransactionsRouteRemovedTests.cs:11-14`). |
| Per-feature permission classes in `Odyssey.E2ETests.Api` (`ContractTermPermissionTests`, `ContractEventPermissionTests`, `PropertyEventPermissionTests`, …) | *Consider:* make each a row in `AuthorizationMatrixTests`, and assert per-feature gates in Api.Tests using the real role sets (`RolePermissions.<Role>Claims`, already used by 13 Api.Tests files). | Their stated reason (`ContractTermPermissionTests.cs:16-22`) is that "the role actually holds the claim". `RolePermissions` plus `RoleClaimSeeder_reconciles_against_RoleClaimMap_and_nothing_else` (`AuthorizationPolicyTests.cs:871`) prove that in-process, and `AuthorizationMatrixTests` proves the login path once. Low urgency, because the tier rarely runs (finding 1). |
| Source-only client tests that pin code lines (subset of the 78) | Convert to bUnit behaviour tests (finding 2). | Behaviour coverage replaces them. **Keep** the cross-cutting lints that CLAUDE.md mandates. |
| **Keep:** `ContactMutationLockRetiredTests.cs` | No change. | CLAUDE.md names it explicitly, and its failure mode is reintroduction by merge (`:18-23`). |
| **Keep:** `CalendarImportRemovedTileContrastTests.cs` | No change. | Despite its name it is not a retired-feature guard. It checks the contrast of the import result's "removed" tile (`:7-11`). |
| **Keep:** the lookup-service tests | No change. | CLAUDE.md: EF InMemory enforces no FKs, so the lookups are the only enforcement the fast tiers see. |
| **Keep:** `OpenApiParityTests.RegenerateInventory` and `SchemaFingerprintParityTests.Regenerate_the_committed_fingerprint_when_asked` | No change. | Opt-in regeneration hooks that always show as skipped. Removing them removes the documented regeneration path. |

## Coverage gaps

1. **No sweep pins which actions may skip a claim policy.**
   - The fallback policy only requires authentication (`Odyssey.Api/Program.cs:253-254`). So an action with no
     `[Authorize(Policy = …)]` is open to every signed-in user, Guest included.
   - Today these controllers have actions with no policy, by design: `AccountLimits`, `AccountSecurity`, `Auth`,
     `ContractLimits`, `FileAnalysisDisclosure`, `ImportLimits`, `Legal` (2 of 7 actions), `Profile`,
     `PropertyLimits` and `UploadLimits`.
   - The sweeps in `AuthorizationPolicyTests` cover only specific families (tag-icon records `:644`, link-by-id
     attach `:998`, files POST `:1025`).
   - **Add:** a reflective test over every controller action. Each action must carry a claim policy at class or
     method level, or appear on a named allow-list of claim-free endpoints.
2. **Queue claims under concurrency on MariaDB.**
   - `FileAnalysisQueueRelationalTests.cs:41` (`Two_replicas_claiming_at_once_each_get_a_different_job`) proves the
     file-analysis claim.
   - `RecipeImportQueue.ClaimNextAsync` (`Odyssey.Core/Recipes/Import/RecipeImportQueue.cs:25`) has **zero callers in
     any test project**.
   - `NewsArticleExtractionQueue.ClaimNextAsync` is tested only on EF InMemory (`NewsArticleExtractionQueueTests.cs:14-26`).
   - The worker runs on every replica, so add the two-replica test for both queues.
3. **`RecipeImportQueueJob` orchestration** (`RecipeImportQueueJob.cs:20-49`: heartbeat → sweep → claim → run → burst
   record) is named by no test.
   - Its parts are tested: `RecipeImportTests` covers `RecipeImportRunner` and `SweepAsync`.
   - The job's sequencing and empty-queue `CloseBurstAsync` path are not. Compare `NewsArticleExtractionQueueJob`,
     which has a runner test.
4. **Client components with no test naming them:** 90 of 449 `.razor` files (5,763 lines). The notable ones:
   - `Pages/AccountTwoFactorSection.razor` (308 lines): enable, disable and recovery codes. The API side is tested in
     `TwoFactorAuthenticationTests`, the UI not at all.
   - `Pages/LegalDocuments.razor` (256 lines): only `NavModelTests` and a phone-width E2E reference it.
   - `Pages/Finance/BudgetItemsSection.razor` (192 lines) and `Components/OdsTaskBoard.razor` (183 lines).
   - *Caveat:* some may be rendered indirectly through a parent page's bUnit test. "Not named" means no direct test,
     not no execution.
5. **The two weather purgers.**
   - `Program.cs:552-559` wires `TrackedWeatherHistoryPurger` for InMemory and Testing, and
     `RelationalWeatherHistoryPurger` everywhere else.
   - Each is tested in its own tier (`WeatherFeedServiceTests.cs:676-680`; `WeatherHistoryWindowsRelationalTests.cs:185,218`).
   - Nothing proves the two delete the same rows. Add an integration theory that runs both purgers against identical
     seeded data on MariaDB and compares the remaining row counts per table.
6. **Typed API client.** Of 206 distinct `Task<ApiResult…>`/`ApiFile` method names in `Odyssey.ApiClient`, 75 are not
   referenced in `Odyssey.ApiClient.Tests` and 31 are referenced by no test at all. Examples: `DeleteCalendarAsync`,
   `ExportManyAsync`, `ListAuditAsync` and `ListRolesAsync`. *Approximate*, because method names repeat across
   clients. Each is usually a thin route wrapper, so a table-driven test asserting method plus route per call would
   close it cheaply (the `ScopedWriteRouteTests` style).
7. **E2E runs:** see finding 1. Real login, claim reconciliation and Compose wiring have no automatic gate.

## Suggestions / prioritised action plan

| Priority | Item | Effort | Benefit |
|---|---|---|---|
| P1 | Dispatch `e2e.yml` from `release-please.yml` on the Release PR (plus an optional nightly schedule) | S | Real-login, role-claim and Compose regressions gate releases instead of depending on memory |
| P1 | Add the "every action has a claim policy or is on the claim-free allow-list" reflective test | S | Closes a silent Guest-access hole for any future action |
| P1 | Replace the fixed sleeps in `TransactionServiceTests`, `LocationSearchTests`, `NewsOpmlApiTests`, `WeatherDayHoursTests` and `PageStateServiceTests` with `FakeTimeProvider` or explicit signals; give `PageStateService` a `TimeProvider` | M | Removes the likeliest CI flakes |
| P1 | Profile and split or slim `WeatherFeedServiceTests` | S–M | Core.Tests from about 185 s to about 60 s (it is the critical path) |
| P2 | Two-replica MariaDB claim tests for `RecipeImportQueue` and `NewsArticleExtractionQueue`; a `RecipeImportQueueJob` sequencing test | M | Multi-replica worker correctness |
| P2 | Triage the 78 source-only client test files; convert code-pinning ones to bUnit behaviour tests | L | Tests survive refactors and catch real regressions |
| P2 | Replace the 12 hand-rolled `TimeProvider` fakes with `Microsoft.Extensions.TimeProvider.Testing.FakeTimeProvider` | S | Less code, and no shadowing `FakeTimeProvider` type |
| P2 | Replace the magic-count tests with committed sorted snapshots | S | Failures say *what* changed, and the claim-count changelog comment goes away |
| P2 | bUnit tests for `AccountTwoFactorSection`, `LegalDocuments`, `BudgetItemsSection` | M | Covers security- and compliance-relevant UI |
| P3 | Delete `Odyssey.Api.Tests/Infrastructure/TestContextFactory.cs`; merge the removed-route and retired-claim guards | S | Less duplicated scaffolding |
| P3 | A shared Playwright browser in `StackFixture`; swap `WaitForTimeoutAsync` for `Expect` assertions | M | Faster, steadier browser tier |
| P3 | Weather purger parity theory; table-driven route tests for unreferenced `ApiClient` methods | M | Closes the tier-split and thin-wrapper gaps |
| P3 | Move per-test `new …Factory(` sites onto `SharedApiHostTests` where configuration allows (start with `LocationsApiTests`) | M | Lower Api.Tests time and memory |
| P3 | Fix the static counters in `SystemSettingKindTests` and `NewsOpmlApiTests`; tighten `ImportNewsFeedsDialogTests.cs:259` | S | Removes latent order dependence and a weak assertion |
