<a name="schritt-3--downloads-import-und-hintergrundverarbeitung"></a>

# Step 3 — Downloads, imports, and background processing

This document describes the Step 3 download and import services, their registration, and scheduled execution. Step 4 adds configuration controllers, Forms authentication, the library scanner, health checks, and system services. Step 5 adds the web interface. Supply your own games, download client credentials, and indexers.

<a name="komponenten"></a>

## Components

| Path under `src` | Responsibility |
|---|---|
| `Ludus.Application/Downloads` | Client contracts, normalized states, and real-time events |
| `Ludus.Infrastructure/DownloadClients` | qBittorrent, Transmission, SABnzbd, and shared HTTP transport |
| `Ludus.Infrastructure/Downloads` | Release submission, CDH, cooldown, blocklist, replacement searches, and client cleanup |
| `Ludus.Infrastructure/Imports` | Path mapping, archives, file sets, hashes, DAT matching, naming, recycling, and recovery |
| `Ludus.Infrastructure/Workers` | Scheduling, download refresh, RSS sync, and recycling cleanup |
| `Ludus.Infrastructure/Notifications` | Persistent webhook queue and test delivery |
| `Ludus.Api/Hubs` | SignalR publisher and access control for `/hubs/activity` |

The `DownloadAutomation` migration adds a unique submission token, pending cleanup and replacement search flags, and `WebhookDeliveries`. Ludus applies it on startup and preserves existing settings and library entries.

<a name="download-clients-und-isolation"></a>

## Download clients and isolation

Adapters accept only the `ludus` category or label. They check ownership again before removing or tagging an item. Independently added downloads stay under the client's control. Data Protection encrypts client configuration and source URLs.

| Client | API and ownership | Import path and completion |
|---|---|---|
| qBittorrent | Web API v2, login cookie per call, `category=ludus`, submission tag | `content_path`. Optional cleanup requires a stopped torrent with a confirmed ratio or time limit. |
| Transmission | Transmission 4.x, legacy RPC, HTTP 409 session negotiation, `labels=[ludus, token]` on submission | `downloadDir` plus the file list. `isFinished` controls optional removal. |
| SABnzbd | JSON API with POST form, `cat=ludus`, paginated queue and history | `history.storage`. Completion requires successful post-processing. |

