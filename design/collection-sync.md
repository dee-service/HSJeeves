# Card collection sync: HS-Magic / HSJeeves → jeeves-api → Postgres → bot

## Context
The bot needs each player's card collection. Today nothing stores cards: the DB has only `rank_api_tokens`, `rank_tracker_matches` and bot tables. The bot reads Postgres directly.

Findings that shape the design:
- **HS-Magic has no HTTP or upload code.** It is a memory-reader library (Mirror, Core, MirrorCompat). All uploading is in **HSJeeves** (`Upload/UploadQueue.cs`, `ApiClient.cs`, `TrackerService.cs`), which ships HS-Magic's DLLs. So the split is:
  - HS-Magic: read the collection, detect when it should be re-fetched (pure and testable).
  - HSJeeves: host the trigger, queue and upload.
  - jeeves-api: receive and store.
- The collection read already exists in UnitySpy (`MindVision.GetCollectionCards()`). It returns string `CardId` plus Normal/Golden/Signature/Diamond counts, about 8k entries. HS-Magic only exposes a 10-card sample today (`HsMirror.TakeSnapshot`, `HsMirror.cs:52`).
- jeeves-api is FastAPI + raw asyncpg. Schema changes are additive `CREATE TABLE IF NOT EXISTS` blocks in `_migrate()` (`decktrackerAPI/db.py:50`). There is no Alembic.

## Status (2026-12-11)
- **jeeves-api: done and tested** (118 tests against Postgres 16). Contract: `jeeves-api/docs/collection-payload.md`. `discord_id` is TEXT there, matching `rank_api_tokens`; the server computes the content hash itself.
- **HS-Magic: done, unit-tested (59 tests), collection read checked on a live account; the trigger behaviour (pack, craft) is not yet checked live.** `HsMirror.ReadCollection()`, `ReadCollectionFingerprint()`, `ReadIsOpeningPack()`, `CollectionHash`, `HsMagic.Core.CollectionSyncTracker`, and the CLI commands `collection` and `collection-watch`.
- **HSJeeves: not started.** **Bot: not started** (it must also fill the `cards` table).

### Live check on a real account (2026-12-11, `HsMagic.Cli collection`)
- **Source changed.** The collection is read from NetCache's `NetCacheCollection.Stacks` (`CollectionStacksReader`), not from `MindVision.GetCollectionCards()` (CollectionManager). On the test account CollectionManager gave 12,360 copies against the server's 13,122: it showed at most 2 golden copies of Core cards the player owns 4 to 6 of, and left out `VAN_*` cards and a few `TOY_*` tokens. Spare copies are exactly what the dust queries need.
- NetCache stacks add up to `TotalCardsOwned` exactly (3,896 unique cards, 13,122 copies: 10,566 normal / 2,432 golden / 119 signature / 5 diamond). `CollectionReading.Consistent` checks this on every read.
- Read time about 250 to 290 ms (the CollectionManager path took about 680 ms). Repeated reads give the same content hash.
- Owning more than 2 copies of a card is normal (only decks are capped), so counts such as 23 or 37 are real.
- Version numbers in a stack: 0 normal, 1 golden, 2 diamond, 3 signature. Any other version is reported in `UnknownVersionCopies` and not counted as normal.

### Trigger check with `collection-watch` (2026-12-11)
- **Pack opening: confirmed.** The NetCache fingerprint changes while the pack screen is still open (`size` +5, `unopened` -1), and the tracker asked once with reason `PackOpened`, held back only by the 60 s minimum interval after the startup sync (13,132 then 13,137 copies, new hash).

### Still to verify live
1. Crafting and disenchanting a card (expect one `CollectionChanged` sync, about 3 s after the last change).
2. The account switch and a game restart.
3. An upload against the real API (needs the HSJeeves side).

## 1. Fetching the collection (HS-Magic, `src/HsMagic.Mirror`)
Follow the `MedalInfoReader` / `RankReader` pattern.
- New `CollectionReader` (internal static) plus public DTO `CollectionReading { Ready, Cards: CardCount[], TotalCopies, UniqueCards, Boosters }`. Reuse the existing `CardCount` DTO in `Snapshot.cs`.
- New `HsMirror.ReadCollection()`:
  - Gate on `IsCollectionInit()`. **Not ready is never "empty"**: return `Ready=false` and never upload it.
  - Keep only cards with at least one copy.
  - Add `ReadBoosters()` (unopened packs) from `GetBoostersInfo()`. It is cheap and useful for the bot.
- New `HsMirror.ReadCollectionFingerprint()`:
  - Returns `(GetCollectionSize(), unopened packs, ever-granted packs)`, NetCache reads that are cheap enough to poll. **Not** `GetBoostersCount()`: it sums `EverGrantedCount`, which does not drop when a pack is opened.
  - This is the "did anything change" probe, so the full ~8k read is not polled.
