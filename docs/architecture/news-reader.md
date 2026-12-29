# The news reader

Part of the architecture rules split out of the root [`CLAUDE.md`](../../CLAUDE.md). Read this before changing code in this area; the rules here are binding in the same way.

**The news reader fetches untrusted feeds from the worker, and its egress policy is the SSRF control**
(issues #470, #473; specs in `docs/specs/news-reader-*.md`). These rules are easy to get backwards:

- **Every outbound request goes through `NewsEgress`** (`Odyssey.Core/Internet/News/Fetching/`): one DNS answer
  per connection, every address vetted at connect time (wrapped IPv4 forms unwrapped), manual redirects re-checked
  per hop, decompression capped in layers and bytes. A private host is reachable only through the
  `NewsPrivateHostAllowList` setting, gated on `system-settings.security.update`, and only for that feed's own host.
  Never send news traffic through another `HttpClient`.
- **The 100 MiB feed body cap rests on three bounds: move them together.** A body over
  `NewsBodyReader.LargeFeedBodyBytes` (10 MiB) takes a per-process slot held through its ingest; a second one meanwhile is
  a transient skip retried in a minute, not a failure. `NewsFeedParser` bounds one item (`MaxItemLength`), the JSON
  tokens, the distinct names, the namespaces in scope and the markup kept across items (`MaxDerivedLength`), because markup
  costs many times its size once it is objects or written out again. One 100 MiB feed then peaks at about 1.2 GB, and a hostile
  one stays inside the 1.5 GiB heap that the worker's `mem_limit: 2g` gives (both compose files). `NewsFeedParserMemoryTests` holds this.
- **Write feed markup out only through `BoundedXmlText`**, never `XNode.ToString()`: a namespace declared once is repeated on
  every element that uses it. Nothing the parser does per element may scan what earlier elements left behind.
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
- **"Download all episodes" is one conditional bulk update** (`IPodcastAudioRequests.RequestAllForFeedAsync`): the
  single request's transition on every `None`/`Failed` row of the feed outside the cooldown, with an `EXISTS` re-check
  that the feed is still an active, unarchived podcast. It refuses only an already-full quota (`507`); rows past the
  quota are left to the worker to defer. Never loop the one-episode request instead.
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

**A feed may mark its new items consumed on arrival, and an episode's "new" flag is separate from the read flag**:

- **`NewsFeeds.MarkNewItemsRead` is read at claim time** (`NewsClaim.MarkNewItemsRead`) and changes only items the worker
  inserts afterwards: an article is born read (unread counter `+0`), an episode born not new. Turning it on marks
  nothing already stored; "mark all read" / "mark all seen" do that. A `PUT` that omits it keeps the stored value.
- **Podcast articles stay born read.** An episode's consumed signal is `PodcastEpisodes.IsNew`, never
  `NewsArticles.IsRead`, so podcasts never enter the unread index or counters.
- **`IsNew` is set only for an episode published after a valid baseline** (`PodcastIngest`), the same rule as
  auto-download: a first fetch's back catalogue and a type change's episodes arrive seen. The column defaults to
  `false`, so the upgrade marked nothing new.
- **A finished listen and a device save clear it** in the same single update as their stamp; a user clears or sets it
  with `PUT /api/podcast-episodes/{id}/new-state`, and a whole feed with one conditional bulk update,
  `POST /api/news-feeds/{id}/podcast-episodes/mark-seen` (never a loop). Both are `news.update`.

**A feed's uploaded image wins on the feed; an episode's own artwork wins on the episode** (issue #647; the image's
own rules are in [images.md](images.md)). Rules that are easy to get backwards:

- **The order is own artwork → uploaded feed image → show artwork → glyph.** `ExistingNewsFeed.CustomImageVersion` wins
  over `podcast.artworkId` on the feed card; articles carry `feedCustomImageVersion`; an episode's `artworkSource`
  (`EpisodeArtworkSource`) is the single discriminator for its one image slot, resolved by the server. `artworkId` is
  unchanged (own, else show), so no older consumer breaks.
- **An upload hides fetched artwork, never deletes it.** The worker keeps fetching and storing show artwork; removing the
  image brings it back at once.
- **One batched version lookup per page** (`NewsFeedService.CustomImageVersionsAsync`) for the feed, article and episode
  projections — never one per row. `NewsFeedCustomImageQueryCountTests` (integration tier) pins it at one query per list
  at page sizes 1 and 50; InMemory runs no interceptor, so no fast tier can.
- **The client draws all three marks through `NewsFeedMarks`** (issue #648): an upload is `Contain` in a rounded square
  (a logo is never cut), fetched artwork `Cover`; an episode follows `artworkSource`, never `artworkId` alone.
- **These bytes are outside the news and podcast quotas.** They appear only in the store's per-feature usage.

**Full-article extraction reads the article's linked page on request, in the worker, and is a copy beside the feed
text, never a replacement** (issue #605; operator notes in `docs/deployment.md` → *Full-article extraction*):

- **`POST …/extractions/standard` only queues** (`202` + `Location`); `NewsArticleExtractionQueueJob` claims one row per
  tick per process. One row per `(article, method)`: a repeat request while `Queued`/`Running` returns that row; a new
  request after a terminal state re-queues the same row, and the old copy stays readable until a new one replaces it.
- **The page is fetched with `NewsEgressPurpose.Page` and NO grant**: never `ChainOnFeedHost`, never the private-host
  allow-list, a TLS downgrade refused on every hop, the 2 s per-host throttle shared with feeds, and the content type
  checked before the body is read. The page's images use the `Image` purpose with an empty grant list too
  (`NewsImageDownloader`, `Origin = ExtractedPage`).
- **The page HTML is never stored or re-serialised.** `NewsPagePrepass` (linear strip of script, style, comments) and the
  2 MiB parse ceiling run before AngleSharp; the chosen container goes through the feed body's text walk
  (`NewsHtmlText.ToPlainText(IElement, …)`). Only the text (`NewsArticleFileKind.ExtractedText`) and image files are kept.
- **Extracted images are the copy's, not the article's.** `Origin = ExtractedPage` rows carry `NewsArticleExtractionId`
  and a null `Position`; the feed-image reconcile, the article detail's `images` and the list's `imageCount` exclude
  them. Deleting the extraction cascades to its file and image rows; the object store releases the bytes, graced.
- **A copy is never shorter than the feed.** Under 200 characters is `NoContent`, at or below the feed body is
  `ShorterThanFeed`; neither stores anything. A feed revision marks the copy stale (`copyIsStale`), never hides it.
- **A whole feed is queued in one request, never by looping the one-article request**: `POST
  /api/news-feeds/{id}/extractions/{standard|ai}` (`NewsArticleExtractionService.RequestForFeedAsync`) inserts `User`
  rows for the feed's articles with a fetchable link and **no row of that method** — a queued, running or finished
  request (a failure included) is left alone — newest first, at most `NewsLimits.MaxFeedExtractionScan` looked at, up to
  the caller's free places under `MaxQueuedExtractionsPerUser` and, for AI, today's remaining cap after the same gates
  as one article, under one consent. It answers `{ queuedCount, remainingCount }`; the client says to run it again.
  A podcast is a `404`: an episode's page is not an article.
- **`news.extract` and `news.extract-ai` are separate from `news.update`**; every holder also holds `news.read`.
- **AI is allowed in the news reader for on-demand extraction only** (Phase 2). `POST …/extractions/ai` takes
  `{ consent: true, disclosureVersion }` every time — the version from `GET /api/news-ai-extraction/options`, computed
  by `NewsAiExtractionDisclosure` over the processor snapshot plus the news prompt version, so a prompt change asks
  again. Nothing starts AI automatically, and the AI copy carries no images.
- **Its own integration switch and day cap**: `NewsAiExtractionEnabled` (ships off, `503 news-ai-extraction-disabled`)
  and `NewsAiExtractionMaxPerDay`, both read live and uncached. The cap counts today's sends plus AI rows that may still
  send; the send-time increment is atomic (`NewsAiExtractionUsageCounter`: `INSERT IGNORE` + a conditional `UPDATE`),
  counted once even when the transport retries.
- **The worker re-checks everything before it sends, in `NewsAiExtractionStep`**: the requester (`RequesterClaims`,
  now in `Odyssey.Core/Ai/` — a lockout is not a revocation), the uncached snapshot, the base-URL origin and disclosure
  version stamped at enqueue, the credential (read BEFORE the stamp), then the switch, last. The day count, the
  append-only `NewsAiExtractionTransfers` row and `TransferStartedAtUtc` are one transaction; a stamped row is never
  sent again — a lost lease is `interrupted` and its transfer `Interrupted`. A key gone between read and send is
  `NotSent` and refunds the day.
- **The page is untrusted input to the model**: title and text inside one `<article_page>` block, with any literal
  wrapper tag neutralised; the instructions are the last block; `tool_choice` forces the one `store_article` tool and
  only that block is parsed. `max_tokens` is `ai-truncated`; an answer longer than the text sent is `ai-malformed`;
  the tool's title is discarded. The input is cut at a paragraph boundary to `min(100 000, MaxTokens × 3)` characters
  (`InputCapped`). The client is its own named `HttpClient` (no redirects, one retry on 429/503/529, its own breaker),
  never `NewsEgress`; `NewsAiTransmissionCounter`, inside the pipeline, is how `Retried` is observed.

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
