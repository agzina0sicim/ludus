<a name="schritt-4--api-security-metadaten-und-systemdienste"></a>

# Step 4 – API, security, metadata, and system services

Step 4 added the management API and services for the React interface planned for
Step 5. All REST routes are under `/api/v1`. The SignalR hub remains under
`/hubs/activity`. The public status page from Step 1 was still in place at this
stage. This document records the Step 4 implementation.

<a name="einstieg-und-authentifizierung"></a>

## Getting started and authentication

The status endpoint is the only one that returns system information without
authentication. It returns `{"status":"ok"}`. Other anonymous routes are
`auth/csrf`, `auth/session`, `auth/login`, `auth/setup`, and media access protected
by a separate time-limited token. Unknown API routes return an API response
without falling back to the SPA.

A new instance starts in setup mode. `POST auth/setup` requires the local
`account-setup-token` as `setupToken`. It sets the username and ASP.NET Identity
password hash once and enables `Forms` authentication. `Forms`
uses an HttpOnly session cookie. You can enable `Basic` in the security settings
after setup. It uses the same credentials and sends `WWW-Authenticate: Basic`
when credentials are missing. Forms mode omits that challenge.

Ludus generates a separate API key and encrypts it in SQLite. External dashboards
and integrations send it in `X-Api-Key`. An explicitly supplied invalid key takes
precedence over a valid cookie. API keys are accepted in headers for integrations.

A migrated instance without an account starts in `LegacyProtected` with public
browser setup disabled. An instance with a username and hash moves directly to
`Complete` and retains those credentials. For one-time migration or local
recovery, stop the service and run `Ludus.Api account set` on the server. This
interactive command uses the same password hasher, enables `Forms`, invalidates
sessions, and holds the instance lock. `X-Api-Key` integration remains available
in `LegacyProtected`.

To sign in through the browser:

1. Call `GET /api/v1/auth/csrf`. Keep the cookie and send the returned `token` in
   the `X-CSRF-Token` header.
2. In Forms mode, send `username` and `password` to `POST /api/v1/auth/login`.
   In Basic mode, the browser handles `Authorization: Basic` negotiation.
3. Fetch a new CSRF token after signing in. The new token is tied to the
   authenticated user.
4. Send the CSRF header on cookie-authenticated write requests, including logout
   and SignalR negotiation. API key requests are exempt.

Cookies use `HttpOnly`, `SameSite=Strict`, and `Secure` over HTTPS. Sessions expire
after twelve hours with no sliding renewal. Login is limited to ten attempts per
minute per client IP. ASP.NET Identity hashes Forms passwords. New passwords
must have at least twelve characters. The frontend login page arrived in Step 5.

`PUT auth/security` configures Forms and Basic access and trusted reverse proxies.
Security changes and `POST auth/api-key/reset` update the session version and revoke
existing cookies and media links. SignalR then sends to the current session group.
The authenticated reset response returns the new key once, and Ludus removes the old
bootstrap file.

<a name="reverse-proxies-und-medien"></a>

## Reverse proxies and media