- Serialise all reads on the one `MindVision` instance. It has no locking, and the library's own notifier uses a single-flight guard.
- Measure the full read time with a `Stopwatch` and log it. No timing exists today. Do not read during `GAMEPLAY`.

## 2. Triggers (pure detector in `src/HsMagic.Core/CollectionSyncTracker.cs`)
This mirrors `GameEndDetector`/`RankChangeTracker`: it takes plain observations and returns "fetch now" decisions, so it is unit-testable by replaying sequences. Inputs per tick: scene mode, account id, fingerprint, `IsOpeningPack`. HSJeeves calls it from the existing 1s `TrackerService.Tick`.

| Trigger | Condition |
|---|---|
| Startup / first ready | account known and collection ready, no sync yet this session |
| Account switch | account Hi/Lo changed (a different region or account must not overwrite another) |
| Pack opening | `PACKOPENING` scene exited, or `IsOpeningPack` true→false, then settle about 3s |
| Crafting / disenchant | leaving `COLLECTIONMANAGER` and the fingerprint changed |
| Rewards, gifts, quests, mass-open | any tick in a non-`GAMEPLAY` scene where the fingerprint differs from the last synced one |
| Safety net | one full re-sync every 24h while Hearthstone runs |

Rules for all triggers:
- Debounce to at most 1 fetch per 60s.
- If a read throws, retry with backoff. Never emit an event from a failed read.
- Skip the upload when the content hash equals the last uploaded hash, persisted locally.
- Hearthstone restart or re-attach resets the session, which fires the startup trigger.

## 3. DB structure (additive block at the end of `_migrate()` in `jeeves-api/decktrackerAPI/db.py`)
Owner is `discord_id`, not `token_id`: `/hdttoken` rotates tokens, and `rank_api_tokens.discord_id` is the stable identity. The account key is the Battle.net account id (Hi/Lo), because BattleTags can change. BattleTag is stored only for display and joins to `user_battletags`.

```sql
CREATE TABLE IF NOT EXISTS player_collections (
  id            BIGSERIAL PRIMARY KEY,
  discord_id    BIGINT      NOT NULL,
  region        TEXT        NOT NULL,
  account_id    TEXT        NOT NULL,          -- "<hi>-<lo>"
  battletag     TEXT,
  captured_at   TIMESTAMPTZ NOT NULL,          -- client time; used to reject stale uploads
  received_at   TIMESTAMPTZ NOT NULL DEFAULT now(),
  game_build    INT,
  schema_version INT        NOT NULL,
  content_hash  TEXT        NOT NULL,
  unique_cards  INT         NOT NULL,
  total_copies  INT         NOT NULL,
  boosters      JSONB,                          -- unopened packs per booster id
  UNIQUE (discord_id, region, account_id)
);
CREATE INDEX IF NOT EXISTS idx_pc_battletag ON player_collections (region, LOWER(battletag));

CREATE TABLE IF NOT EXISTS player_collection_cards (
  collection_id BIGINT   NOT NULL REFERENCES player_collections(id) ON DELETE CASCADE,
  card_id       TEXT     NOT NULL,              -- string id from the game
  normal        SMALLINT NOT NULL DEFAULT 0,    -- COPIES owned, normal version
  golden        SMALLINT NOT NULL DEFAULT 0,    -- copies owned, golden
  signature     SMALLINT NOT NULL DEFAULT 0,    -- copies owned, signature
  diamond       SMALLINT NOT NULL DEFAULT 0,    -- copies owned, diamond
  PRIMARY KEY (collection_id, card_id)
);

-- reference data for dust / rarity / set queries (filled by the bot from HearthstoneJSON, refreshed on its 24h cache cycle)
CREATE TABLE IF NOT EXISTS cards (
  card_id   TEXT PRIMARY KEY,
  dbf_id    INT  NOT NULL,
  name      TEXT,
  rarity    TEXT,            -- COMMON / RARE / EPIC / LEGENDARY
  card_set  TEXT,
  standard  BOOLEAN,
  collectible BOOLEAN
);
```
- One header row per account, one child row per **owned** card (zero-count cards are not stored).
- **Size estimate:** an active player owns roughly 4-6k distinct cards, about 130 bytes per row including the PK index. That is roughly 0.5-0.8 MB per player: ~1k players is under 1 GB, ~10k players is about 6-8 GB. This is comfortable for Postgres.
- The real cost is churn, not size. Delete-and-reinsert of ~5k rows on every upload creates dead tuples, WAL and vacuum load. **The server therefore writes only the diff**: load the stored rows, compute inserts, updates and deletes against the payload, and apply those. A pack opening then touches about 5 rows instead of 5,000. The `contentHash` check skips the write entirely when nothing changed.
- Optional index `(card_id)` is only for cross-player queries ("who owns card X"). Skip it in v1 if the bot only queries per player, since it costs about 30 bytes per row and slows writes.
- Rejected alternative: one JSONB or array row per player. It is smaller and has zero churn, but dust and "missing cards" queries and joins to `cards` get awkward in SQL, and cross-player queries need a GIN index. The rows layout was chosen because per-player SQL joins are the main use.
- Current state only. History or a change log is optional later.