This Transmission RPC interface lacks a server-side label filter. Ludus reads hashes and labels first and fetches file details and progress only for matching hashes. Transmission versions that lack labels on submission are rejected. [Transmission RPC specification](https://github.com/transmission/transmission/blob/4.0.6/docs/rpc-spec.md)

qBittorrent and Transmission can receive the `ludus-imported` tag or label. Ludus tracks the import state for SABnzbd, whose history lacks an equivalent editable tag. [qBittorrent Web API](https://github.com/qbittorrent/qBittorrent/wiki/WebUI-API-%28qBittorrent-5.0%29) · [SABnzbd API](https://sabnzbd.org/wiki/configuration/4.5/api)

Before submitting a release, Ludus records the grab with a unique token. The token appears in the torrent tag or label or in the SABnzbd job name. After a timeout or process exit, the next refresh looks for that token. Unconfirmed jobs raise a health warning so the operator can reconcile the client state before resubmitting. This prevents duplicate downloads when a response is lost.

HTTP calls have a 30-second time limit and a 16 MiB response limit. The transport disables automatic redirects and shared cookie containers. Logs omit client responses, Authorization headers, webhook URLs, and passwords. Error codes replace potentially sensitive server text.

<a name="cdh-und-fehlerbehandlung"></a>

## Completed Download Handling and failures

The coordinator processes jobs registered in Ludus and assigned to its category or label. When Completed Download Handling is disabled, the queue remains visible and operators can import completed jobs manually. Add existing files through the library scanner introduced in Step 4.

1. Refresh queue status, size, progress, speed, and ETA.
2. Import completed downloads from the paths reported by the client.
3. Tag or clean up the job after the database commit succeeds.
4. Keep torrents until their seed targets are met. Successful cleanup preserves source files.

Tracker and network failures trigger a seven-day cooldown. Corrupt archives and invalid import content trigger permanent blocks. Permanent blocks keep their status on later failures. With `RemoveFailed` enabled, Ludus removes failed jobs. It asks the client to delete source data only for permanent blocks. Ludus stores whether each grab was automatic or interactive. `Redownload Failed` and `Redownload Failed from Interactive Search` control replacement searches independently. A replacement search retains the platform and quality profile and respects the blocklist, cooldown, monitoring, minimum score, and cutoff. A stored processing timestamp avoids handling the same failure twice.

Missing mounts, permission errors, full disks, and destination collisions raise a warning and allow a later import retry. qBittorrent tracker errors are checked for `stalledDL`. Waiting for peers by itself leaves the release eligible. For SABnzbd, speed is estimated from the change in downloaded bytes between refreshes.

<a name="pfade-und-import"></a>

## Paths and imports

Remote Path Mappings match the host and a complete path prefix with a directory boundary. The longest matching prefix wins. Without a mapping, the content path must be below the configured downloads directory. Transmission sets without a common subdirectory need separate storage below that root.

The importer rejects path traversal, symlinks and reparse points, unmanaged destination files, and overlapping download and library paths. Create root folders in advance. The platform controls whether ZIP and 7z archives are unpacked. SharpCompress handles extraction with file count and expanded size limits. The importer rejects encrypted archives, duplicate destinations, truncated data, and checksum errors. It always compares ZIP CRC32 and compares 7z CRC32 when the library supplies a nonzero value. In the 7z entry model, zero represents an absent CRC. [SharpCompress 7z entry model](https://github.com/adamhathcock/sharpcompress/blob/master/src/SharpCompress/Common/SevenZip/SevenZipEntry.cs)

At Step 3 the importer recorded CRC32, MD5, SHA1, and the DAT status from Step 2. Missing and conflicting matches appeared as `Unverified` and `Modified`. The importer reevaluated ROM and descriptor names against the quality profile. The [current README](../README.md#overview) summarizes the newer verification workflow.

Single-file imports use the naming template or a unique canonical DAT name. CUE and GDI sets retain referenced names and relative directories. Missing tracks block the whole import. Multi-disc imports receive a UTF-8 M3U with relative references. PS3, Wii U, and DOS folder games preserve their directory layout and support files.

Switch title IDs attach updates and DLC to an existing game. Conflicting base IDs are rejected. Additional content goes under `Updates` or `DLC`. Availability still requires a base game.

<a name="dateitransaktionen-und-recycling"></a>

## File transactions and recycling

Ludus prepares and verifies new files under `.ludus-staging/<id>` inside the assigned root. `AtomicFiles` prefers native hardlinks through `CreateHardLinkW` or `link`. Across mount boundaries or on file systems without hardlink support, it copies to a temporary file and renames it. Download sources remain available for seeding.

Free-space checks run on the destination volume and account for file size, the configured reserve, and hardlinks. Insufficient space is reported as an import status. Ludus can create empty folders for monitored games and remove its own tracked folders once they are empty and no longer needed. Root folders, unmanaged directories, and paths outside the library are excluded from cleanup.

On Linux, newly created directories and copied files can receive a configured mode and an optional group. Defaults follow the process umask and container configuration. Hardlinks share an inode, so Ludus avoids changing their permissions after creation. The Windows UI indicates when these options have no effect.

Before replacing library files, Ludus writes a journal at `/config/Imports/<download-id>.json`. It copies old files to the recycling bin, verifies them by SHA1, and then removes the originals. Ludus publishes each new file atomically from staging and commits file records, history, import status, and webhook jobs in one database transaction.

Publication is atomic per file. The journal lets Ludus resume after an interruption even if the download client is unavailable. It checks files already published before resuming. External edits block recovery to protect the affected files. Keep pending journals and their recycling copies in place.

New recycling copies live in the `.ludus-recycling` subdirectory of the configured recycling bin. Cleanup checks Ludus' registration and the file hashes before removing recorded copies. Older recycling folders require manual cleanup.

Recycling cleanup removes only folders for completed imports older than the configured retention period, which defaults to 30 days. Hardlinks across containers need a shared mount. [Hardlink Compose override](../docker-compose.hardlinks.yml) · [Servarr Docker Guide](https://wiki.servarr.com/docker-guide)

<a name="worker-webhooks-und-signalr"></a>

## Workers, webhooks, and SignalR

The download queue distinguishes a definite client rejection from an
unconfirmed submission. Ludus checks the submission tag in the client before
retrying an expired submission for the same release. Unconfirmed jobs expire
after 15 minutes. The queue's remove action can resolve them sooner by checking
the tag and retaining downloaded files.

`AutomationWorker` runs tasks on the database schedule. Download refresh and webhook delivery each have their own loop. Longer scheduled work uses a separate serial loop that shares the import and download locks where consistency requires it. On startup, orphaned running tasks are marked interrupted.

Ludus records webhook deliveries in `WebhookDeliveries` with the triggering event. Delivery retries use exponential backoff, with at most ten attempts and a maximum delay of one hour. Failed entries remain available for diagnosis after ten attempts. Delivery is at least once, so an interruption after a successful HTTP call can cause duplicates. Discord mentions are disabled. Multiple named connections can be enabled for each event and tested directly. Discord, Gotify, Telegram, and generic HTTP webhooks use their respective payload formats. Data Protection encrypts tokens and secret URLs, which are redacted from diagnostics. An import stays successful if its webhook delivery fails.

In Step 3, `/hubs/activity` published `queueUpdated`, `importStatus`, `rssUpdated`, `taskUpdated`, and `healthWarning`. The handshake and transport used the `X-Api-Key` header. Browser WebSockets gain a session-cookie option in Step 4. The anonymous status endpoint stays minimal.

<a name="verifikation-und-grenzen"></a>

## Verification and limits

Tests use temporary SQLite databases, real file-system operations, and controlled external HTTP responses. They cover category isolation, session negotiation, import and upgrade behavior, seed-source protection, cooldowns and permanent blocks, replacement searches, ZIP and 7z, archive traversal and CRC errors, CUE/GDI/M3U, folder games, DLC matching, hardlinks and copies, recovery, webhook retries, and the protected SignalR handshake.

```powershell
dotnet build src/Ludus.sln -c Release --no-restore
dotnet test src/Ludus.sln -c Release --no-restore
npm --prefix frontend run build
dotnet tool run dotnet-ef migrations has-pending-model-changes --project src/Ludus.Infrastructure --startup-project src/Ludus.Api --configuration Release --no-build
```

HTTP contract tests cover the client integrations. The native hardlink test ran on Windows. Live download clients, trackers, Discord, and a Linux Docker host were outside this test run. The frontend and configuration API are covered in later steps.
