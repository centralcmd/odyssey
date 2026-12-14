# Locations and weather points

Part of the architecture rules split out of the root [`CLAUDE.md`](../../CLAUDE.md). Read this before changing code in this area; the rules here are binding in the same way.

**Every place and address in the app is a `Location`** (issue #380). Events, series and entries link one
by id beside an optional detail string; a contact `Address` is a link row; `RealEstateDetails.LocationId`
is the property's address. Every key to `Locations` is `RESTRICT`. Six rules are easy to get backwards:

- **One write path: `LocationResolver` (`Odyssey.Core/Locations/`).** By id, `locations.read` is needed
  only when the link *changes* (re-sending the stored id needs no claim), a *new* link to an archived
  place is a `422`, and a contact or property link needs `Line1`/`City`/`CountryCode`. By fields,
  `locations.create` is checked *before* the lookup so a match and a miss look the same. Saves go through
  `resolver.SaveChangesAsync`, which re-reads on a `1062` on `AddressKey` and maps a `1452` to `422`.
  A geocode sent on the fields path (`latitude`/`longitude`/`timeZoneId`/`source`/`sourceReference` on
  `NewAddress` and `RealEstateDetailsDto`, `LocationGeocode`) **never overwrites an existing place**: it
  applies only to a place that path creates, while a match on `AddressKey` (a forwarder's survivor
  included), a `locationId`, a kept link and an in-place edit all ignore it. It is write-only — no read
  echoes it.
- **`AddressKey` is the identity, computed by `LocationAddressKey` (in `Odyssey.Dtos`, shared with the
  client), never by the database.** Case and whitespace fold; letters never do (`Å` ≠ `A`). A merged-away
  place keeps its key and forwards through `MergedIntoLocationId` (one hop), so find-or-create lands on
  the survivor.
- **`applyTo: AllUses` is the one path where a contact or property write edits a `Location`.** It needs
  `locations.update` and `expectedOtherUses`, recounted under `FOR UPDATE` inside one transaction with
  the record (`LocationTransactions`); a property writes its four fields only. It recomposes a `Name`
  or `AddressText` only when it equals the old auto-composition, and never touches coordinates. A
  case/whitespace-only change is promoted to it whatever `applyTo` says.
- **`LocationReferenceGuard` is the one definition of "used"**: the five tables plus a forwarder. Weather
  is not a use (issues #387, #665): a place picks its nearest weather point at read time and stores no link,
  and the preference and the household default name a weather point. Delete, merge, `?referenced=`, `usage` and
  `otherUses` all read it; a sixth referencing table extends it. Counts of a kind the caller cannot read
  are `null`, never `0`, and there is deliberately no total.
- **Merge and delete decide inside their own transaction**, first statement `FOR UPDATE` (both rows in
  ascending id order for a merge). The merge's per-class claim is the `DomainForbiddenException` shape,
  with a generic body; the delete `409` is generic too.
- **`locations.read` is pinned to exactly Admin, Owner, User and Guest**, `calendar.read` and
  `journal.read` each imply it, and every contact/property editor holds all three location write claims
  and all four record read claims (`AuthorizationPolicyTests`). Widening `locations.read` widens who
  reads every address. Logs carry ids and counts only — never a name, address or detail.

**Weather is kept per weather POINT, and a place uses its NEAREST point** (issues #387, #665). `WeatherPoint` is a
named position with its own versioned sites, schedule and data; every weather table is keyed on `WeatherPointId`,
except two instance-wide ones: `WeatherProviderPauses` (the shared Frost pause) and `WeatherCapGates` (the cap-check
row locks).
Nothing links a place to a point: `Locations` has no weather column. Rules that are easy to get backwards:

- **One matcher, `NearestWeatherPoint` (`Odyssey.Core/Weather/`).** Every read that turns a place into a point — the
  location reads, the event and entry reads (single and batch) and a point's `nearby-locations` — goes through it.
  It ranks on whole **metres**, breaks a tie on the id's lowercase `"D"` string (ordinal), and compares the cutoff
  against the displayed whole kilometres, so the number a user sees and the cutoff agree. The cutoff is the setting
  `WeatherNearestMaxDistanceKm` (default 50), read through `IWeatherSettingsLookup`; the client never copies it.
- **Per data kind.** A forecast match needs `ForecastEnabled`; a history match needs `HistoryEnabled` **or** a stored
  measured day (`ObservedFetchedAtUtc IS NOT NULL` — a forecast-only day row does not count). A point being purged
  matches nothing. Which kind a record needs is decided in the **place's** zone (`KindForInstant`, `KindForLastDate`),
  never a point's: the point is what is being chosen.
- **No fallback for a place with coordinates.** No point within the cutoff is `NoNearbyPoint` with `placeMatch:
  NoneWithinRange`, never the preference or the household default. Only an item with no place, or a place without
  coordinates (`NoCoordinates`), falls through to the preference, then the household default. An explicit
  `weatherPointId` still wins over everything.
- **Every read that carries a match is `private, no-store`**: it changes whenever any point is added, moved or
  switched, so nothing may cache it.
- **`WeatherPoints.CurrentSiteVersion` has no foreign key** — the site depends on the point, so a key back
  would be a cycle. The point service writes both in one save. `SettingsVersion` is the Admin's concurrency
  token (rotated by create, `PUT` and purge start only); the fetch fence stays on `WeatherPointSchedule.Version`.
- **Runs, observations and days reference the point with `RESTRICT`** (delete goes through the batched purger);
  sites, schedule and stations cascade; `WeatherForecastSteps` has no key to the point at all.
- **Distances are whole kilometres** (`WeatherDistance`), computed at read time, never stored.
- **The station catalogue, `WeatherObservationStations`, has no key in or out** (issue #657): public MET metadata
  keyed on the Frost id, shared by every point, never touched by a purge or delete. Every read tolerates a missing
  or placeholder row (`FetchedAtUtc` null). It has two writers: `WeatherStationCatalogue`, on its own context outside
  the fetch fence (so a discarded fenced save keeps it, and its failure never blocks that save), and the fill step,
  once per tick after the point passes, which never touches a schedule and backs off on its own. Only ids passing
  `WeatherRules.IsStationId` are stored or sent to Frost.
- **A converted point kept its location's GUID.** Nothing may resolve a bare id across `Locations` and
  `WeatherPoints`.

**A point also carries four MET feeds: alerts, sun, moon and air quality** (issue #696). Each has its own switch on
`WeatherPoint`, its own `WeatherFeedSchedule` row (PK point + `Kind`) and its own tables. Rules that are easy to get
backwards:

- **The switches are independent of `ForecastEnabled` and `IsTracked`.** `WeatherFeedQueue` decides which points a
  feed serves: switch on, not purging, at most `WeatherMaxTrackedPoints` per feed by `EnabledAt` then id. Turning one on
  beyond the cap is a `422` naming the switch field. A `PUT` with a feed switch `null` keeps the stored value.
- **Each feed schedule is its own fence.** A feed fetch claims `WeatherFeedSchedule.Version`, never the forecast's.
  A switch change rotates that feed's fence; a move, a window edit or a history switch rotates all four; a move also
  resets expiry, both backoffs, the air-quality run cursor and `AreaName`. Purge checks the feed leases too and
  rotates them in its first step.
- **Feed rows are owned per site, like history.** An astronomy half shows only when its `*SiteVersion` owns the date
  (`SiteForDate`); an air-quality hour only when its `SiteVersion` owns the instant (`SiteForInstant`). Alerts are the
  exception: a read keeps one row per `ProviderAlertId` (newest `LastSeenUtc`) across sites, and only *active* and
  *upcoming* require the current site.
- **Superseded, active and upcoming are derived at read time, never stored** (`WeatherAlertRules`). Superseded means
  another alert of the point references it (`WeatherAlertReference`, from the CAP `<references>` lookup). Until that
  lookup resolves, identical (`Event`, `AwarenessType`, `Area`, start, end) alerts collapse to the highest
  `ProviderAlertId`.
- **Alerts, astronomy days and air-quality steps reference the point with `RESTRICT`**; the feed schedules and archive
  months cascade. The full purge deletes alerts (references first) in batches of 1 000, astronomy and air quality in
  batches of 10 000; a history-only purge leaves every feed table alone.
- **Backfill spends a daily per-feed budget** (`WeatherFeedBackfillDailyLimit`), counted when the request is claimed.
  Air quality's run backfill ignores `HistoryEnabled`; the others need it.
- **Every MET payload is untrusted input**: ids, URLs (`met.no`/`yr.no` only for `moreInfoUrl`, the fixed CAP path for
  `capUrl`) and text are checked or cleaned before they are stored, and CAP XML is read with DTDs prohibited.

- **The client shows feed times in the point's zone, never the viewer's** (issue #699). Alert, sun and moon times
  arrive with the point's offset and are printed as they are; air-quality steps are UTC and go through the point's
  `timeZoneId`. A feed's `422` maps to its switch only through the closed allow-list in `WeatherPointFeedSwitch`; any
  other key is shown as the dialog's problem alert and never echoed. The card's warnings banner is not a live region:
  a warning present on load is content, not an event.

**`GET /api/weather/history` folds every measured day into Day, Week, Month or Year periods** (issue #710), or
answers air quality hour by hour (`Hour`). It is
`WeatherHistoryReadService` plus the pure `WeatherHistoryFold`; the 22 measures and their rules are declared once in
`WeatherHistoryMeasures` (`Odyssey.Dtos`). Rules that are easy to get backwards:

- **Exactly one value query per store** (observed days, astronomy days, air-quality hours), streamed. Nothing is
  allocated in proportion to the requested span, and the range is **deliberately uncapped**: `0001-01-01…9999-12-31`
  equals the stored range. The response therefore grows with stored retention (worst case a few MB at `Day`); air
  quality is the largest store and is not pruned. Revisit both before multi-tenant use.
- **Which day a value belongs to:** observed and astronomy rows by their `LocalDate`; an air-quality hour by its
  owning site's local date. Ownership is the per-site rule of the daily reads (`SiteForDate` for astronomy halves,
  `SiteForInstant` for hours), so a superseded site's rows never count.
- **History stops at the point's own today:** astronomy rows only up to point-local today, air-quality hours only up to
  now — later rows are a forecast. The picker's `historyFrom`/`historyThrough` follow the same rule per point.
- **Weeks are ISO (Monday–Sunday)**, periods are clamped at the calendar's ends, and `partial` is true only when the
  range cuts a period — never for the still-running current one.
- **Day then period:** observed values keep their stored day rule (mean, max, min, sum); a period takes the mean of
  means, max of maxes, min of mins and sum of sums. Air quality's day is its highest hourly AQI and its mean hourly
  concentration; a period is the mean of its days. Rounding happens once, at the period, away from zero.
- **Clock times are unwrapped minutes from local midnight** (a sunset after midnight is > 1 440), so a mean never folds
  across midnight. Moonrise and moonset are `Day`-only (`null` otherwise); a long mean of moon illumination trends to
  ~50 %, which is correct, not a bug.
- **`Hour` merges the two stores that hold hours**, measured hours (`WeatherObservationHours`) and air quality (issue
  #724): one query each, each owned stored hour up to now its own period (`start` = `end` = its local date), unfolded,
  merged by UTC instant and stamped with `at` — its local start **with the offset**, so the two 02:00 hours of a
  daylight-saving fall-back stay apart. The daily observed and astronomy stores are not queried. The measured hours are
  held as a slim 24-byte list; the air-quality hours stream, and the HTTP body streams too
  (`WeatherHistoryStreamResponse`, server-only, `periods` first): everything that can be a problem response runs before
  the first byte. `minTempC`/`maxTempC` are null at `Hour` (one temperature per hour); `history.hourlyStations` (no
  station id) is present at `Hour` only. One `Hour` read in flight per user (`WeatherRateLimiting.HistoryPolicy`, fail
  closed on the `resolution` value). It is as uncapped as the rest (§7.9).
- **`airQualityBasis` is always `Forecast`:** MET serves air quality as a model forecast, never a measurement.

**Hourly measured weather is a per-point opt-in** (issue #724): `HourlyHistoryEnabled`, in effect only with
`HistoryEnabled` and no purge. Rules that are easy to get backwards:

- **One Frost request per call, still.** The hourly step (`WeatherHourlyFetchService`) runs in the observation pass only
  when the daily step sent nothing for the point; the scheduler's due query offers a point when either step is due.
- **One shared, persisted Frost pause** (`WeatherFrostPause`): a `429` on any Frost call — daily fetch, daily lookup,
  catalogue fill, hourly — pauses all of them for `Retry-After` clamped to 24 h (15 min without one), never shortened.
- **Every hourly request is claimed against a per-point UTC-day budget** (`WeatherHourlyDailyRequestLimit`, kept across
  a purge, a move and a switch). Points beyond `WeatherMaxTrackedPoints` (by `HourlyHistoryEnabledAt`, then id) are not
  served; switching one on beyond it is a `422` keyed `hourlyHistoryEnabled`, counted under the `WeatherCapGates` row
  lock with a locking read (the snapshot predates the lock). A held gate is a `503` with `Retry-After: 2`.
- **The hourly station is matched per group in two calls** and prefers the daily station. A daily station change
  deletes the group's hourly match and, when it had a station, the current site's hourly coverage. A move resets the
  match and the progress; an empty match is retried after 7 days.
- **Coverage never covers the newest 7 complete local days**: they are re-checked every 6 h. Older windows backfill
  newest-first in chunks that halve on an oversized answer (no backoff, ceiling remembered) and double on success;
  an oversized single day is covered empty, so the backfill always ends.
- **Hours are stored only for the site that owns the instant**, merged per group: a null never overwrites, a value
  overwrites only from the row's own station or after the group changed station. Purge deletes them in batches of
  10 000; a history-only purge also removes the match and coverage by hand (the point stays, so nothing cascades).
- **A point read says `hasObservedHours`**: whether any measured hour is stored, whatever the switches say now (one
  query per page). The client counts hourly history as in effect only with `historyEnabled`, `hourlyHistoryEnabled`
  and no purge, and maps the `422` keyed `hourlyHistoryEnabled` to the switch and the `503` `cap-gate-busy` to the
  dialog's problem alert.