### Available-dust query (bot, for illustration)
```sql
SELECT SUM(
  GREATEST(c_total - keep, 0) * disenchant_value
) AS disenchantable_dust
FROM (
  SELECT pc.normal + pc.golden + pc.signature + pc.diamond AS c_total,
         CASE c.rarity WHEN 'LEGENDARY' THEN 1 ELSE 2 END AS keep,
         CASE c.rarity WHEN 'COMMON' THEN 5 WHEN 'RARE' THEN 20
                       WHEN 'EPIC' THEN 100 WHEN 'LEGENDARY' THEN 400 END AS disenchant_value
  FROM player_collection_cards pc JOIN cards c USING (card_id)
  WHERE pc.collection_id = $1
) t;
```
Golden copies are worth more dust (and signature/diamond differ), so the final query will split by version, but all the inputs exist: copies per version in `player_collection_cards`, rarity in `cards`. Event overrides of dust values exist in the game (`GetDustInfoCards`); they are ignored in v1.

## 4. API endpoints (`jeeves-api`, mirror `POST /API`)
- **`PUT /API/collection`**, Bearer upload token (`get_current_token`):
  - Body: `{schemaVersion, capturedAt, region, accountId:{hi,lo}, battleTag, gameBuild, contentHash, cards:[[cardId,n,g,s,d],...], boosters:[{id,count}]}`. Compact arrays keep it at roughly 250 KB; accept gzip (`Content-Encoding: gzip`, needs a small middleware).
  - One transaction: upsert the header, then apply a **diff** to the child rows (compare the payload with stored rows, then `INSERT`/`UPDATE`/`DELETE` only what changed, using `unnest` arrays). No full delete-and-reinsert.
  - Responses: `200 {"status":"ok","result":"stored"|"unchanged"|"stale"}` (stale means `capturedAt` is older than stored, so the client drops it), `400` in the existing validation format, `401`, `413`, `429`.
  - Reject an empty or near-empty snapshot (guard against a failed read).
  - Pydantic model in `models.py`, handler parses the body like `POST /API` (auth first, then validation).
- **`GET /API/collection/state?region=&accountId=`**: returns the stored `contentHash` and `capturedAt`. It lets the client skip the 250 KB upload at startup when nothing changed.
- **`DELETE /API/collection?region=&accountId=`**: lets a user wipe their data (see privacy below).
- Add a per-token rate limit to the upload route (today only the read API has one), about 1 request per 30s.
- The bot reads the tables directly, as it does for `rank_tracker_matches`: new `HS-Snake/bot/services/collection_data.py` for queries. The read endpoint for the web (`GET /API/player/{region}/{battletag}/collection`, scope `collection:read`) is optional and later.

## 5. HSJeeves changes (the upload side)
- `Upload/CollectionUploader.cs` and `CollectionPayloadBuilder.cs`: reuse the `HttpClient`, key and `UploadRules.Classify`.
- **Queue semantics differ from games.** Games are distinct files. For collections keep only the latest snapshot per account (coalesce) and drop it on `stale`. Do not retry old snapshots in order.
- Settings: a new opt-in "Sync card collection" toggle in `Settings.cs` / `SettingsForm.cs`.
- Reference `HsMagic.Mirror.dll` and `HsMagic.Core.dll` directly. HSJeeves currently consumes only `MirrorCompat`, and the installer must ship the extra DLLs (already flagged in `docs/hsjeeves-integration.md`).

## 6. Missing / important or useful (highlights)
1. **Privacy and consent.** `HSJeeves/docs/how-to.md` (~line 126) says it sends no collection data. Make sync opt-in, update that text, and provide the DELETE route. Consider a bot command to wipe.
2. **Identity edge cases.**
   - A Discord user can have several accounts and regions. The key above handles that.
   - A shared account uploaded by two users is a policy decision. The plan allows both (each unique per discord_id).
   - BattleTag can be null even when the account id is set. Do not block on it.
