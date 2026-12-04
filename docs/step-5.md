<a name="schritt-5--react-oberfläche"></a>

# Step 5 — React web interface

The UI uses React, TypeScript, React Router, Vite, Tailwind CSS, and the SignalR JavaScript client. It works against the APIs from Step 4. The Docker build copies `frontend/dist` to `wwwroot`.

<a name="ansichten"></a>

## Views

| Route | Features |
| --- | --- |
| `/` | Poster and table views, search, platform/root/status/DAT filters, server-side pagination, and targeted library scans |
| `/add` | Debounced metadata search, IGDB/ScreenScraper/platform default, manual entry, root folder, profile, and monitoring |
| `/games/:id` | Metadata and covers, base/update/DLC files, hashes, DAT status, signed ROM downloads, history, and interactive search with expandable rejection reasons |
| `/activity` | Live queue with progress, speed, ETA, and job removal |
| `/activity/history` | Paginated event history |
| `/activity/blocklist` | Permanent blocks and cooldowns, with removal |
| `/settings/media` | Root folders, naming template, hardlinks, recycling, archive limits, platforms, and monitoring for associated games |
| `/settings/dat` | DAT upload per platform, enable, disable, and remove |
| `/settings/profiles` | Platform-specific profiles, minimum score, upgrade cutoff, regions, exclusions, and format weights |
| `/settings/formats` | Reusable custom formats with rule editor |
| `/settings/indexers` | Torznab/Newznab, minimum age, maximum size, RSS interval, categories, protocol, credentials, and connection testing |
| `/settings/clients` | qBittorrent, Transmission, SABnzbd, Completed Download Handling, separate replacement search controls, the `ludus` category, cleanup, and Remote Path Mappings |
| `/settings/metadata` | Preferred metadata language, encrypted provider credentials, cache duration, connection testing, and system ID list |
| `/settings/connect` | Multiple Discord, Gotify, Telegram, or generic webhooks with event selection and test messages |
| `/settings/ui` | Short and long date formats and time format |
| `/settings/general` | General settings, Forms and Basic sign-in, trusted proxy networks, and viewing or resetting the integration API key |
| `/system` | System information and health warnings |
| `/system/tasks` | Enable, disable, or manually run tasks and view their history |
| `/system/backups` | Create, download, validate and import, delete, or stage backups for restore |
| `/system/logs` | File, level, and text filters, optional refresh, and a sanitized diagnostics ZIP |

The UI is in English. Set the preferred language for game metadata under **Metadata**. Release names, provider names, and original log entries display as supplied.

<a name="anmeldung-und-secrets"></a>

## Sign-in and secrets

- At first start, the setup form creates an administrator account from a username, password, and confirmation. Forms authentication uses the Ludus page and an HttpOnly cookie. Enable Basic authentication later in the security settings to use the browser's native prompt. External integrations send the API key as `X-Api-Key`.
- Legacy API-key-only installations require local setup. Stop the service and run `Ludus.Api account set` interactively.
- Write requests include a CSRF header. The UI refreshes the token after sign-in or key rotation. Failed writes require a deliberate retry.
- Keep a stored secret with `null`, replace it with a new value, or clear it with `""`. The server reports whether a secret is configured.
- Forms send only fields defined by the request contract. The UI keeps IDs, version data, and other read-only database fields out of updates.
- Cover images and ROM downloads use short-lived signed URLs. The UI loads covers on demand and renews expiring links. Media URLs and image tags use these signed links.
- Security changes revoke sessions. SignalR reconnects after sign-in. API key rotation requires a fresh browser sign-in and updated credentials for external integrations.
- Removal and restore actions require confirmation. Webhook tests send a real message. Connection tests use the saved configuration.

<a name="echtzeit-und-fehlerbehandlung"></a>

## Live updates and error handling

The browser connects to `/hubs/activity` with the session cookie and a CSRF header during negotiation. Queue, import, RSS, task, health, and scan events refresh the relevant views. The client reconnects after a disconnection. Polling supplements live updates.

The UI cancels in-flight reads when the view or search parameters change so late responses cannot overwrite newer results. Dialogs display API errors and stay open for correction. Expired sessions redirect to sign-in.

On small screens, the sidebar traps keyboard focus, closes with Escape, and makes the background inactive. Form labels and help text are associated separately. Native dialogs, visible focus indicators, and reduced motion support keyboard use.

<a name="lokale-entwicklung"></a>

## Local development

