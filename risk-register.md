# OlliBot quality risks

Reviewed against `c1f42f9` on 26 December 2026. This register covers conditional risks where the current evidence falls short of an actionable defect. Likelihood reflects a single bot process with the checked-in schedules. All entries are open.

## QR-01 — Overlapping ranking updates can overwrite each other

- **Location** — `OlliBot.Bot/Modules/EmoteRanking/EmoteRankingSlashCommands.cs:23–57,81–87`, `EmoteRankingUpdateJob.cs:7–24`, `EmoteRankingClearJob.cs:8–24`, `OlliBot.Infrastructure/Repositories/EmoteCountRepository.cs:67–117`.
- **Description and evidence** — The keyed lease covers manual scans only. Quartz serializes runs of each job key separately. Updates load state, scan over the network and later replace totals and cursors. A clear can finish during that gap.
- **Trigger and impact** — A manual scan overlaps a scheduled scan or a clear for the same guild. A late save can restore cleared counts or overwrite a newer cursor.
- **Likelihood** — Low in the base schedule. The development schedule starts both ranking jobs at 23:00.
- **Confidence** — High in the overlap path, medium in the resulting state.
- **Deferral and revisit** — The production jobs start 30 minutes apart and no overlap was observed. Revisit on a reset that fails to persist, scan times near the scheduling gap or frequent manual scans.
- **Status** — Open.

## QR-02 — Concurrent subscription requests can create duplicate rows

- **Location** — `OlliBot.Application/HumbleBundle/AddHumbleBundleSubscriber/AddHumbleBundleSubscriberHandler.cs:21–27`, `OlliBot.Infrastructure/Repositories/HumbleBundleRepository.cs:44–55`, `OlliBot.Infrastructure/Data/Migrations/20260808194721_CreateHumbleBundleTables.cs:30–45`.
- **Description and evidence** — The existence query and insert are separate. The migration constrains only the generated primary key.
- **Trigger and impact** — Two interaction scopes check the same subscriber and category before either commits. Both can insert, causing duplicate notifications.
- **Likelihood** — Low for an individual ephemeral subscription manager.
- **Confidence** — High in the database behavior, medium in occurrence.
- **Deferral and revisit** — Sequential submissions are guarded and there is no evidence of duplicate rows. Revisit if duplicate alerts appear or multiple administrators commonly manage one channel.
- **Status** — Open.

## QR-03 — Incomplete guild cache can look like a deleted channel

- **Location** — `OlliBot.Bot/Services/DiscordSubscriberValidater.cs:8–17`, `OlliBot.Application/HumbleBundle/CheckForHumbleBundleUpdates/CheckForHumbleBundleUpdatesHandler.cs:53–76`, `OlliBot.Bot/DependencyInjection.cs:86–99,135–145`.
- **Description and evidence** — Staleness depends on the current socket cache. Discord.Net 3.20.1 documents that some guilds can still be unsynced at Ready. The scheduler starts independently of cache readiness.
- **Trigger and impact** — A new bundle arrives while a guild is unavailable and absent from the cache. Its valid channel subscriptions could be deleted.
- **Likelihood** — Low given the two daily scans and the new-bundle condition.
- **Confidence** — Medium. Cache contents depend on the outage and reconnect sequence.
- **Deferral and revisit** — No live outage was reproduced. Revisit on unexplained channel subscription loss around restarts or guild availability events.
- **Status** — Open.

## QR-04 — A scan can outlast the service stop window

- **Location** — `OlliBot.Bot/DependencyInjection.cs:96–99`, `OlliBot.Infrastructure/HumbleBundle/HumbleBundleScanner.cs:13–60,80–120,323–342`, `installer/Service.ps1:11–17`, `installer/OlliBot.iss:34–45`.
- **Description and evidence** — Quartz waits for jobs. The scanner accepts cancellation tokens but does not observe them while waiting for pages or semaphore slots. The installer waits 60 seconds for service stop.
- **Trigger and impact** — An upgrade during slow navigation or several locator timeouts can delay shutdown or prevent installation. A later installation failure after a successful stop can leave the service stopped.
- **Likelihood** — Low with twice-daily scans and occasional upgrades.
- **Confidence** — Medium. Host and service-manager timeouts also affect the outcome.
- **Deferral and revisit** — There is no measured stop time or failed upgrade in this review. Revisit on stop timeouts, interrupted upgrades or regularly long scans.
- **Status** — Open.

