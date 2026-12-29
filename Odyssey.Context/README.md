# Odyssey.Context

`OdysseyContext` is the single application-domain `DbContext`. It owns:

- **Finance** — accounts, transactions, budgets, tags, contracts,
  tax statements, the Files store (`FileMetadata`, whose bytes live on the object store) and the file-analysis tables, plus the
  `Currencies` reference table (164 ISO-4217 rows seeded from `HasData` in
  `ModelConfiguration/CurrencyConfiguration.cs`, so the initial migration carries them and nothing needs
  to seed them at runtime).
- **Journal** — entries, tasks, their tags and attachments.
- **Photos** — the photo library, its tags, people and albums, and its thumbnails: the rendition rows, the
  job queue, the bucket counter, the breaker incidents and the worker heartbeats (issue #362). All five are
  derived data.
- **Calendars** — calendars, events, recurrence patterns and their exclusions (issue #519: an event's occurrence key,
  override flag and zone; a series' zone, version and keying date), and the four link tables that attach files and
  library photos to a standalone event or a series (issue #521: every key `CASCADE`, each pair unique, no attribution
  column; `Down()` of `CalendarEventAttachments` drops the links, never the files or photos).
- **Recipes** — recipes, their ingredients and steps, the photo, file and tag links, and recipe tags (issue #525:
  every link `CASCADE`s from the recipe; a file link also from its `FileMetadata`, a photo link from its photo).
- **Contacts** — the Contact aggregate (people and organisations) with its person/organisation
  details and address/email/phone children.
- **Identity and auth** — the ASP.NET Identity schema plus `UserProfile`, `UserPreference`,
  `SystemSetting`, the encrypted `SystemSettingSecret` store and the three legal-acceptance tables.
- **Everything else** — locations and weather points (with their MET feeds since issue #696: `WeatherFeedSchedules`
  and `WeatherAlertArchiveMonths` cascade with the point; `WeatherAlerts`, `WeatherAstronomyDays` and
  `WeatherAirQualitySteps` are `RESTRICT` and go through the batched purger; `WeatherAlertReferences` cascade with
  their alert), exchange rates and their sync, instruments and
  their prices, the news reader, the shared background-job run log and the file object store. The
  per-area rules are in [`docs/architecture/`](../docs/architecture/).

## Where the model is configured

Each entity's fluent configuration is one `IEntityTypeConfiguration<T>` under `ModelConfiguration/`,
picked up by `ApplyConfigurationsFromAssembly` (issue #287). A few key sets stay in `OdysseyContext`
itself because each spans many entities and is reviewed as a set: `ConfigureCurrencyReferences`,
`ConfigureCrossModuleForeignKeys`, `ConfigureLocationReferences` and `ConfigureUserAttribution`. A key belonging to one of those sets
goes there, not into the entity's own file.

## Enums: a new entity uses the `Odyssey.Dtos` enum

`Odyssey.Context` references `Odyssey.Dtos`, so an entity can hold a Dtos enum directly, as the newer modules
(news, podcasts, instruments) do. **That is the rule for new code** (issue #718, DU-8). The 16 older pairs declared
in both projects (`AccountType`, `ContractType`, `Interval`, …) are mapped by `EnumMirror` and five Mapster configs,
and kept equal by `EnumMirrorParityTests`, whose list of them **may only shrink**: a new pair fails it.

Retire a pair when its module is next touched: point the entity at the Dtos enum, delete the Context copy and its
Mapster registration, and drop it from the list. A string-stored column depends on the member names and an int
column on the ordinals; both already match, so no migration is needed, but check each step against the schema
fingerprint. A rule over such an enum (like `IntervalCadence.IsPeriodic`) is declared once, on the Dtos enum, so the
client can use it too.

## Why one context

This project is the former `Odyssey.Finance.Context`, `Odyssey.Journal.Context` and
`Odyssey.Application.Context` merged. The reason is referential integrity, not tidiness. EF cannot
declare a relationship whose principal lives in a different model, so every reference across a context
boundary was a bare key — validated by a lookup service on write and swept by a guard on delete, with
nothing stopping a write path that forgot to call either. One context makes them declarable, and
`OdysseyContext.ConfigureCrossModuleForeignKeys` declares them, and is the list. In outline: an optional
finance reference to a `Contact` (counterparty, custodian, issuer, homeowners' association, analysis
match) is `SET NULL`; `ContractParty.ContactId` is `CASCADE`; the journal attachment tables cascade with
their `FileMetadata`; and `Contact.AvatarFileId` and `FileMetadata.IssuedBy` are `SET NULL`.

They are declared as relationships with **no navigation properties** (`HasOne<Contact>().WithMany()`),
so the modules stay one-directional in the source — a finance entity still has no `Contact` to
`Include`, and the Mapster projections are unchanged — while the database gets the real constraint.

### A contact's image detaches; it does not restrict, and the reverse is not a key

`Contact.AvatarFileId` (issue #86) is the one image a contact carries, a `FileMetadata` row in the
Files store's `ContactAvatars` area. Its `SET NULL` is declared **explicitly**, because EF's default for an optional relationship is
`ClientSetNull` — which emits `RESTRICT`, under which deleting an avatar's file from the Files page
would be a raw constraint violation rather than the graceful detach that leaves the contact rendering
its type glyph.

The index is **unique** (nullable, so MariaDB permits many `NULL`s): a file is the avatar of at most
one contact, which is what makes "deleting the contact deletes its avatar file" safe rather than a way
to destroy a file another row still points at. A concurrent double-write that trips it is a `409`.

The opposite direction — contact deleted → image deleted — is **not expressible as a foreign key at
all**, since the key runs the other way. It is application code inside the contact-delete transaction,
and it shares one release rule with the two other paths that let go of an avatar file (the explicit
`DELETE`, and the replace half of an upload). That rule refuses to delete a file whose content type is
not a permitted contact image: a mis-pointed reference is detached and logged, never destroyed.

### One contract party role blocks a contact delete, with no key behind it

A contact named as a **`Beneficiary`** party on a contract cannot be deleted: a beneficiary designation
vanishing silently on contact deletion would lose it without trace. The `ContractParty → Contact` key
stays `CASCADE`, because the seventeen other roles should keep cascading and converting it to
`RESTRICT` would block them too — so `IContactReferenceGuard` is the **only** enforcement, not a
friendlier face on a constraint. There are no `RESTRICT` keys to `Contact` anywhere in the model.

That is why the rule has to reach `IsReferencedByRestrictedLinkAsync` (the defence-in-depth probe for a
direct, non-HTTP caller) and not just the blocker query the `409` payload reads, and why
`ClearAndCascadeReferencesAsync` must **exclude** that role: otherwise the cascade and the staged
detach hit one row inside one `SaveChangesAsync` and EF raises `DbUpdateConcurrencyException` on the
ordinary success path.

A refusal alone is not an acceptable answer for a natural person exercising erasure, so
`DELETE /api/contacts/{id}?detachBlockingLinks=true` removes every blocking link row and the contact
**in one transaction**. It composes `contacts.delete` with `contracts.update` rather than adding a
claim, and the presence determination and the destruction read one snapshot inside that transaction
(CWE-367).

There is **no advisory lock** on any of these paths. `IContactMutationLock` was a mutex with no
counterparty once the write path it serialized against was gone, and a source-lint keeps it retired.

The lookup services (`IContactLookup`, `IFileLookup`, `IPhotoLookup`, `IContactReferenceGuard`) are
**kept**, and are not redundant:

- they build the read-path projections the DTOs need without an `Include`;
- they turn a violation into a `400`/`409` with an explanation, which a raw FK error cannot;
- the EF InMemory provider enforces no foreign keys at all, so they are the only implementation the
  fast test tiers (`Odyssey.Core.Tests`, `Odyssey.Api.Tests`) ever see. The constraints themselves are
  covered by `Odyssey.IntegrationTests` against real MariaDB.

### User attribution foreign keys

Columns across the model name the user who created, updated, applied, attached, uploaded, requested or
reviewed a row. The set grows with most features, so it is not restated here:
`OdysseyContext.ConfigureUserAttribution` declares every one, and
`Odyssey.IntegrationTests/UserAttributionForeignKeyTests` holds the allow-list the database is checked
against.

They were bare strings while identity lived in its own context, so deleting a user left every one of
them naming an account that no longer existed, and no transaction could span the two contexts to fix
it. Every one is now a real FK with **`SET NULL`**, and that direction is the design decision:

- these rows are **shared** data — a household's photos, journal and attachments — so they must
  survive the departure of whoever touched them;
- `RESTRICT` would make anyone who has ever created something permanently undeletable;
- `CASCADE` would destroy the shared record because one contributor left.

Nulling drops the name and keeps the record, which is what the read path already expects:
`IUserDisplayNameResolver` takes a nullable id and answers `"Unknown user"`. The columns are declared
without navigations, like the cross-module keys, and un-annotated for length so EF takes 255 from
`AspNetUsers.Id` — a mismatched width is refused outright by MariaDB (errno 150).

`LicenseAcceptances.UserId` and `TermsOfServiceAcceptances.UserId` are the **deliberate exception** and
carry no foreign key: they are compliance records that must outlive the account, so `users.delete`
pseudonymizes them in the same transaction rather than cascading them away (see
`UserAdministrationService.DeleteAsync` and `Legal/LicenseDocumentProvider.cs`, which lives here so the
API and the demo seeder hash the shipped `LICENSE` identically). `UserProfile` and `UserPreference` go
the other way — both `CASCADE`, which is why preferences live here rather than in a context of their
own.

`Odyssey.IntegrationTests/UserAttributionForeignKeyTests` pins all of this at the database; EF InMemory
enforces no foreign keys, so the fast tiers never exercise it.

### Currency foreign keys

A currency is reference data, so a column recording a value in one is a navigation-less **`RESTRICT`**
key to `Currencies.CurrencyCode`: neither destroying a ledger nor blanking its unit is an acceptable side
effect of removing a currency. Most are declared in `OdysseyContext.ConfigureCurrencyReferences`; the
exchange-rate pair and `Instruments.CurrencyCode` sit in their own entity configurations.
`Odyssey.IntegrationTests/CurrencyForeignKeyTests` enumerates the set. `ExchangeRateSyncCurrency.CurrencyCode`
is the one **`CASCADE`** key — sync configuration for a removed currency means nothing, and a currency with
exchange rates is already undeletable. Only the exchange-rate pair existed before issue #241, so a currency could be deleted out from under
the records kept in it, leaving accounts that could not be edited and budgets and statements that
refused updates. `AddCurrencyForeignKeys` added the rest, first **restoring** any code already orphaned
that way as an active `Restored currency XYZ (review)` row — the one data write, which changes no
referencing row. Adding each key rebuilds its table (`ALGORITHM=COPY`, writes blocked meanwhile); the
upgrade note is in [`docs/upgrade-notes.md`](../docs/upgrade-notes.md#currencies-in-use-can-no-longer-be-deleted-issue-241).

`CurrencyService.CountDeleteBlockers` is the explaining pre-check: one clause per key, counts only, a
`409`. A new currency column needs its key **and** its clause. `FileAnalysisCandidateTransactions.Currency`
is the deliberate exception — unvetted extraction output, checked against `Currencies` on import rather
than keyed.

### Permission claims are not seeded here

`AspNetRoleClaims` rows are reconciled at runtime by `RoleClaimSeeder` in `Odyssey.MigrationService`,
not seeded by `HasData`. Adding or removing a claim is an edit to `PermissionClaims` and
`RolePermissions` and needs **no migration**.

They used to be a `HasData` seed, and that is worth knowing only so it is not reintroduced:
`IdentityRoleClaim.Id` is an int identity, so the seed assigned ids positionally from a counter running
across all four role lists. Appending a claim anywhere but the very end shifted the id of every claim
after it, which scaffolded a migration full of `UpdateData` operations renumbering unchanged rows. The
workaround was to hand-write a raw-SQL migration per addition at fresh explicit ids and strip the
renumbering out of the scaffold — which left the model snapshot and every real database deliberately
disagreeing on claim ids. Reconciling on `(RoleId, ClaimType, ClaimValue)` and letting the database
assign ids removes the problem instead of managing it.

**Roles** are still seeded by `HasData`: their ids are fixed GUIDs, so they have none of this trouble.
So is `SystemSetting`, whose `Key` is a natural primary key — a plain `HasData` insert, with a null
`UpdatedBy` meaning no administrator has ever taken ownership of the row, which is what the settings
page's provenance line reads. `SystemSettingSecret` carries no seed at all: an absent row means *not configured*, which
is a secret's correct initial state.

Issue #8 added four such rows — `EmailSmtpHost`, `EmailSmtpPort`, `EmailUseStartTls` and
`EmailClientBaseUrl` — in the *AddEmailTransportSettings* migration (folded into the v0.51.0 baseline), seeded with `587` and `true` for
the two typed keys and the **empty string** for the two string ones. The empty values are the real
ones, not placeholders awaiting an adoption step: there is no path from configuration or the
environment into this store, so a fresh deployment starts with mail switched off until an
administrator sets a relay at `/settings`. A compile-time `InsertData` cannot see an operator's
environment variable in any case, and would silently overwrite their value with the shipped default if
it tried. `DemoDataSeeder` sets `EmailClientBaseUrl` for the Development and Testing stacks only, and
skips a row whose `UpdatedBy` is non-null — ownership, never a value comparison, which cannot tell
"never touched" from "deliberately set back to the default".

### File storage (issue #346)

| Reference | On delete |
|---|---|
| `StoredObject.VolumeId` → `FileStorageVolume` | `RESTRICT` — a volume holding objects cannot be removed |
| `FileStorageOrphanSighting.VolumeId` → `FileStorageVolume` | `CASCADE` — bookkeeping about the volume |
| any consumer's `StoredObjectId` → `StoredObject` (the photo original and thumbnails, the three `FileMetadata` areas, news article files, …) | `RESTRICT`, always — a consumer releases through `IObjectStore.StageRelease`. `FileStorageMaintenanceTests` (`Odyssey.Core.Tests`) reflects over the model and fails on a key that breaks this |
| `PhotoThumbnail.PhotoId`, `PhotoThumbnailJobEntry.PhotoId` → `Photo` | `CASCADE` — derived data dies with its photo; the files are released by the service, or swept as unreferenced |

`StoredObjects.State` is a concurrency token and is guarded by four CHECKs; `(VolumeId, RelativePath)` is
unique under the database's case- and accent-insensitive collation, on purpose. `FileStorageMaintenanceLeases`
holds exactly one row (`CK_FileStorageMaintenanceLeases_Singleton`), seeded by `HasData`.
`FileStorageWorkerVerdicts` holds one row per worker process whose storage check is failing (a check name only,
never a path), keyed by an id the process draws at start, so replicas never overwrite each other's verdict; a
row not refreshed within 30 minutes is ignored and swept. Volume rows are never
seeded: the API's startup verifier writes them. `StoredObjects.RelativePath` and the sightings carry users' file
names, so neither is logged or exported.

### One database

Because this is one model with keys throughout, its halves **cannot be pointed at different
databases**. There is one connection string, `OdysseyConnection`.

Many invariants are `CHECK` constraints declared on the model (`ToTable(t => t.HasCheckConstraint(…))`
in the entity configurations), so a migration reproduces each one; the configurations are the list.
The two that contain the shared `Events` table are described below.

### The shared `Events` table

`ContractEvent` and `PropertyEvent` are the two TPH branches of the abstract `OwnedEvent` and share one
table, `Events` (renamed from `ContractEvents`; its key column from `ContractEventId` to `EventId`). The
`OwnerKind` discriminator is `0` for a contract row and `1` for a property row. This is a **deliberate
exception** to "a new owner gets its own table" — see issue #209 §3.2 and CLAUDE.md — contained by:

| Control | Closes |
|---|---|
| `CK_Events_ExactlyOneOwner` | a row naming both owners, neither, or not the one its discriminator says |
| `CK_Events_TypeMatchesOwner` | a `Type` from the other owner's range: contract `0`–`99`, property `100`–`199`. Its explicit `Type IS NOT NULL` is load-bearing — TPH maps a column declared on derived types as NULLable, and a CHECK whose predicate is UNKNOWN passes |
| discriminator-filtered `DbSet`s plus owner-scoped service queries | one owner's log leaking into the other's |

The physical `Type` column keeps the contract branch's `DEFAULT 8`. EF requires every property sharing a
column to declare the same default, so `PropertyEvent.Type` restates it with a sentinel of `0` — no
`PropertyEventType` member equals either, so EF always sends a real property type, and a property row
that ever fell back to `8` is refused by the range CHECK rather than stored as a contract `Other`.

## Database Migrations

Prerequisites:

```bash
dotnet tool install --global dotnet-ef
```

Create a new migration — replace `<MigrationName>` with a real name:

```bash
dotnet ef migrations add <MigrationName> --project "./Odyssey.Context/" --startup-project "./Odyssey.Api/Odyssey.Api.csproj" --context OdysseyContext
```

Apply migrations:

```bash
dotnet ef database update --project "./Odyssey.Context/" --startup-project "./Odyssey.Api/Odyssey.Api.csproj" --context OdysseyContext
```

Scaffolding resolves the provider through `Odyssey.Api` and there is no `IDesignTimeDbContextFactory`,
so `UseInMemoryDatabase` must be false, the environment must not be `Testing`, and
`ConnectionStrings__OdysseyConnection` must be set — otherwise the context binds to the InMemory
provider and the generated migration is unusable.

In normal operation nobody runs `database update` by hand: `Odyssey.MigrationService` migrates the
context on start, and the API waits for it to exit successfully.

**No ad-hoc squash; only a guarded rebaseline.** A production database with real data has existed since
`v0.35.0`, so every schema change is an additive migration, except a rebaseline done by the procedure in
[`docs/migration-rebaseline.md`](../docs/migration-rebaseline.md). The baseline keeps the id of the newest
migration it replaces, so existing databases cross it with no manual SQL; `MigrationBaseline.Current` and the
committed `Migrations/Baseline/<id>.fingerprint.txt` describe it. A
migration interrupted on MariaDB leaves its DDL behind with no history row; `MigrationRunner` detects
that and names the repair, described in [`docs/migration-history-drift.md`](../docs/migration-history-drift.md).