3. **Premium semantics unverified.** `m_PremiumType` 4 is mapped to `MaxCount`, which is unclear. The upstream diff ignores signature and diamond. Verify with a live probe before trusting the counts. Trial counts exist internally but are not exposed.
4. **Dust and gold balance.** The `cards` reference table is needed for any dust query (see section 3). Also not known: which cards sit in decks (so "available" dust ignores decks unless you add a deck reader), and event dust overrides. No reader exists for the actual dust balance. Dust-to-craft can be computed from the collection plus `GetDustInfoCards()` (prices only). A real dust balance reader would be a separate NetCache probe via `HearthstoneServices`. Useful for a "can I craft deck X" bot feature.
5. **Pack opening contents.** `GetOpenedPacks()` / `GetOpenPacksInfo()` give the cards pulled per pack (with `IsNew`). Storing them (`pack_openings` table) would enable pull stats and a "what did I get" command. Not required for v1 but cheap to add after the collection sync works.
6. **Game-build compatibility.** Memory field names break on Hearthstone patches (the Mirror already guards `MissingMethodException`). Send `gameBuild` with every upload, and make failures degrade to "no sync" rather than bad data.
7. **Out-of-order and duplicate uploads.** Handled by `capturedAt` + `contentHash` + coalescing. Without this a queued old snapshot could overwrite a newer one.
8. **Race on migration.** `_migrate()` has no advisory lock or version table. Fine with a single `rank-api` container, but note it if you scale out.
9. **Tests infra.** Add the two new tables to the `TRUNCATE` in `tests/conftest.py`. Update `payload-definition.md`, `openapi.json`, and (for the bot) `docs/`.
10. **Not covered:** Battlegrounds and Mercenaries collections, card backs, hero skins and coins. `GetCollectionCardBacks` etc. exist upstream if wanted later.

## Critical files
- HS-Magic: `src/HsMagic.Mirror/HsMirror.cs`, `HsMirrorReads.cs`, `Snapshot.cs`, new `CollectionReader.cs`, `src/HsMagic.Core/CollectionSyncTracker.cs` (new, modelled on `GameEndDetector.cs`), tests in `tests/HsMagic.Mirror.Tests`.
- HSJeeves: `src/HSJeeves/Tracking/TrackerService.cs`, `Upload/UploadQueue.cs`, `Upload/PayloadBuilder.cs`, `Settings.cs`, `HSJeeves.Tests/UploadTests.cs`.
- jeeves-api: `decktrackerAPI/db.py`, `main.py`, `models.py`, `auth.py`, `ratelimit.py`, `docs/payload-definition.md`, `openapi.json`, `tests/conftest.py`, new `tests/test_collection.py`.
- Bot: new `HS-Snake/bot/services/collection_data.py`.

## Verification
1. HS-Magic: unit tests that replay scene/fingerprint sequences through `CollectionSyncTracker` (pack open, craft, account switch, debounce, failed read, restart). Then a live run of `HsMagic.Cli` against Hearthstone: print the full collection, the read time, and compare totals with the in-game collection count.
2. API: pytest against real Postgres, copying `test_upload.py`. Cover happy path, an unchanged second PUT, a stale `capturedAt`, empty rejected, bad or missing token (400, 401), and gzip. Also check the replace is transactional and the DELETE route.
3. End to end: run HSJeeves with `DryRun` to inspect the payload, then against a local jeeves-api and test DB. Open a pack and confirm one upload ~3s after the scene exit. Check the bot's SQL: counts per card and total copies match the in-game collection.
4. Rollback safety: new tables are additive, so older API images ignore them.

## Status: HSJeeves side (implemented, not yet released)

- `src/HSJeeves/Collection/`: `CollectionPayloadBuilder`, `CollectionApi` (gzipped `PUT {ApiUrl}/collection`), `CollectionSync` (per-tick glue around `HsMagic.Core.CollectionSyncTracker`), `ICollectionSource` (live: HearthMirror `Client`).
- Opt-in `Settings.SyncCollection` (default off), checkbox in Settings, tray status line. Dry run writes `dryrun\collection-<hi>-<lo>.json`.
- No disk queue: a failed upload is requested again by the tracker (backoff) and re-reads the collection, so a retry never sends an old snapshot. `stale`/`unchanged` count as done; 400/413 are dropped until the next change; 401 pauses all uploads like game uploads.
- Dropped from the plan: the `GET /collection/state` pre-check at startup. It would also skip a booster-only change; the server's `unchanged` result already makes a re-send cheap.
- Needs HSMagic package 1.1.0 (adds `Client.GetCollection/GetCollectionFingerprint/IsOpeningPack`, and ships `HsMagic.Core.dll` + `HsMagic.Cards.dll`). Tag `v1.1.0` on HS-Magic publishes it.
