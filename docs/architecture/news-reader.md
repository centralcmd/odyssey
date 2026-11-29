# The news reader

Part of the architecture rules split out of the root [`CLAUDE.md`](../../CLAUDE.md). Read this before changing code in this area; the rules here are binding in the same way.

**The news reader fetches untrusted feeds from the worker, and its egress policy is the SSRF control**
(issues #470, #473; specs in `docs/specs/news-reader-*.md`). Six rules are easy to get backwards:

- **Every outbound request goes through `NewsEgress`** (`Odyssey.Core/Internet/News/Fetching/`): one DNS answer
  per connection, every address vetted at connect time (wrapped IPv4 forms unwrapped), manual redirects re-checked
  per hop, decompression capped in layers and bytes. A private host is reachable only through the
  `NewsPrivateHostAllowList` setting, gated on `system-settings.security.update`, and only for that feed's own host.
  Never send news traffic through another `HttpClient`.
- **The worker shares no network with the API or the client.** It sits on its own database network and the
  `egress` network only, in both compose files; a fetched host must never be able to reach the API's port.
- **The worker needs ICU** (`GlobalizationGuard`, now in `Odyssey.Core/Configuration`, runs in both hosts).
- **`NewsArticles` must be bound on every host with volumes**, the API and the worker alike.
- **The API never writes a worker-owned column.** `NewsFeedFetchStates` is the worker's, behind `FetchFence`; the
  API changes it only through `INewsFetchStateFlags`, and a suggested feed URL is applied only by a user's `PUT`.
- **Feed HTML is reduced to text and never re-serialised**, behind a 256-level and 2 MiB cap per fragment, so no
  feed markup ever reaches the browser.

**A podcast is a news feed with `Kind = Podcast`, and its audio is worker-fetched, quota-reserved and graced**
(issue #556; operator notes in `docs/deployment.md` → *Podcasts*). Rules that are easy to get backwards:

- **Episodes are articles.** `PodcastEpisodes`, `PodcastEpisodeAudio` and `PodcastChapters` are 1:1 or 1:n with
  `NewsArticles`. The article stream and the episode list filter on the `NewsArticles.FeedKind` copy (it is what lets
  them use `IX_NewsArticles_Kind_Sort`), but only through `NewsFeedKindRewrite`: a feed whose type changed is
  *pending* until the purge loop records in `NewsFeedFetchStates.FeedKindRewrittenAtUtc` that it rewrote every article,
  and a reader lets a pending feed's articles through by id. The join to the feed row stays authoritative. A podcast
  feed named in `feedIds` is in the article stream on purpose.
- **Every write to `PodcastEpisodeAudio` rotates `AudioFence`, and the API never touches a `Downloading` row.** The
  API's request, cancel and type-change writes go through `IPodcastAudioRequests` (conditional updates); its one tracked
  write, the user remove of `Stored` audio, is fenced like the worker's saves, so a download claiming the row meanwhile
  turns it into `409 podcast-audio-busy`. Stored audio is
  released only through `PodcastAudioRelease` (graced, never immediate), by the user remove, the type-change cleanup,
  the retention job and the purge.
- **One download per feed and per host across replicas is the generated guard columns' unique indexes**
  (`FeedDownloadGuard`, `HostDownloadGuard`), MariaDB only; the claim's read-side exclusion is the InMemory fallback.
  An indexed generated column over a `CHAR` key needs `RTRIM(…)` or MariaDB refuses it (error 1901).
- **Every reserved byte is returned on every exit path**, in the save that ends the download, and the hourly recount
  rebuilds `AudioReservedBytes` from live leases. The quota counts stored, graced and reserved bytes.
- **Audio goes through `NewsStreamFetch`, never `NewsHttpFetch`**: identity encoding enforced, a 10-hop redirect cap,
  time-bounded rather than buffer-bounded. The chapter-marker reader (`PodcastAudioChapters`) is managed, bounded and
  polls its deadline in every loop; it must never throw out of the job.
- **Last-played is stamped only after one response delivered the whole file to a `news.update` holder**, which is why
  the client nginx streams `…/audio/content` unbuffered. A stamp on a partial transfer would delete audio nobody has.
  In-browser playback reads `…/audio/stream` (#593), which shares the serving path but **never** stamps: playing a file
  to its end is not saving it to a device.
- **Auto-delete counts from the consumed-at time, `PodcastConsumption`** (#593): the later of `LastPlayedAtUtc` (saved
  to a device, proven by a whole transfer) and `LastListenedAtUtc` (an in-browser listen reached the end, a
  trusted-client signal), each only when at or after `StoredAtUtc`. Its query form is a conditional (`CASE`); never
  `GREATEST`, which MariaDB makes `NULL` when either stamp is. The retention job, the summary's `AutoDeleteAtUtc` and the
  auto-download backlog all read it. The listened stamp is trusted because every `news.update` holder also holds
  `podcast-audio.delete` (`AuthorizationPolicyTests` pins that); it is written only while the audio is `Stored`.
- **Two signals, never "played".** *Saved to a device* is `LastPlayedAtUtc`: the episode list's `savedToDevice` filter
  and the podcast block's `SavedEpisodeCount` read it alone (#559). *Listened* is `LastListenedAtUtc`. Never word either
  as "played" in the API or the UI.
- **Playback position is the household's, shared** (#593): `PlaybackPositionSeconds` and `LastListenedAtUtc` have no
  user, last write wins, and a position save inside `PodcastLimits.PlaybackCompletionGuardSeconds` after a finish is a
  deliberate no-op so a late flush cannot undo it.

**A feed's type says who decided it, and the worker decides an undecided one exactly once** (issue #610, frontend
#614). `NewsFeeds.KindSource` is `User` (ordinal 0: every feed older than detection, and any path that forgets to set
it), `Pending`, `Import` (an Odyssey OPML file's `odyssey:kind`) or `Detected`. Rules that are easy to get backwards:

- **The worker writes `NewsFeeds` in one place only**: `NewsFeedKindDecision`, a conditional update of `Kind`,
  `KindSource` and `SettingsVersion` while the feed is `Pending` and not pending deletion. Rotating `SettingsVersion`
  is deliberate — a `PUT` built from a read taken before the decision answers `409 news-feed-changed`. Never add a
  second worker write to `NewsFeeds`, and never make it a tracked save on the relational path.
- **The decision comes before any item is stored**, in `NewsIngestor`, from `NewsFeedKindClassifier` (at least half
  the items carry audio; fewer than three items need every one to). The fetch then ingests under
  `NewsFetchSession.EffectiveKind`; `NewsClaim` stays immutable. Detection and import never set `KindChangedAtUtc`, so
  there is nothing for the kind rewrite to do. A lost race (0 rows) ends the fetch as a transient skip with no item
  stored, because the claim's kind and automation are stale.
- **A `Pending` feed is an article feed with automation off** (`CK_NewsFeeds_PendingKind`). It shows under the Articles
  filter and never on `/podcasts`.
- **`Automatic` is a request value, never stored** (`NewsFeedKindChoice`). On a decided feed it changes nothing; on a
  `Pending` feed an `Article` equal to the displayed kind is an echo and keeps it undecided. Automation is validated
  against the *resulting* kind.
- **`odyssey:kind`, `odyssey:autoDownload` and `odyssey:autoDeleteAfterDays` fail closed**: exact values only, read only
  from a file that declares the Odyssey namespace, automation only for a podcast. Export omits `odyssey:kind` for a
  `Pending` feed so a re-import re-detects it.