Forwarded header processing is off by default. Trusted networks must fall
entirely within RFC1918 or loopback ranges. Ludus rejects `0.0.0.0/0`, public
networks, and oversized subnets. Processing of `X-Forwarded-For` and
`X-Forwarded-Proto` enforces a hop limit and matching header counts. The proxy must
preserve the original `Host`. Ludus ignores `X-Forwarded-Host` and still requires
authentication on protected routes. [ASP.NET Core forwarded headers documentation](https://learn.microsoft.com/en-us/aspnet/core/host-and-deploy/proxy-load-balancer?view=aspnetcore-10.0)

`POST media/links` accepts either `{"kind":"rom","fileId":123}` or
`{"kind":"cover","coverRelativePath":"cover.png"}`. The response includes `url` and
`expiresAtUtc`. The Data Protection token binds the resource, file version,
session version, and expiration. The default lifetime is five minutes and the
configurable range is 30 to 3600 seconds. ROM downloads support range requests.
Ludus rejects path traversal and symlinks before opening a file. It serves covers
as PNG, JPEG, or WebP. The media URL contains a token without the API key.

The API sends `Cache-Control: no-store`, and media responses also have a private
cache directive. `Referrer-Policy: no-referrer`, `nosniff`, and the existing CSP
remain active. The SignalR hub rejects foreign browser origins. Native clients
can send an API key in the header. Browser WebSockets use the session cookie.

<a name="rest-schnittstellen"></a>

## REST endpoints

JSON uses camelCase and enum names such as `Igdb`, `ScreenScraper`, `QBittorrent`,
and `VerifiedGoodDump`. The API rejects unknown JSON fields. Write requests
accept only explicitly allowed fields, excluding EF navigation properties, IDs,
ciphertext, and internal state.

| Area | Routes relative to `/api/v1` |
|---|---|
| Authentication | `GET auth/csrf`, `GET auth/session`, `POST auth/setup`, `POST auth/login`, `POST auth/logout`, `GET/PUT auth/security`, `GET auth/api-key`, `POST auth/api-key/reset` |
| Library | `GET/POST games`, `GET/PUT/DELETE games/{id}`, `PUT games/{id}/metadata`, `POST games/{id}/refresh-metadata` |
| Search and grab | `GET games/{id}/search`, `POST games/{id}/grab` |
| Root folders | `GET/POST root-folders`, `GET/PUT/DELETE root-folders/{id}` |
| Platforms | `GET/POST platforms`, `GET/PUT/DELETE platforms/{id}`, `PUT platforms/{id}/monitoring` |
| DAT | `GET/POST dat-files`, `GET/PUT/DELETE dat-files/{id}` |
| Profiles | `GET/POST profiles`, `GET/PUT/DELETE profiles/{id}` |
| Custom formats | `GET/POST custom-formats`, `GET/PUT/DELETE custom-formats/{id}` |
| Indexers | `GET/POST indexers`, `GET/PUT/DELETE indexers/{id}`, `POST indexers/{id}/test` |
| Download clients | `GET/POST download-clients`, `GET/PUT/DELETE download-clients/{id}`, `POST download-clients/{id}/test` |
| Path translation | `GET/POST remote-path-mappings`, `GET/PUT/DELETE remote-path-mappings/{id}` |
| Metadata | `GET metadata/search`, `GET metadata/{provider}/systems`, `POST metadata/{provider}/test`, `GET metadata/providers`, `PUT metadata/providers/{provider}` |
| Connect | `GET/POST webhooks`, `GET/PUT/DELETE webhooks/{id}`, `POST webhooks/{id}/test` |
| Settings | `GET/PUT settings` |
| Activity | `GET activity/queue`, `POST activity/queue/{id}/import`, `GET activity/history`, `GET activity/blocklist`, `DELETE activity/blocklist/{id}`, `DELETE activity/queue/{id}` |
| Media | `POST media/links`, `GET media/content?token=...` |
| System | `GET system/status`, `GET system/info`, `GET system/health`, `POST system/health/check` |
| Tasks | `GET system/tasks`, `PUT system/tasks/{kind}`, `POST system/tasks/{kind}/run`, `POST system/library/scan` |
| Backups | `GET/POST system/backups`, `POST system/backups/import`, `GET system/backups/{id}/download`, `POST system/backups/{id}/restore`, `DELETE system/backups/{id}` |
| Diagnostics | `GET system/logs`, `GET system/diagnostics` |

The request records in `src/Ludus.Api/Features` define required fields and length
and range limits. For integration secrets, an omitted or `null` value keeps the
existing value, an empty string clears it, and a new value is encrypted before
storage. Required URLs cannot be cleared. Responses expose only `...Configured`
flags for secrets.

- `games` accepts `query`, `platformId`, `rootFolderId`, `verification`, `page`,
  `pageSize`, and `status=missing|downloading|available|cutoffUnmet|unmonitored|all`.
  Pages contain up to 200 entries. History supports `gameId` and the same page limit.
- You can add a game manually by title or by provider and external ID. Matching
  metadata later leaves existing file paths intact.
- Interactive search retains rejected releases and their rejection reasons. It
  issues server-side grab tickets valid for ten minutes. The browser sends only
  `ticket` when grabbing a release. Download URLs with indexer credentials stay
  on the server. A restart invalidates old tickets.
- DAT uploads use multipart requests with `platformId` and `file`, have a
  256 MiB limit, and use the existing secure XML pipeline.
- `PUT platforms/{id}/monitoring` updates the platform and all its games.
- Profile responses contain `profile` and `formats`. Each profile belongs to one
  platform, and games accept profiles from their own platform. Format responses
  include reusable rules. Scores belong to the profile. Invalid regular
  expressions are rejected at save time.
- Root folders must exist. Changing a root with registered files leaves the
  files in place. A scan can reconcile files that were moved.
- Removing a game preserves its files. Active downloads or pending client
  cleanup block removal. Removing a queue item preserves the client data.
- Manual task requests wait in a bounded in-memory queue for each task type. They
  leave disabled schedules disabled. Resubmit any requests still in the queue
  after a restart. `TaskRuns` records tasks that had already started.

Errors return an HTTP status and a sanitized code. Examples include 400 for invalid
inputs, 401 for missing authentication, 409 for conflicts, 429 for login limits,
502 for provider or client failures, and 503 for storage issues. Exception details
exclude external response bodies and credentials.

<a name="metadatenprovider-und-cache"></a>

## Metadata providers and cache

`IMetadataProvider` exposes search, details, system lists, and a connection test.
IGDB uses Twitch client credentials, encrypts access tokens at rest, refreshes them
before expiration, and retries authentication once after a 401. Search is scoped
to the configured IGDB platform. Calls are serialized and spaced at least 260 ms
apart. [IGDB API documentation](https://api-docs.igdb.com/)

ScreenScraper v2 uses a developer ID and password, plus an optional user account.
`jeuRecherche.php`, `jeuInfos.php`, `systemesListe.php`, and `ssuserInfos.php`
provide search, details, system mapping, and credential checks. Ludus reads titles
by region and descriptions and genres by language. [ScreenScraper API documentation](https://www.screenscraper.fr/webapi2.php)

Set the preferred metadata language in **Settings → Metadata**. IGDB
`game_localizations` provide region-specific names. ScreenScraper supplies
region-specific names and language-specific `synopsis_*` and genre fields. Titles
and descriptions carry separate language tags. Ludus stores available variants
per game, includes the requested language in the cache key, and refreshes only the
variants from the selected provider. Fallback works per field and retains the
language of the value shown.

Map platform IDs explicitly using each provider’s system list. When no provider
is selected, search follows the platform’s priority and uses the enabled fallback
when needed. An empty result from a reachable provider stays empty even if the
fallback is unavailable.

The SQLite cache defaults to 168 hours. An explicit refresh bypasses the detail
cache. Cover files are addressed by content under `/config/Media`. Ludus
downloads images from IGDB and ScreenScraper over HTTPS, skips redirects, and
validates image format and size. It removes remote media URLs before caching
metadata so ScreenScraper credentials stay out of stored metadata and browser
responses. A missing cover produces a sanitized log code while the remaining
metadata is retained.

<a name="self-healing-library-scan"></a>

## Library scan and reconciliation

The scheduled scan and `POST system/library/scan` share a scanner. The direct
call accepts optional `rootFolderId` and `platformId` filters. For ambiguous
extensions such as `.iso`, provide a platform. Adding unknown files requires an
unambiguous platform assignment.

The scanner computes CRC32, MD5, and SHA1 and checks enabled DATs. It detects
changed and missing files and reconciles moves within a root using SHA1 and size.
It moves an existing game to a different root only when it finds the full file
set there unambiguously and confirms that every prior file is gone. That requires
access to the old root. Unmounted drives and ambiguous matches leave the existing
assignment intact.

CUE/GDI references and PS3/Wii U directory structures remain grouped. New games
receive the first quality profile, and existing games retain their assignments.
Updates and DLC are linked using existing identities. An unknown DLC cannot
create a base game. Scans leave ROM contents and names intact. At this stage the
import gate prevented the completed download handler from changing files during
a scan. SignalR sent `scanUpdated`.

<a name="health-backups-und-restore"></a>

## Health, backups, and restore

Health checks cover root writability, enabled clients, RSS indexers, provider
credentials, system ID mappings, and known remote paths. Results appear in
`HealthIssues` and at `system/health`. Resolved warnings disappear on the next
check. SignalR sends `healthUpdated`. Step 4 enabled scheduling for all six task
types, including Library Scan, Health Check, and Backup.

Backups use the SQLite Online Backup API so snapshots include committed WAL
data. ZIP archives contain `ludus.db`, the Data Protection key ring, and a
manifest with schema information and SHA256 hashes. The database contains
configuration, encrypted credentials, and profiles. Backups exclude ROMs,
download data, the media cache, logs, and the bootstrap key. Scheduled backups
are under `/config/Backups/scheduled` and manual or imported backups under
`Backups/manual`. Retention applies only to scheduled backups. Unresolved
import journals block backups until they are consistently finalized.

Upload an existing ZIP as the raw request body with `Content-Type: application/zip`
to `system/backups/import`, including on a new installation. The upload limit is
9 GiB. A reverse proxy can impose a smaller limit. Import registers the archive
and validates the manifest. Restore also validates hashes, XML, SQLite integrity,
foreign keys, schema, and key ring decryption. Ludus rejects unsupported key
deserializers, machine-bound encrypted key rings, path traversal, and unexpected
archive entries. The key rings Ludus generates by default are supported.

`POST system/backups/{id}/restore` stages the restore and returns 202. The host
then shuts down gracefully. At the next startup, Ludus applies the staged
restore under an exclusive instance lock before using migrations, secrets, or
workers. Docker Compose restarts the service using its configured restart policy.
If you launched it with `dotnet run`, restart it manually. Step 6 added the LXC service.

The previous database and any import journals are kept under
`/config/restore-previous/<id>`. Ludus keeps existing key ring files, adds any
validated missing keys, and revokes older cookie and media sessions. Restarting
can retry a restore that is still marked as pending. Restore leaves ROMs in place.
Scan the library and check the client queue after restoring. Prior staging
directories remain available for manual recovery.

Treat backups as confidential because they contain both the database and key
ring. On Linux, archives use mode `0600` and working and restore directories use
`0700`. Downloads and restores require authenticated API requests.

<a name="logs-und-diagnostics"></a>

## Logs and diagnostics

`system/logs` accepts `debug`, `level=INF|DBG|WRN|ERR|FTL`, and a `limit` up to
2000. The viewer and diagnostic ZIP both redact known credentials and
ciphertext, their encoded variants, credential-like assignments, and URLs.
They normalize standard storage paths. The export contains two sanitized
log excerpts and `system.json` with versions, counts, migration information,
and health codes. It excludes the database, key ring, JSON configuration,
and backup ZIPs.

<a name="geprüfter-umfang"></a>

## Verification at this stage

Tests use temporary SQLite databases, real filesystems, and ASP.NET test hosts.
Provider requests receive controlled HTTP responses. Coverage includes cookie,
CSRF, and API key precedence, login limits, private proxies, SignalR origins,
token expiration and revocation, range downloads, secret encryption, API
workflows, OAuth renewal, provider fallback, the local cover cache, DAT scanning,
moves within and between roots, backup retention, restore to a separate
installation, archive traversal, and diagnostic redaction.

This stage used simulated IGDB and ScreenScraper responses. Live credential and
Linux/Docker integration testing remained outside these checks. Step 5 added the
React interface, and Step 6 added the operations guide and LXC script.

```powershell
dotnet build src/Ludus.sln -c Release --no-restore
dotnet test src/Ludus.sln -c Release --no-restore
npm --prefix frontend run build
dotnet tool run dotnet-ef migrations has-pending-model-changes --project src/Ludus.Infrastructure --startup-project src/Ludus.Api --configuration Release --no-build
```

The Step 3 data model already supported these services. Step 4 required no
additional EF migration.
