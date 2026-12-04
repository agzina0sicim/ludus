<a name="ludus--architekturstand-nach-schritt-1"></a>

# Ludus architecture

The current application is a single ASP.NET Core process with SQLite and a
same-origin React frontend. `Ludus.Domain` holds the persistence-independent
model. `Ludus.Application` holds release parsing, scoring, and adapter
contracts. `Ludus.Infrastructure` handles integrations, storage and workers.
`Ludus.Api` hosts REST controllers, SignalR, and the CLI entry points.

The frontend entry point is `frontend/src/main.tsx`, with routes in
`frontend/src/App.tsx` and Vite configuration in `frontend/vite.config.ts`.
Backend tests live under `tests/Ludus.Infrastructure.Tests`, browser tests in
`frontend/e2e`, and deployment checks in `tests/deployment`.

## Step 1 foundation

The sections below record the initial operating and persistence foundation. Step 1
included a working public status page to exercise the asset pipeline. Release
acquisition and the management API came in later steps. See [Step 2](step-2.md) for
release parsing and verification, [Step 3](step-3.md) for downloads, import, workers,
and SignalR, [Step 4](step-4.md) for the API, authentication, metadata, and system
services, and [Step 5](step-5.md) for the React, TypeScript, and Tailwind interface.

<a name="projektstruktur-und-abhängigkeiten"></a>

## Project structure and dependencies

```text
Ludus/
├── .config/dotnet-tools.json
├── .env.example
├── Directory.Build.props
├── Directory.Packages.props
├── global.json
├── NuGet.Config
├── Dockerfile
├── docker-compose.yml
├── docker-compose.hardlinks.yml
├── docker/entrypoint.sh
├── docs/architecture.md
├── frontend/
│   ├── package.json
│   ├── package-lock.json
│   ├── vite.config.js
│   ├── index.html
│   └── src/
│       ├── status.js
│       └── status.css
├── src/
│   ├── Ludus.sln
│   ├── Ludus.Domain/
│   │   ├── Common/
│   │   ├── Library/
│   │   ├── Verification/
│   │   ├── Profiles/
│   │   ├── Integrations/
│   │   ├── Activity/
│   │   ├── Configuration/
│   │   └── Operations/
│   ├── Ludus.Application/
│   │   └── Security/
│   ├── Ludus.Infrastructure/
│   │   ├── Configuration/
│   │   ├── Security/
│   │   ├── Persistence/
│   │   │   ├── Configurations/
│   │   │   └── Migrations/
│   │   └── DependencyInjection.cs
│   └── Ludus.Api/
│       ├── Program.cs
│       └── appsettings.json
└── tests/Ludus.Infrastructure.Tests/
```

Each backend project has its own `.csproj` and `packages.lock.json`. The production
build generates `wwwroot` from `frontend/dist`. The domain has no dependencies on
EF, HTTP, or ASP.NET.

```mermaid
flowchart LR
    Browser --> API[Ludus.Api]
    API --> Infrastructure[Ludus.Infrastructure]
    Infrastructure --> Application[Ludus.Application]
    Application --> Domain[Ludus.Domain]
    Infrastructure --> SQLite[(SQLite /config/ludus.db)]
    Infrastructure --> Keys[/config/keys]
```

The API is the composition root. Application contains use cases and ports, and
Infrastructure implements technical adapters and EF configuration. A scoped
DbContext acts as a unit of work. Use cases live with their features and use EF
without a generic repository wrapper.

| Step | Module paths | Contents |
|---|---|---|
| 2 | `Application/Releases`, `Application/Verification`, `Application/Profiles`, `Infrastructure/Indexers` | Parsing, DAT import, scoring, indexers |
| 3 | `Application/Downloads`, `Application/Imports`, `Infrastructure/DownloadClients`, `Infrastructure/Workers`, `Infrastructure/Notifications`, `Api/Hubs` | Completed download handling, import, workers, SignalR |
| 4 | `Api/Features`, `Api/Security`, `Infrastructure/Metadata`, `Infrastructure/Library`, `Infrastructure/Operations` | Controllers, authentication, providers, scanner, backups |
| 5 | `frontend/src/features`, `frontend/src/api`, `frontend/src/locales`, `frontend/src/components` | React application |
| 6 | `install-lxc.sh`, `README.md` | LXC installation and operations guidance |

<a name="persistenzmodell"></a>

## Persistence model

| Area | Tables and relationships |
|---|---|
| Library | `Platforms`, `RootFolders`, `Games`, `GameFiles`, `GameMetadataReferences`, `GameMetadataTranslations` |
| DAT | `DatFiles` → `DatGames` → `DatRoms`. Files optionally reference `DatRoms`. |
| Quality | `QualityProfiles`, `CustomFormats`, `CustomFormatRules`, many-to-many `QualityProfileFormats` with profile-specific scores |
| Integrations | `Indexers`, `DownloadClients`, `RemotePathMappings`, `MetadataProviders`, `MetadataCache`, `Webhooks` |
| Activity | `Downloads`, `ReleaseBlocks`, `History` |
| System | `AppSettings`, `SecuritySettings`, `ScheduledTasks`, `TaskRuns`, `HealthIssues`, `Backups` |

