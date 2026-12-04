# Ludus

Ludus manages your ROM library on your own server, checks ROMs and disc images against DAT catalogs, and imports releases that match your quality rules.

[![Build Ludus](https://github.com/agzina0sicim/ludus/actions/workflows/build.yml/badge.svg?branch=main)](https://github.com/agzina0sicim/ludus/actions/workflows/build.yml?query=branch%3Amain)

[Quickstart](#quickstart) · [Architecture](#architecture) · [Tests](#development-and-testing) · [Documentation](#documentation)

## Overview

- **Review an existing library.** Scan root folders, preview changes for each file, and find duplicates or incomplete disc sets in the audit.
- **Verify ROM contents.** Check supported files and the contents of ZIP and 7z archives against Logiqx DATs. The file hash, container integrity, DAT match, and any later content changes remain visible.
- **Manage downloads.** Score releases by platform, region, and custom formats. Search through Torznab/Newznab or Prowlarr and send selected releases to qBittorrent, Transmission, or SABnzbd.
- **Control imports.** Review detected files before a manual import. Ludus imports related disc tracks together, generates M3U playlists when needed, and moves replaced files to the recycling bin.
- **Enrich and maintain your library.** Fetch game metadata and cover art from IGDB or ScreenScraper. View system status, run reports, backups, and diagnostics in the web interface.

## Quickstart

### 1. Start with Docker Compose

Use a Linux host with Docker Engine, Compose v2 with `--wait` support, Git, and curl. Run these Bash commands as a user with Docker access and a nonzero UID and GID. Port `8080` must be available.

```bash
git clone https://github.com/agzina0sicim/ludus.git
cd ludus
mkdir -p data/config data/downloads data/roms
printf 'PUID=%s\nPGID=%s\n' "$(id -u)" "$(id -g)" > .env
docker compose up --build --wait
curl --fail --silent --show-error http://127.0.0.1:8080/api/v1/system/status
```

The health check returns `{"status":"ok"}`. The web interface listens on `127.0.0.1:8080` by default. See [`.env.example`](.env.example) for more options. The operations guide covers [hardlinks with a shared mount](docs/operations.md#recommended-shared-media-directory) and [native Debian LXC installations](docs/operations.md#native-debian-lxc-on-proxmox).

### 2. Scan your first library

1. Read the one-time token locally with `docker compose exec -T ludus cat /config/account-setup-token`. Open [Ludus on port 8080](http://127.0.0.1:8080) and enter the token and a password of at least 12 characters to create the administrator account.
2. Place one of your `.nes` files in `data/roms/`. Ludus automatically configures the **ROMs** root folder at `/roms`. Add other roots under **Settings → Media management → Root Folders**.
3. Open **Library → Scan** and select **Preview scan**. Review the report and select **Apply changes**. Use **Platform scope** to limit the scan and **Assign ambiguous files to** for new files that could belong to more than one platform. Generate a fresh preview if the library changes before you apply it.
4. To verify the contents, upload a Logiqx XML DAT for the relevant platform under **Settings → DAT Files** and scan again. The library **Audit** shows duplicates, file conflicts, and run reports. The audit on a game's details page shows its disc sets and DAT coverage.

To set up downloads, configure **Indexers**, **Download clients**, and platform-specific **Profiles**. The [indexer and download client guide](docs/operations.md#prowlarr-and-jackett) walks through the setup.

### 3. Preview a scan from the CLI and retrieve it through the API

Open **Settings → General & security → Security**, then select **Show API key** under **API Key**. Run the following in the same checkout. The terminal hides the key as you enter it.

```bash
read -r -s -p 'Ludus API key: ' LUDUS_API_KEY
printf '\n'
export LUDUS_API_KEY

docker compose exec -T -e LUDUS_API_KEY ludus \
  dotnet /app/Ludus.Api.dll library scan --dry-run --json

read -r -p 'Preview ID from run.id: ' preview_id
printf 'header = "X-Api-Key: %s"\n' "$LUDUS_API_KEY" |
  curl --fail --silent --show-error --config - \
    "http://127.0.0.1:8080/api/v1/system/library/runs/$preview_id"

unset LUDUS_API_KEY
```

The CLI waits for `PreviewReady` and returns `run` and `items` as JSON. Use `run.id` to look up the preview under **Library audit → Run history** or apply it with `library apply --preview`. The [operations guide](docs/operations.md#dat-verification-imports-and-naming) has more CLI examples.

## Architecture

| Component | Role |
| --- | --- |
| [Web interface and API](src/Ludus.Api/Features/LibraryRunsController.cs) | The React frontend and CLI share the versioned REST API under `/api/v1`. SignalR provides live progress and status updates in the web interface. |
| [Scanning and media verification](src/Ludus.Infrastructure/Library/LibraryScanner.cs) | The scanner inventories root folders. Headers and DAT matches help identify files. Cached hashes speed up later scans. |
| [Search and imports](src/Ludus.Infrastructure/Imports/ImportService.cs) | Quality profiles score releases. The importer validates downloads and destinations, retains replaced files for recovery, and uses an import journal to resume interrupted work. |
| [Storage and run reports](src/Ludus.Infrastructure/Operations/LibraryRuns.cs) | ASP.NET Core and EF Core 10 store the library and configuration in SQLite with WAL enabled. Run reports live in `LibraryRuns` under the configuration directory. |

## Development and testing

Builds from source require the [.NET 10 SDK](global.json), [Node.js](frontend/package.json) 22.12 or later, and npm. Docker and CI use Node.js 24. Run these commands from the repository root.

```bash
dotnet restore src/Ludus.sln --locked-mode
dotnet build src/Ludus.sln -c Release --no-restore
dotnet test src/Ludus.sln -c Release --no-build --no-restore
npm --prefix frontend ci
npm --prefix frontend test
npm --prefix frontend run build
```

Backend tests cover DAT matching, scan previews, damaged media, import upgrades, and SQLite migrations. Frontend tests cover UI flows and live status updates. The [development and Playwright guide](docs/step-5.md) explains how to start Ludus locally and run browser tests against an isolated instance. The [CI workflow](.github/workflows/build.yml) also checks the LXC installer and produces build artifacts.

The [deployment verification notes](docs/step-6.md#verification-on-november-27-2026) record the November 27, 2026 test results and which environments were covered.

## Documentation

| Topic | Guide |
| --- | --- |
| Installation, permissions, networking, and updates | [Operations guide](docs/operations.md) · [LXC troubleshooting](docs/lxc-build-environment.md) |
| File paths, download handling, and recovery | [Imports and workers](docs/step-3.md) |
| API, authentication, and metadata | [API and security](docs/step-4.md) |
| Packaging and publishing | [Release builds](docs/releases.md) |
| Project structure and data model | [Architecture details](docs/architecture.md) |

<a name="sicherungen-restore-und-updates"></a>

### Backups, restore, and updates

See the [backup, restore, and update instructions for Docker and LXC](docs/operations.md#backups-restore-and-updates).

## Limitations

- **DAT verification** requires a matching, enabled catalog. **Full verification** rereads files even when their timestamps and size are unchanged.
- **CHD and RVZ** require `chdman` and `dolphin-tool`, respectively, for deeper verification. RVZ verification needs space on the configuration volume for a reconstructed ISO. CHDs that require a parent file show a limited verification status.
- **Automatic imports** are limited to jobs registered by Ludus in the `ludus` category or with the `ludus` label. Use a library scan to add existing files.
- **Application backups** cover the database, configuration, and keys. Back up ROMs and downloads separately.

## Contributing and license

Report bugs in [GitHub Issues](https://github.com/agzina0sicim/ludus/issues). Include the version or commit, platform, installation method, and steps to reproduce. Remove API keys and credentials from logs. Run the relevant tests before opening a pull request and use synthetic files for media regression tests.

The project-wide license is unspecified in this checkout. See the separate license notices for the bundled [font](frontend/public/fonts/bricolage-grotesque-OFL.txt) and [7z test fixture](tests/Ludus.Infrastructure.Tests/Fixtures/SharpCompress.LICENSE.txt).