To enable the browser annotation overlay, start the API with
`ASPNETCORE_ENVIRONMENT=Development` and `Ludus__EnableBrowserAnnotations=true`.
Production keeps inline style elements blocked.

Install the .NET 10 SDK and Node.js 22.12 or later. The Dockerfile uses Node.js 24.

Start the backend from the repository root.

```powershell
$env:DOTNET_CLI_HOME = Join-Path $PWD '.local/dotnet'
dotnet run --project src/Ludus.Api -c Release --no-launch-profile --urls http://127.0.0.1:8080
```

In a second terminal, start the frontend.

```powershell
npm.cmd --prefix frontend ci
npm.cmd --prefix frontend run dev
```

The UI is available at `http://127.0.0.1:5173` by default. Vite proxies `/api` and `/hubs` to port 8080, including WebSocket traffic. It preserves the original host so origin and CSRF checks work in development. On Linux, use `npm` in place of `npm.cmd`.

To check the production build locally, serve it from ASP.NET Core.

```powershell
npm.cmd --prefix frontend run build
$env:ASPNETCORE_WEBROOT = Join-Path $PWD 'frontend/dist'
dotnet run --project src/Ludus.Api -c Release --no-launch-profile --urls http://127.0.0.1:8080
```

ASP.NET Core provides the SPA fallback and security headers for this setup. Use the backend process for API requests.

<a name="prüfungen"></a>

## Tests

```powershell
npm.cmd --prefix frontend run format:check
npm.cmd --prefix frontend test
npm.cmd --prefix frontend run build
dotnet build src/Ludus.sln -c Release --no-restore
dotnet test src/Ludus.sln -c Release --no-build --no-restore
dotnet tool run dotnet-ef migrations has-pending-model-changes --project src/Ludus.Infrastructure --startup-project src/Ludus.Api --configuration Release --no-build
```

Frontend tests cover CSRF token changes, concurrent initialization, session expiry, write retry behavior, safe uploads and media URLs, secret payloads, select labels, rejected releases, and stale search responses.

Playwright tests edit configuration and create synthetic ROM fixtures and matching checksums. Run them against a dedicated test instance and library.

Start the isolated instance before running the browser tests.

```powershell
$env:DOTNET_CLI_HOME = Join-Path $PWD '.local/dotnet'
$env:Ludus__ConfigDirectory = Join-Path $PWD '.local/frontend-qa/config'
$env:Ludus__DownloadDirectory = Join-Path $PWD '.local/frontend-qa/downloads'
$env:Ludus__RomDirectory = Join-Path $PWD '.local/frontend-qa/roms'
$env:ASPNETCORE_WEBROOT = Join-Path $PWD 'frontend/dist'
New-Item -ItemType Directory -Force -Path $env:Ludus__DownloadDirectory, $env:Ludus__RomDirectory | Out-Null
dotnet run --project src/Ludus.Api -c Release --no-build --no-launch-profile --urls http://127.0.0.1:8080
```

Run the tests in a second terminal from the repository root.

```powershell
$env:LUDUS_E2E_DIRECTORY = Join-Path $PWD '.local/frontend-qa'
$env:LUDUS_E2E_URL = 'http://127.0.0.1:8080'
$env:LUDUS_E2E_BROWSER = 'msedge'
npm.cmd --prefix frontend run test:e2e
```

The default browser is locally installed Edge. To use Chromium, run `npx playwright install chromium` in the frontend directory and set `LUDUS_E2E_BROWSER=chromium`. Screenshots go to `.local/frontend-e2e-results`. Traces, video, and automatic failure screenshots are disabled to protect credential fields.

Browser coverage includes Forms sign-in, SignalR, game management, DAT import and scanning, checksums, signed ROM downloads, settings and library views, custom formats and scores, German and English metadata, mobile navigation, backup creation/download/import, diagnostics export, and API key rotation.

At the November 27, 2026 verification checkpoint, 12 frontend tests, 8 Playwright workflows, and 146 backend tests passed. The TypeScript/Vite production build and format check passed. The .NET release build finished without warnings or errors, and the EF model matched the latest migration. Browser tests used an isolated production instance and checked desktop and mobile layouts, initial account setup, Forms sign-in, SignalR, profiles and formats, UI routes, and the live date preview.

External providers, indexers, download clients, and webhooks require their own credentials. Browser tests exercise the local application. The restore dialog calls the validated endpoint from Step 4. To finish a restore, restart Ludus through Docker or systemd or start it manually.

See [Step 6](step-6.md) for Proxmox LXC installation and verification.
