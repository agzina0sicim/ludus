<a name="ludus-builds-für-github"></a>

# Building Ludus releases for GitHub

<a name="dateien-und-voraussetzungen"></a>

## Artifacts and requirements

A release includes three archives and a SHA256 checksum file.

| File | Contents and use |
| --- | --- |
| `ludus-0.1.0-source.zip` | Source code, including hidden GitHub and tool configuration. Extract its contents into the GitHub repository. |
| `ludus-0.1.0-portable.tar.gz` | Compiled backend, React frontend, and native SQLite dependencies for Linux releases. |
| `ludus-0.1.0-portable.zip` | The same compiled application as a ZIP archive. |
| `SHA256SUMS` | SHA256 checksums for all three archives. |

Install **ASP.NET Core Runtime 10**, including the .NET runtime, on the host that will run the portable build. The package includes the SQLite libraries for Linux x64 and Linux arm64. The build script starts the published app with an isolated database on the build host and verifies the health endpoint, the frontend, and JavaScript asset delivery. Test each target architecture separately. [Microsoft .NET deployment documentation](https://learn.microsoft.com/en-us/dotnet/core/deploying/)

Keep local configuration, databases, Data Protection keys, ROMs, downloads, and build caches out of the archives. The source archive includes a defined set of project files. Keep secrets out of those files as well. The build and test working directories live under the ignored `.local` directory.

<a name="lokal-erstellen"></a>

## Build locally

Install PowerShell 7.2 or later, the .NET 10 SDK, Node.js 24, npm, and `tar`. Run this command from the repository root.

```powershell
pwsh -File scripts/build-release.ps1 -Version 0.1.0
```

The default build installs npm dependencies with `npm ci`, restores NuGet packages in locked mode, builds and tests the frontend and backend, publishes the app, and runs an isolated smoke test. After those checks pass, the script moves the archives to `artifacts/releases/v0.1.0`. Choose a new version if that output directory already exists.

If dependencies are already installed, pass `-UseExistingDependencies` for a local build. The script still runs the builds and tests. GitHub builds use the full default process.

<a name="auf-github-hochladen"></a>

## Publish on GitHub

1. Create a GitHub repository for Ludus.
2. Extract the **contents** of the source ZIP into the repository, including `.github`, `.config`, and the other dotfiles. Git or GitHub Desktop preserves the directory structure and hidden files.
3. Push to `main` or `master`. The build starts under **Actions → Build Ludus**. Pull requests and tags beginning with `v` also trigger the workflow.
4. After the build succeeds, download `ludus-release-…` under **Artifacts**. You can also use **Run workflow** and enter the desired version.
5. Under **Releases → Draft a new release**, choose or create a tag such as `v0.1.0`. Attach both portable archives and `SHA256SUMS`. Attach the source ZIP if needed, then publish the release.

The workflow has read access to repository contents and uploads build artifacts. Publish GitHub releases separately. The checks run on an Ubuntu runner. [GitHub Actions for .NET](https://docs.github.com/en/actions/tutorials/build-and-test-code/net)

<a name="installation-in-einem-debian-lxc"></a>

## Install on Debian LXC

Use the source checkout and `install-lxc.sh` to set up the service account, paths, and systemd automatically. You can clone the published repository with Git. The installer builds the selected source checkout.

Use a portable archive for an existing service or to start Ludus manually. Extract it into an empty application directory, install ASP.NET Core Runtime 10, and run Ludus as a user with access to the configured data paths.

```bash
export ASPNETCORE_ENVIRONMENT=Production
export ASPNETCORE_URLS=http://0.0.0.0:8080
export Ludus__ConfigDirectory=/config
export Ludus__DownloadDirectory=/data/downloads
export Ludus__RomDirectory=/data/roms
dotnet Ludus.Api.dll
```

Prepare the data directories before starting Ludus. Manage systemd separately for a manual installation. Before updating an existing service, make a backup and stop the service. Keep the database and keyring outside the application directory. Verify database compatibility before opening a migrated database with an older release.

Existing accounts keep their usernames and password hashes. For a legacy API-key-only database or local account recovery, stop the service and set the account interactively.

```bash
systemctl stop ludus
/opt/ludus/current/Ludus.Api account set
systemctl start ludus
```

For a portable archive with the `Ludus__*` environment variables configured, run `dotnet Ludus.Api.dll account set` instead. Legacy API-key-only instances require local account setup. Existing `X-Api-Key` integrations remain active.

On Linux, put all three downloaded archives next to `SHA256SUMS` and run `sha256sum --check SHA256SUMS`. In PowerShell, use `Get-FileHash -Algorithm SHA256` to obtain the values for comparison.