## QR-05 — Ranking cost grows with retained history

- **Location** — `OlliBot.Bot/Services/EmoteCountScanner.cs:20–104`, `OlliBot.Infrastructure/Repositories/EmoteCountRepository.cs:10–22`, `OlliBot.Bot/appsettings.json:12–19`.
- **Description and evidence** — A clear removes all cursors. The next scan reads history in batches of 100 and checks every active emote against each message and its reactions.
- **Trigger and impact** — A large or long-lived guild runs a full rescan. API calls and CPU time grow with history and emote count. Results can arrive late.
- **Likelihood** — Low at small scale, increasing with history size.
- **Confidence** — High in the work performed, low in its current cost.
- **Deferral and revisit** — No production message volume or timing data is available. Revisit when full scans regularly exceed the scheduling gap or encounter rate limits.
- **Status** — Open.

## QR-06 — Bundle parsing depends on the storefront layout and currency

- **Location** — `OlliBot.Infrastructure/HumbleBundle/HumbleBundleScanner.cs:144–219,265–290`, `OlliBot.Bot/Modules/HumbleBundle/HumbleBundleEmbedBuilder.cs:109–142`.
- **Description and evidence** — Price extraction accepts a pound sign and decimal digits, falling back to zero. Tier selection assumes a radio button even if the locator count is zero. The image URL always gets a site prefix.
- **Trigger and impact** — A different locale, single-tier layout without controls, absolute image URL or changed countdown format can give a misleading price, broken image or skipped detail page.
- **Likelihood** — Medium over the lifetime of a third-party storefront.
- **Confidence** — High in the parser assumptions, low in current storefront behavior.
- **Deferral and revisit** — No live storefront was contacted. Revisit on a captured page that demonstrates a mismatch, zero-price alerts or repeated locator failures.
- **Status** — Open.

## QR-07 — User-facing responses can miss the interaction deadline

- **Location** — `OlliBot.Bot/Modules/MessageLibrary/MessageLibrarySlashCommands.cs:36–55`, `MessageLibraryContextCommands.cs:36–43`, `OlliBot.Bot/Modules/HumbleBundle/HumbleBundleSlashCommands.cs:163–247`.
- **Description and evidence** — These commands perform a message fetch or multiple writes before acknowledging the interaction. Discord requires an initial acknowledgement within three seconds.
- **Trigger and impact** — Slow Discord requests or SQLite contention can leave the user seeing a timeout after a successful write. Retrying can duplicate a saved entry.
- **Likelihood** — Low with a local database and a responsive gateway.
- **Confidence** — Medium. The deadline is documented and latency is unmeasured.
- **Deferral and revisit** — No timeout was observed. Revisit on expired interaction reports or measured latency near the deadline. [Discord interaction timing](https://docs.discord.com/developers/interactions/receiving-and-responding#followup-messages)
- **Status** — Open.

## QR-08 — The keyed semaphore retains historical guild IDs

- **Location** — `OlliBot.Bot/KeyedSemaphore.cs:7–29`, `OlliBot.Bot/DependencyInjection.cs:29`, `OlliBot.Bot/Modules/EmoteRanking/EmoteRankingSlashCommands.cs:23–25`.
- **Description and evidence** — The singleton dictionary keeps a semaphore for each distinct key after a lease is released. The sole caller uses one fixed command name per guild.
- **Trigger and impact** — A long-running instance serving many transient guilds accumulates keys. Memory use grows with distinct guilds rather than total invocations.
- **Likelihood** — Low for a small, stable guild population.
- **Confidence** — High.
- **Deferral and revisit** — The current key space is small and cleanup would introduce coordination complexity. Revisit on substantial guild churn or new callers using high-cardinality keys.
- **Status** — Open.