A game references one platform, one root folder of your choice, and one quality
profile for that platform. Platforms can have multiple profiles. Custom formats
are reusable across profiles with profile-specific scores. A root folder can
hold multiple platforms, and a platform can span several roots. File paths are
relative to the game’s root folder. `FileGroupId` groups related ROMs, descriptors,
tracks, and playlists. `ContentKind` distinguishes Base, Update, and Dlc. `Role`
distinguishes ROM, Descriptor, Track, Playlist, Directory, and support files.
Revision, disc number, title ID, and score remain attached to each file. A
directory-based game can be represented by a Directory entry and its related
files in the same group.

Use cases maintain `Game.Status`. Ludus derives the cutoff and verification
filters from the profiles and active files, so cutoff status requires no
separate state. DAT lookup uses checksums and size. CRC32 alone cannot establish
identity. A DAT match can have a `DatRom.Status` such as `nodump` or `baddump`, so
the status also determines whether it is a good dump. Step 2 added the matching
logic.

References protect root folders, platforms, profiles, and download clients from
deletion while in use. Removing a DAT preserves the local file and sets its DAT
reference to NULL. History retains the title and event after game removal. A
tracked, active download prevents removal of its game. Deletion use cases must
account for these relationships explicitly.

SQLite enforces foreign keys, unique indexes, and CHECK constraints, including
hash lengths, file path traversal, cutoff, intervals, singleton settings,
account state and credentials, enum values, and the fixed client category
`ludus`. Lists are JSON arrays with value comparers to track changes within a list.
Timestamps are stored as `DateTime` and marked as UTC on read. A GUID concurrency
token guards against lost updates.

`ReleaseBlocks` supports temporary cooldowns with expiration and permanent
blocks without expiration. A release fingerprint identifies the same release
even after the indexer is removed. Step 3 added fingerprint calculation, the
seven-day cooldown, and replacement search.

<a name="start-migration-und-seed"></a>

## Startup, migrations, and seed data

1. Resolve absolute directory paths and create the configuration directories only.
2. Acquire an exclusive process lock on `/config/.ludus.lock`.
3. Configure Data Protection with a persistent key ring and the fixed application name `Ludus`.
4. Open SQLite with foreign keys and a 30-second busy and command timeout.
5. Enable `PRAGMA journal_mode=WAL` and verify the result.
6. Apply the checked-in EF migration with `MigrateAsync`.
7. Initialize a first install in one transaction, then start serving HTTP.

Startup applies migrations directly without `EnsureCreated`. A second process
cannot use the same configuration directory. The startup limit is two minutes,
and a failed startup cannot pass the health check. Keep `/config` on a local
filesystem that supports SQLite locking and WAL. Back up the database and key
ring together. If the key ring cannot decrypt saved secrets, startup stops and
preserves the credentials.

Seed data includes 22 platforms with extensions, colors, and standard
categories, one `ROMs` root, six custom formats, a `Europe preferred` profile
for the first platform, two disabled metadata providers, and six task types.
Games, downloads, and credentials start empty. Provider system IDs remain unset
until configured. Seeded roots are database registrations only.

The default profile gives Europe +100, USA +80, CHD +50, and Beta, Demo, and Proto
−10000 each. The minimum score is 0, the cutoff is 100, and upgrades are allowed.
These values are editable. On restart, Ludus respects existing settings and
seed entries you deleted. Changes to the built-in catalog require a deliberate
data migration.

<a name="sicherheitsbasis-und-spätere-schnittstellen"></a>

## Security foundation and later interfaces

`ProtectedSecret` and `ISecretProtector` separate plaintext from stored
credentials. IGDB and ScreenScraper credentials, indexer and client secrets,
webhooks, and download source URLs are stored as Data Protection ciphertext.
Ludus encrypts entire webhook URLs because their paths can contain access tokens.
Indexer and client HTTP base URLs must omit userinfo and query strings. API keys
go in separate secret fields. Forms and HTTP Basic share a one-way password hash.

On first startup, Ludus generates a cryptographically random API key with 256
bits of entropy and stores it encrypted. Logs and the status endpoint exclude
the key. Step 4 added API authentication and secure key display and rotation.
Trusted proxies still require authentication on protected routes. Forwarded
headers start disabled, and only loopback is trusted initially.

Data Protection encrypts SQLite secrets. Unix mode `0700` and configuration
directory permissions protect the key ring itself. Windows uses the ACLs of the
selected configuration directory. Diagnostic exports exclude the key ring,
database, credentials, and full backup archives.

`GET /api/v1/system/status` returns exactly `{"status":"ok"}` with
`Cache-Control: no-store` to unauthenticated callers. Setup, login, CSRF, and
signed media each have narrowly scoped anonymous routes. Unimplemented API
routes return 404 even with SPA fallback enabled. Static serving is limited to
`wwwroot`. The production pipeline copies frontend assets there before
`dotnet publish` so the API and assets share an origin.

