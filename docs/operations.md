<a name="ludus-betreiben"></a>

# Operating Ludus

The [quickstart](../README.md#quickstart) sets up a new instance with Docker
Compose. This guide covers other deployment options, integrations, updates, and
troubleshooting.

<a name="betriebsvarianten"></a>

## Deployment options

A repeatable release build and GitHub Actions workflow produce portable
application packages with built frontend assets, a source ZIP, and SHA256
checksums. [Build and publish releases](releases.md)

| Option | Suitable for | Installation |
| --- | --- | --- |
| Docker Compose | Existing container host or Debian VM on Proxmox | Build locally from this checkout |
| Native Debian LXC | Dedicated Ludus container without Docker | Run `install-lxc.sh` inside the LXC |
| Local development | Working on the source | Start the .NET backend and Vite separately |

The examples use port `8080`, UID/GID `1000`, and example paths. Adjust the
addresses, IDs, and directories for your installation. For a new LXC that
builds locally, start with two CPU cores, 4 GiB of RAM, and a 20 GiB system disk.
Allocate additional storage for ROMs and downloads.

## Docker Compose

Install Docker Engine and Docker Compose and obtain a complete checkout. The
hardlink override needs Compose **2.24.4 or later** because it replaces the
volume list with `!override`. [Docker Compose documentation](https://docs.docker.com/reference/compose-file/merge/#replace-value)

<a name="empfohlen-gemeinsames-medienverzeichnis"></a>

### Recommended shared media directory

Keep downloads and the library on the same mount and filesystem.

```text
data/
├── config/                 → /config
└── media/                  → /data
    ├── downloads/
    │   ├── torrents/
    │   └── usenet/
    └── roms/
        ├── nes/
        ├── snes/
        └── ps1/
```

Run these commands from the repository root on a Linux Docker host.

```bash
cp .env.example .env
mkdir -p data/config data/media/downloads/torrents data/media/downloads/usenet
mkdir -p data/media/roms/nes data/media/roms/snes data/media/roms/ps1
sudo chown 1000:1000 data/media/downloads data/media/downloads/torrents data/media/downloads/usenet
sudo chown 1000:1000 data/media/roms data/media/roms/nes data/media/roms/snes data/media/roms/ps1
sudo chmod 2775 data/media/downloads data/media/downloads/torrents data/media/downloads/usenet
sudo chmod 2775 data/media/roms data/media/roms/nes data/media/roms/snes data/media/roms/ps1
docker compose -f docker-compose.yml -f docker-compose.hardlinks.yml config
docker compose -f docker-compose.yml -f docker-compose.hardlinks.yml up -d --build
```

The ownership commands apply to the directories you just created. Use the
appropriate users, groups, or ACLs for existing collections and shares.

| Variable | Default in `.env` | Purpose |
| --- | --- | --- |
| `PUID`, `PGID` | `1000`, `1000` | Service user ID and primary group ID |
| `UMASK` | `002` | Lets the shared group write new media files |
| `LUDUS_BIND_ADDRESS` | `127.0.0.1` | Host address for the published port |
| `LUDUS_PORT` | `8080` | Published host port. The container listens on `8080`. |
| `LUDUS_CONFIG_PATH` | `./data/config` | Database, keys, logs, and backups |
| `LUDUS_DATA_PATH` | `./data/media` | Shared media mount with the hardlink override |
| `LUDUS_DOWNLOADS_PATH` | `./data/downloads` | Downloads mount in the basic Compose layout |
| `LUDUS_ROMS_PATH` | `./data/roms` | ROM mount in the basic Compose layout |

For direct LAN access, set `LUDUS_BIND_ADDRESS=0.0.0.0` and restrict access to
the intended network. With a local reverse proxy, keep `127.0.0.1`. The health
check requires no sign-in.

```bash
curl --fail http://127.0.0.1:8080/api/v1/system/status
docker compose -f docker-compose.yml -f docker-compose.hardlinks.yml ps
```

The expected response is `{"status":"ok"}`. This check confirms that the API
is running. Check configured clients, indexers, and root folders under
**System → Status & health**.

<a name="einfaches-layout-mit-drei-mounts"></a>

### Basic layout with three mounts

If you do not need hardlinks, use `docker-compose.yml` on its own.

```bash
mkdir -p data/config data/downloads data/roms
sudo chown 1000:1000 data/downloads data/roms
sudo chmod 2775 data/downloads data/roms
docker compose up -d --build
```

In this layout, `/downloads` and `/roms` are separate bind mounts. The boundary
can prevent hardlinks even on the same host disk, so Ludus falls back to copying.
The entrypoint changes ownership recursively only under `/config`, skipping
symlinks and nested mounts, and sets `/config/keys` to mode `0700`.

<a name="proxmox-natives-debian-lxc"></a>

## Native Debian LXC on Proxmox

<a name="1-container-und-medien-bereitstellen"></a>

### 1. Set up the container and media storage

Use the Proxmox wizard to create an **unprivileged Debian 13 container**. Debian 12
is also supported. A fixed IP or DHCP reservation simplifies client setup.
The installer runs Ludus natively, with no Docker dependency, nesting
requirement, or changes to the Proxmox host configuration.

Download the Debian template in the Proxmox interface. Before adding a bind
mount, check available mount slots and UID/GID mappings. Bind-mounted storage
needs a separate backup from the managed volumes covered by `vzdump`.
[Proxmox container documentation](https://github.com/proxmox/pve-docs/blob/master/pct.adoc)

For a new container with ID `120` and an unused `mp0` slot, run these checks on
the **Proxmox host**.

```bash
pct config 120
pct exec 120 -- cat /proc/self/uid_map
pct exec 120 -- cat /proc/self/gid_map
```

With the common `0 → 100000` mapping, container ID `1000` maps to host ID
`101000`. Use the owners appropriate for your mapping. Once confirmed, create
the new host directories.

```bash
mkdir -p /srv/ludus-media
install -d -o 101000 -g 101000 -m 2775 /srv/ludus-media/downloads /srv/ludus-media/roms
pct set 120 -mp0 /srv/ludus-media,mp=/data
```

The media directories share one mount. Separate ZFS datasets, drives, or mounts
create separate hardlink boundaries. Place `/config` on local persistent storage
with reliable SQLite locking and give each Ludus instance its own database
directory.

<a name="2-checkout-übertragen-und-installieren"></a>

### 2. Transfer the checkout and install

Transfer a trusted, complete Ludus checkout to a path such as `/root/Ludus`
**inside the container**. To transfer source without build caches or local runtime
data, create an archive on a Linux machine from the repository root.

```bash
tar --exclude=node_modules --exclude=bin --exclude=obj --exclude=dist --exclude=wwwroot --exclude='.env*' \
  -czf /tmp/ludus-source.tar.gz \
  install-lxc.sh global.json Directory.Build.props Directory.Packages.props NuGet.Config src frontend
```

Copy the archive to `/root/ludus-source.tar.gz` in the container, then extract
it and run the installer there.

```bash
mkdir -p /root/Ludus
tar -xzf /root/ludus-source.tar.gz -C /root/Ludus
cd /root/Ludus
bash install-lxc.sh --media-dir /data --uid 1000 --gid 1000 --bind 0.0.0.0
```

Run the script as root **inside the target LXC**. It checks for Debian 12 or 13,
amd64 or arm64, and systemd. The Microsoft package feed supplies the .NET 10 SDK
and ASP.NET 10 runtime. The script downloads Node.js 24 over HTTPS from
`nodejs.org` and checks it against the published SHA256 list. To pin a Node.js
release, use a flag such as `--node-version 24.22.3`.
[Install .NET on Debian](https://learn.microsoft.com/en-us/dotnet/core/install/linux-debian) · [Node.js 24 downloads](https://nodejs.org/dist/latest-v24.x/)

The build runs as `ludus-build` with separate temporary caches. The service runs
as `ludus`. If another account already owns UID `1000`, pick an available `--uid`
and set the media permissions accordingly. You can use an existing GID for the
shared media group. The installer preserves existing account IDs.

Each installation gives the build user a writable home directory and separate
XDG and temporary directories. The installer runs `dotnet --version` as that
user before building the frontend to check SDK initialization. A
`NuGet-Migrations` error occurs during .NET and NuGet initialization. The .NET 10
runtime on Linux still uses `/tmp` for named mutexes, so an alternate `TMPDIR`
alone cannot fix permissions or isolation there. [Runtime source](https://github.com/dotnet/runtime/blob/v10.0.15/src/coreclr/pal/src/init/pal.cpp#L1116)

Without `--media-dir`, the default paths are `/downloads` and `/roms`. You can also
set `--config-dir`, `--downloads-dir`, `--roms-dir`, `--port`, and `--bind`. Run
`bash install-lxc.sh --help` for all options. Use canonical installation paths
without spaces or symlink components.

<a name="3-dienst-und-verzeichnisse"></a>

### 3. Check the service and directories

| Path | Purpose |
| --- | --- |
| `/opt/ludus/releases/<timestamp>-<PID>` | Built release, with code owned by root |
| `/opt/ludus/current` | Symlink switched atomically to the active release |
| `/opt/ludus/tools` | Verified Node.js build tools |
| `/etc/ludus/ludus.env` | Installer-generated runtime environment |
| `/etc/ludus/install-state` | Saved installer options, mode `0600` |
| `/etc/systemd/system/ludus.service` | Generated systemd unit |
| `/opt/ludus/rollback` | Offline configuration archives from before updates |
| `/config` | Default persistent application data |

```bash
systemctl status ludus --no-pager
journalctl -u ludus -n 100 --no-pager
curl --fail http://127.0.0.1:8080/api/v1/system/status
```

The unit restarts Ludus after failures and after a graceful restore exit.
It uses `NoNewPrivileges`, an empty capability set, private temporary
directories, and a mostly read-only filesystem. The service can write to
configuration and media paths. With `--media-dir /data`, systemd allows writes to
`/data` as one mount so the media directories can share it.
[systemd execution options](https://www.freedesktop.org/software/systemd/man/latest/systemd.exec.html)

Root folders outside the writable media paths need a systemd drop-in as well as
filesystem permissions. For example, to add a collection under `/mnt/arcade`,
edit the service configuration and add `ReadWritePaths`.

```bash
systemctl edit ludus
```

```ini
[Service]
ReadWritePaths=/mnt/arcade
```

```bash
systemctl daemon-reload
systemctl restart ludus
```

A custom recycling bin path also needs write access. For hardlinks, keep
downloads and target libraries under the same writable media root. Put your
changes in drop-ins because updates regenerate the unit and `ludus.env`.

<a name="erste-einrichtung"></a>

## Initial setup

1. Read `account-setup-token` locally in the configured data directory. Open
   the web interface on port 8080, enter the token and create an administrator
   username with a password at least twelve characters long. Ludus replaces the
   token on restart while setup is pending and consumes it when the account is
   created. Setup uses **Forms**
   authentication with the Ludus sign-in page. Enable **Basic** under
   **General & security** if you need the native browser prompt, and use it
   only over HTTPS.
2. In **Media management**, register your existing root folders. The initial
   `ROMs` root points to the configured library directory. Use that shared
   root or non-overlapping platform roots. Remove an unused shared root before
   registering its subdirectories separately.
3. In **Metadata**, set your preferred language and configure the providers.
   IGDB requires a Twitch client ID and secret. ScreenScraper requires a
   developer ID and password, with optional user credentials. Enable, save,
   and test each connection. Check system IDs, primary provider, and fallback
   for each platform.
4. In **Custom formats**, define reusable recognition rules. In **Profiles**,
   create at least one profile per platform and assign scores. The default
   profile prefers Europe (`+100`) over USA (`+80`), gives CHD `+50`, and heavily
   penalizes Beta, Demo, and Proto. After meeting the cutoff, Ludus stops
   searching for base ROM upgrades.
5. Configure indexers and download clients. Check minimum age, maximum size, RSS
   interval, completed download handling, and both replacement search settings.
   Then open **System → Status & health**.
6. In **UI**, set date and time formats. Set the preferred metadata language
   under **Metadata**.
7. For an existing library, open **Library → Scan → Preview scan**, then
   **Apply changes**. For extensions such as `.iso`, set
   **Assign ambiguous files to** independently from **Platform scope**. When
   adding games, choose a platform, root folder, matching profile, and
   monitoring setting.

Root folders must already exist and be accessible to Ludus. Changing a game's
root assignment leaves the files in place. The scan can reconcile uniquely
matched complete file sets that moved if it can still access the previous root.

<a name="prowlarr-und-jackett"></a>

## Prowlarr and Jackett

Open **Settings → Indexers → Prowlarr → Configure** and set a Prowlarr URL
reachable from Ludus and a Prowlarr API key. Ludus reads indexers and their sync
profiles through the API. Sync runs after saving and every 15 minutes. Use
**Sync now** to request another run. [Prowlarr API](https://prowlarr.com/docs/api/)

Ludus imports enabled indexers with categories matching the configured
platforms. The Prowlarr sync profile supplies RSS, automatic and interactive
search settings, and minimum seeders. Ludus disables a managed entry if it is
removed from Prowlarr or stops matching a category. If you have configured the
same endpoint manually, sync skips it and keeps its settings.

For a manual setup, enter the individual Torznab or Newznab endpoints.

1. Configure and test the indexer in Prowlarr.
2. Copy the indexer’s Torznab or Newznab endpoint. For indexer ID `1`, an example
   is `http://prowlarr:9696/1/api`. Use a host Ludus can reach.
3. Add an indexer under **Settings → Indexers** in Ludus. Enter the URL without
   a query string and set the Prowlarr API key in the separate secret field.
4. Select `Torznab` and `Torrent` for torrents, or `Newznab` and `Usenet` for Usenet.
   Enable RSS, automatic search, or interactive search as needed.
5. Pick game categories based on the indexer’s capabilities. Platforms start
   with standard categories in the `1000` and `1010–1080` ranges. Available
   categories vary by indexer. Save and test the indexer in Ludus.

Prowlarr serves standardized endpoints and maps provider categories to
standard categories. [Prowlarr indexers](https://github.com/Servarr/Wiki/blob/master/prowlarr/indexers.md) · [Prowlarr settings](https://github.com/Servarr/Wiki/blob/master/prowlarr/settings.md)

For Jackett, use one indexer endpoint at a time, for example
`http://jackett:9117/api/v2.0/indexers/myindexer/results/torznab/api`, and set
the key separately. Substitute Jackett’s actual identifier for `myindexer`.
Ludus appends `/api` if needed.

The relevant download client must also be able to reach search and download URLs.
Use Docker service names on shared networks. Inside a container, `localhost`
refers to that container.

## Download clients

Add, save, and test clients under **Settings → Download clients**. Ludus tracks
jobs it registered with the `ludus` category or label. It does not poll watch
folders.

| Client | Example base URL | Credentials and isolation |
| --- | --- | --- |
| qBittorrent | `http://qbittorrent:8080` | Web UI username and password. Create the `ludus` category and set its save path first. |
| Transmission | `http://transmission:9091` | RPC username and password. Transmission 4 with RPC version 17 or later. Ludus applies the `ludus` label when adding jobs. |
| SABnzbd | `http://sabnzbd:8080` | API key. Create the `ludus` category and set the completed download path first. |

With Transmission, leave unrelated labels and global queue entries alone.
Ludus isolates its jobs by label. The base URL can end with `/transmission/rpc`.
Multi-file downloads need a shared content subdirectory. Ludus rejects a job
whose path resolves to the entire download root.

For example, use `/data/downloads/torrents` for torrents and
`/data/downloads/usenet` for SABnzbd. The client and Ludus need access to the
same data. qBittorrent and Transmission can receive the `ludus-imported` tag
or label after import. SABnzbd has no equivalent editable history tag.

Ludus retains torrents for seeding. If cleanup is enabled, it waits until the
adapter sees that seed goals have been met, then removes the job while keeping
its source files. Temporary tracker or network failures get a seven-day
cooldown, and invalid archives get a permanent block. Repair local permission
or mount issues to retry. Local errors need not permanently block the release.

Disabling **Completed download handling** leaves the queue and manual import
available. Ludus records how a release was grabbed. Separate replacement search
settings apply to automatic and interactive downloads. Replacement search uses
the original platform and quality profile, respects blocklist entries and
cooldowns, and excludes the failed release.

<a name="remote-path-mappings-und-hardlinks"></a>

## Remote path mappings and hardlinks

A mapping translates the path reported by a client. Mount the actual storage
separately. Here is an example mapping.

| Field | Value |
| --- | --- |
| Client base URL | `http://192.168.1.40:8080` |
| Mapping host | `192.168.1.40` without the port |
| Remote path | `/downloads` |
| Local path | `/data/downloads` |

This maps `/downloads/torrents/Game/Game.nes` to
`/data/downloads/torrents/Game/Game.nes`. The local path must exist and point
to the same data. If every service sees the same `/data` path, no mapping is
needed. The longest matching prefix wins.

Hardlinks require the same filesystem, compatible mounts, and appropriate
permissions. A shared mount and consistent group permissions follow the
Servarr storage model. [Servarr Docker Guide](https://wiki.servarr.com/docker-guide)

To test a native LXC as the service user, create temporary probe files as follows.

```bash
runuser -u ludus -- bash -c '
  set -euo pipefail
  source_dir=$(mktemp -d /data/downloads/.ludus-link-test.XXXXXXXX)
  target_dir=$(mktemp -d /data/roms/.ludus-link-test.XXXXXXXX)
  trap '\''rm -f -- "$source_dir/probe" "$target_dir/probe"; rmdir -- "$source_dir" "$target_dir"'\'' EXIT
  printf test > "$source_dir/probe"
  ln "$source_dir/probe" "$target_dir/probe"
  stat -c "%d:%i links=%h %n" "$source_dir/probe" "$target_dir/probe"
'
```

On success, the device and inode match and the link count is `2`. This
checks filesystem permissions and host mounts. To also check the systemd
mount namespace, compare an actual import's source and target files with `stat`.
`EXDEV` indicates a mount or filesystem boundary. `EPERM` or `EACCES` can indicate
permissions or missing hardlink support. Ludus falls back to a safe copy,
which requires additional storage.

Hardlinks are two names for the same file. Keep an imported ROM unchanged while
its source needs to seed, or patch a separate copy.

**Create empty game folders** and **Delete empty game folders** under
**Media management** apply only to Ludus-managed game directories inside a root
folder. Root folders, nonempty folders, unrelated directories, and paths outside
the library are excluded from deletion. Free-space checks use the actual target
volume and include the file size plus the configured reserve. A successful
hardlink needs no additional space for file contents. Unix file and directory
permissions and optional group ownership apply on Linux. For hardlinks, Ludus
preserves the source mode and group because the source and target share an
inode. For other imports, configured permissions apply with the process UMASK.

<a name="metadatensprachen"></a>

## Metadata languages

Game details show available variants and the selected language separately for
the title and description. Fallback works per field, so a localized title may
appear with a description in a different language. Refresh and caching retain
other language variants.

IGDB `game_localizations` provide region-specific names. ScreenScraper provides
region-specific names and language-specific `synopsis_*` and genre fields. The
available variants depend on the game. [IGDB API](https://api-docs.igdb.com/index.html) · [ScreenScraper Web API v2](https://www.screenscraper.fr/webapi2.php)

<a name="connect-benachrichtigungen"></a>

## Connect notifications

Under **Settings → Connect**, configure multiple named Discord webhooks,
Gotify instances, Telegram bots, or generic HTTP webhooks. Each connection has
an enable switch, an event selector, and a test that sends a real notification.
Events include handoff to a download client, successful import, failed import,
and failed download. Delivery failures are retried separately and leave a
successful import status intact.

Gotify requires the instance URL and an app token. Telegram uses an API base
URL, a bot token, and a chat ID. Ludus encrypts tokens, webhook URLs, and
optional authorization at rest and redacts them from diagnostics. A generic
webhook receives a JSON `POST` like this.

```json
{
  "eventType": "Imported",
  "occurredAtUtc": "2026-11-27T12:00:00Z",
  "game": { "title": "Example Game" },
  "release": { "title": "Example.Game.Europe" }
}
```

<a name="dat-verifikation-importe-und-benennung"></a>

## DAT verification, imports, and naming

Upload a Logiqx XML `.dat` for the matching platform under **Settings → DAT Files**.
Run a scan to check existing files again. `[!]` marks verified ROM or disc
content. File details show the stored file’s checksums, container verification,
DAT status, and later content changes separately. A game's **Audit** lists its
disc sets and missing items from matching DAT releases.

Platform options govern allowed extensions, directory-based games, and archive
extraction. The scan inspects ZIP and 7z archives without extracting them into the
library and checks supported members against DATs. Entry and size limits apply
during inspection. CUE, GDI, and M3U references and expected disc counts can
produce `Incomplete` status. If a root is empty or only partly inventoried, Ludus
preserves prior file assignments. Switch updates and DLC are linked to base games
by their identity.

**Scan → Preview scan** shows planned changes and conflicts per path. **Apply
changes** checks files and database state again. Manual import from
**Activity → Queue** follows the same flow. **Library audit** lists duplicates,
file conflicts, and recent run reports. Run data is stored in `/config/LibraryRuns`.

The scan recognizes previously read files using size, modification time, and
creation time. **Full verification** rereads unchanged files and containers.
Use it to detect changed contents even when the file size and timestamps
remain the same. Scan all roots to reconcile moves between roots.

To enable extended disc verification, supply absolute paths to `chdman` and
`dolphin-tool` using `LUDUS_CHDMAN_PATH` and `LUDUS_DOLPHIN_TOOL_PATH`.
With these tools available to the service or container, Ludus checks standalone
CHDs from version 3 and temporarily converts RVZ images to ISO. It compares
the CHD SHA1 verified by `chdman verify` against Logiqx `<disk>` records. RVZ
verification can match DAT entries for the reconstructed image. Ludus checks
free space on the configuration volume before writing an ISO. Parent-dependent
CHDs and images with no available decoder show their limited verification status.

Local scripts and integrations can use the CLI to retrieve the same run report.
Set `LUDUS_API_KEY` in your environment. For remote instances, specify an HTTPS
endpoint with `--url`.

```text
Ludus.Api library scan --dry-run --json
Ludus.Api library scan --root 1 --platform-scope 2 --full --verbose
Ludus.Api library import --download 42 --dry-run --json
Ludus.Api library apply --preview <run-id>
```

Exit code `0` indicates a completed preview or apply, `1` a failed run or
connection error, and `2` invalid CLI input.

The default naming template is as follows.

```text
{RootFolder}/{Game Title} ({Year})/{Game Title} ({Region}).{ext}
```

The root folder is assigned per game. Related track sets and directory-based
games retain any required internal names. Upgrades move replaced files into
the recycling bin. Keep unresolved import journals under `/config/Imports` and
their associated recycling bin files intact.

Ludus retains completed library run reports for 30 days. Daily cleanup also
expires cached metadata and removes unreferenced cached covers after a
one-day grace period. Covers used by games or live cached results are retained.

<a name="security-reverse-proxy-und-dashboards"></a>

## Security, reverse proxies, and dashboards

REST routes are under `/api/v1`. External applications send the integration key
in the `X-Api-Key` header. Browser users sign in with **Forms** or **Basic**.
Forms uses an HttpOnly session cookie and CSRF headers. Basic sends
`WWW-Authenticate: Basic` and uses the same administrator credentials for
browser and SignalR access. View or reset the key under **General & security**.
A reset revokes existing sessions and signed media links. Database credentials
are encrypted with the key ring under `/config/keys`. Persist and back up that
directory alongside the database.

Configure your reverse proxy to terminate HTTPS, preserve the original `Host`,
set `X-Forwarded-For` and `X-Forwarded-Proto`, and forward WebSockets for
`/hubs/activity`. In Ludus, trust only the actual private proxy network and set
the corresponding hop count. Protected routes still require authentication.
Use a dedicated hostname with proxying from `/`. Serving Ludus at an arbitrary
URL subpath is unsupported.

If administrator credentials are lost, reset the account locally on the server.
The command prompts for the username, password, and confirmation. It keeps
credentials out of arguments, process listings, and logs. Stop Ludus first so
the command can lock the instance exclusively.

```bash
systemctl stop ludus
/opt/ludus/current/Ludus.Api account set
systemctl start ludus
```

The command uses the same ASP.NET Core `PasswordHasher` as the web app, switches
to Forms mode, and invalidates existing sessions. For a manually deployed
portable build with the `Ludus__*` environment variables set, run
`dotnet Ludus.Api.dll account set`.

Homarr or Homepage can use the anonymous status endpoint or authenticated API
queries such as `/api/v1/system/info`, `/api/v1/system/health`, and
`/api/v1/activity/queue`. This repository provides no dedicated dashboard
widget. Signed media URLs carry time-limited access tokens. Exclude their
query strings from retained proxy logs.

<a name="sicherungen-restore-und-updates"></a>

## Backups, restore, and updates

<a name="anwendungssicherungen"></a>

### Application backups

**System → Backups** creates consistent SQLite snapshots with the database,
its configuration, the key ring, and a manifest. Scheduled ZIPs are in
`/config/Backups/scheduled`. Manual and imported ZIPs are in `Backups/manual`.
Retention applies to scheduled backups. The archives exclude ROMs, downloads,
the cover cache, logs, and the bootstrap key.

Backups include the database **and** decryption keys. Store them securely. Back
up ROMs and downloads separately using your storage system, including any
Proxmox bind mounts. For an active WAL database, use the built-in backup or stop
the service for a complete offline copy.

You can import a ZIP into a new Ludus instance. **Restore** validates the archive,
stages the replacement, and stops the application. Compose or a systemd unit
with `Restart=always` starts it again. Startup applies the restore before
migrations or background jobs. Sign in again, scan the library, and check the
client queue. Restoring leaves the ROM files at their current versions.

### Docker update

Create an application backup, then deploy the new, verified source checkout.

```bash
docker compose -f docker-compose.yml -f docker-compose.hardlinks.yml build --pull
docker compose -f docker-compose.yml -f docker-compose.hardlinks.yml up -d
docker compose -f docker-compose.yml -f docker-compose.hardlinks.yml ps
```

For the basic layout, omit both `-f` arguments. Ludus applies migrations
automatically on startup. Before running an older image against a migrated
database, check schema compatibility.

An upgrade retains existing usernames and password hashes. An instance that
previously used only API key authentication keeps browser setup closed. Stop the
service, run the local `account set` command for your deployment once, and
restart. Existing `X-Api-Key` integrations continue to work throughout this
transition. Startup removes the obsolete token and marker files.

Legacy global profiles are copied for each platform that uses them. Ludus
reassigns games to the appropriate copy and preserves custom format scores.
An unused profile is kept and assigned to the platform with the lowest ID.
Check its platform after upgrading and change it on the profile page if
needed. Back up the instance before applying the update.

<a name="natives-update"></a>

### Native update

Put the new, verified checkout in place and rerun the installer.

```bash
cd /root/Ludus
bash install-lxc.sh
```

The installer reuses stored paths and user IDs, serializes simultaneous runs, and
builds the new release before stopping the service for the switch. If a database
exists, it first creates an offline archive of `/config` excluding `Backups` and
`logs`. The archive includes the media cache, recycling bin, and import
journals. Allow enough space for the archive as well as the new release.

If an error occurs before activation, the installer keeps the previous service
running or restarts it. If activation fails, it stops the new service and keeps
the release and recovery archive. After possible database migrations, rollback
requires a deliberate code and data restore. The installer retains older
releases and offline archives.

For manual recovery, first run `systemctl stop ludus`. Back up the current
configuration separately, extract the chosen offline archive into a new,
empty directory, and inspect it. Restore the configuration mount and the
`current` symlink as a matching pair. Avoid extracting the archive over an
existing WAL database. Restore ownership and key permissions. With a bind-mounted
`/config`, replace the contents of the mount. Use a separate storage backup to
undo ROM file changes if needed.

<a name="fehlerdiagnose"></a>

## Troubleshooting

| Symptom | Check |
| --- | --- |
| Web interface is unreachable | Bind address, port exposure and firewall rules, `systemctl status ludus` or `docker compose ps` |
| `226/NAMESPACE` in LXC | Container, AppArmor, and systemd mount permissions while keeping the sandbox enabled |
| `RootNotWritable` | Path as seen by the service, UID/GID mappings, ACLs, and systemd `ReadWritePaths` |
| `RemotePathMappingMissing` | Client host and path prefix, actual local mount, and content under the download root |
| Import copies instead of linking | Shared mount, same filesystem, source write permissions, and hardlink support |
| No search results | Provider system ID, game and platform monitoring, indexer categories, saved credentials, and connection tests |
| Release is rejected | Open the red badge in interactive search to see whether the region, status, format, minimum score, block, or cutoff caused the rejection |
| `SubmissionNeedsReconciliation` | After an interrupted submission, check the client job and its Ludus token before starting another job |
| Repeated sign-in prompts or CSRF errors | Browser cookies, host and HTTPS forwarding, and the actual trusted proxies |
| Download client is unreachable | Container DNS and networking, configured base URL, and separate credential field |
| Key ring or decryption error | Restore the correct `/config` mount including `keys` and keep the original keys |

**System → Logs → Diagnostics ZIP** provides sanitized logs and system data while
excluding the database and key ring. Use it when sharing diagnostic information.
Rotating logs are stored under `/config/logs` as `ludus.txt` and `ludus.debug.txt`.
