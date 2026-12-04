<a name="schritt-6--proxmox-lxc-und-betriebsdokumentation"></a>

# Step 6 — Proxmox LXC and operations

`install-lxc.sh` installs or updates Ludus inside a bootable Debian 12 or 13 LXC container with systemd. The installer supports amd64 and arm64. It downloads .NET 10 from Microsoft's package feed and verifies the official Node.js 24 archive against its SHA256 checksums. Builds run as `ludus-build`, and the service runs as `ludus`.

<a name="installation-und-updates"></a>

## Installation and updates

- The installer preserves existing user IDs. The service can use an existing media group.
- The installer changes ownership recursively only within the configuration tree and checks access to existing download and ROM directories.
- With `--media-dir /data`, downloads and ROMs share one writable systemd path. Separate writable bind mounts can prevent hardlinks even on the same host disk.
- UID, GID, and storage paths are saved in a root-owned file with mode `0600` and reused on updates. The installer reads the file as key-value data.
- An exclusive `flock` serializes installations. The installer finishes building the new release before stopping the service.
- Before switching an existing installation, the installer stops Ludus and archives its configuration, excluding logs and application backups. The keyring, SQLite WAL files, and import journals stay together.
- The installer switches the release symlink atomically, then checks the service status and anonymous API health endpoint.
- If an update fails before activation, the installer restarts the previous service if it was running. If an error occurs after activation starts, the service stays stopped. Verify schema compatibility before reopening a potentially migrated database with an older release.
- `Restart=always` restarts the service after a controlled exit for restore. Systemd limits write access and capabilities. Use drop-ins for local extensions.

The [operations guide](operations.md) covers Docker Compose, Proxmox UID mapping and bind mounts, initial setup, integrations, hardlinks, reverse proxies, backups, updates, and troubleshooting.

<a name="prüfung-vom-27112026"></a>

## Verification on November 27, 2026

| Check | Result |
| --- | --- |
| .NET release build | Passed with zero warnings and errors |
| Backend tests | 146 passed |
| TypeScript and Vite production build | Passed |
| Frontend tests | 12 passed |
| Browser workflows | 8 passed |
| EF model compared with the latest migration | Up to date |
| Bash syntax and installer help | Passed |
| Installer tests | 56 passed |
| ShellCheck 0.11.0 | Clean |

Installer tests check input limits, overlapping paths, persisted options, protection against shell injection, and the generated service configuration. Activation tests use substitutes for host commands to cover successful startup, ports already in use, failed health checks, and errors during unit validation or service activation. They leave installed packages, `/etc`, and `/opt` untouched.

The shell checks ran in GNU Bash on Windows. A live Linux or Proxmox installation, native systemd activation, and a Docker image build remained outside this verification run. The eight browser workflows ran against an isolated production instance with its own temporary configuration and library. Test external clients, providers, and notification services separately with their respective credentials.