Logs rotate by size. `ludus.txt` keeps ten 10 MiB files, and `ludus.debug.txt` keeps
five 20 MiB files. EF sensitive data and HTTP request logging are off. Diagnostic
exports redact secrets, credential parameters, URLs, and local base paths.

<a name="lokal-bauen-und-prüfen"></a>

## Build and verification

Install the .NET 10 SDK and Node.js 22.12 or later. Package versions are defined
centrally, and the NuGet and npm lockfiles are checked in.

```powershell
dotnet tool restore
dotnet restore src/Ludus.sln --locked-mode
dotnet build src/Ludus.sln -c Release --no-restore
dotnet test src/Ludus.sln -c Release --no-restore
npm --prefix frontend ci
npm --prefix frontend run build
dotnet run --project src/Ludus.Api --no-launch-profile --urls http://127.0.0.1:8080
```

Without additional configuration, Windows uses `.local/config`,
`.local/downloads`, and `.local/roms` relative to the process working directory.
Linux uses `/config`, `/downloads`, and `/roms`. To override them, set absolute paths
in `Ludus__ConfigDirectory`, `Ludus__DownloadDirectory`, and `Ludus__RomDirectory`.
For local frontend development, run `npm --prefix frontend run dev` in a second
terminal. Vite proxies `/api` to port 8080.

Create a new database migration from the workspace with the following command.

```powershell
dotnet tool run dotnet-ef migrations add ChangeName --project src/Ludus.Infrastructure --startup-project src/Ludus.Api --output-dir Persistence/Migrations
```

The design-time factory uses a connection separate from production and creates
neither an API host nor a database when generating a migration. Review generated
migrations before applying them.

<a name="containerbetrieb-dieses-schritts"></a>

## Container deployment at this stage

Copy `.env.example` to `.env` and create the bind mount source directories on the
host before starting. Compose expects existing source directories. Make the
download and ROM directories accessible to PUID and PGID. With the default
example values on a Linux host, run the following commands.

```bash
mkdir -p data/config data/downloads data/roms
cp .env.example .env
docker compose config
docker compose up -d --build
curl --fail http://127.0.0.1:8080/api/v1/system/status
```

The example IDs 1000:1000 must match the host setup. The entrypoint starts as
root, validates PUID, PGID, and UMASK, fixes ownership only under `/config`, and
uses `setpriv` to switch permanently to the unprivileged UID and GID.
Ownership changes skip symlinks and other mounts. The application receives
no Linux capabilities. The entrypoint leaves `/downloads` and `/roms` as supplied
by the host. You can start the container explicitly as non-root when
configuration permissions are already correct and PUID and PGID match.

Compose binds port 8080 to loopback by default. The container has a public
health check that requires no credentials and gives startup two minutes. The
root filesystem is read-only, with a limited tmpfs at `/tmp`.

Separate `/downloads` and `/roms` bind mounts can prevent hardlinks and atomic
renames even when the directories are on the same host disk. The Compose
override mounts a shared `/data` directory and requires Docker Compose 2.24.4
or later for `!override`.

```bash
mkdir -p data/config data/media/downloads data/media/roms
docker compose -f docker-compose.yml -f docker-compose.hardlinks.yml config
docker compose -f docker-compose.yml -f docker-compose.hardlinks.yml up -d --build
```

The paths become `/data/downloads` and `/data/roms`. A fresh instance seeds its
first root accordingly. The override replaces the entire mount list. Download
clients should see the same paths. If you switch an existing database, move
files and update existing roots separately. The importer added in Step 3 must
handle EXDEV and filesystems without hardlink support while preserving the
seeding source for torrents.

<a name="referenzen"></a>

## References

- Shared mounts, UID and GID, and UMASK. [Servarr Docker Guide](https://wiki.servarr.com/docker-guide) · [Guide source](https://raw.githubusercontent.com/Servarr/Wiki/master/docker-guide.md)
- Standard categories include 1010 for NDS, 1020 for PSP, 1030 for Wii, 1060 for WiiWare, and 1080 for PS3. Do not assume dedicated categories for SNES or Switch. [Prowlarr standard categories](https://github.com/Prowlarr/Prowlarr/blob/develop/src/NzbDrone.Core/Indexers/NewznabStandardCategory.cs)
- [.NET 10 overview](https://learn.microsoft.com/en-us/dotnet/core/whats-new/dotnet-10/overview)
- [Applying EF migrations](https://learn.microsoft.com/en-us/ef/core/managing-schemas/migrations/applying)
- [SQLite provider limitations](https://learn.microsoft.com/en-us/ef/core/providers/sqlite/limitations)
- [Data Protection configuration](https://learn.microsoft.com/en-us/aspnet/core/security/data-protection/configuration/overview?view=aspnetcore-10.0)
