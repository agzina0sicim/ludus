# Ludus

Ludus verwaltet deine ROM-Bibliothek auf einem eigenen Server, prüft ROMs und Disc-Images gegen DAT-Kataloge und importiert passende Releases nach deinen Qualitätsregeln.

[![Build Ludus](https://github.com/agzina0sicim/ludus/actions/workflows/build.yml/badge.svg?branch=main)](https://github.com/agzina0sicim/ludus/actions/workflows/build.yml?query=branch%3Amain)

[Quickstart](#quickstart) · [Architektur](#architektur) · [Tests](#entwicklung-und-tests) · [Dokumentation](#dokumentation)

## Überblick

- **Bestehende Bibliothek prüfen.** Scanne Root Folders, überprüfe geplante Änderungen pro Datei und finde Dubletten oder unvollständige Disc-Sets im Audit.
- **ROM-Inhalte verifizieren.** Gleiche unterstützte Dateien und ZIP-/7z-Inhalte mit Logiqx-DATs ab. Dateihash, Containerprüfung, DAT-Treffer und spätere Inhaltsänderungen bleiben nachvollziehbar.
- **Downloads steuern.** Bewerte Releases nach Plattform, Region und Custom Formats. Suche über Torznab/Newznab oder Prowlarr und übergib ausgewählte Releases an qBittorrent, Transmission oder SABnzbd.
- **Importe kontrollieren.** Prüfe erkannte Dateien vor dem manuellen Import. Ludus importiert zusammengehörige Disc-Tracks, erzeugt bei Bedarf M3U-Playlists und legt ersetzte Dateien im Recycling Bin ab.
- **Metadaten und Betrieb im Blick behalten.** Ergänze Spielinformationen und Cover über IGDB oder ScreenScraper. Status, Laufberichte, Backups und Diagnosen stehen in der Weboberfläche bereit.

## Quickstart

### 1. Mit Docker Compose starten

Vorausgesetzt sind ein Linux-Host mit Docker Engine und Compose v2 mit `--wait`, Git, curl und ein Benutzer mit Zugriff auf Docker und einer UID und GID größer als null. Führe die Befehle in Bash für einen neuen Checkout aus. Port `8080` muss frei sein.

```bash
git clone https://github.com/agzina0sicim/ludus.git
cd ludus
mkdir -p data/config data/downloads data/roms
printf 'PUID=%s\nPGID=%s\n' "$(id -u)" "$(id -g)" > .env
docker compose up --build --wait
curl --fail --silent --show-error http://127.0.0.1:8080/api/v1/system/status
```

Der Healthcheck liefert `{"status":"ok"}`. Die Standardkonfiguration bindet die Weboberfläche an `127.0.0.1:8080`. Weitere Optionen stehen in [`.env.example`](.env.example). Für [Hardlinks über einen gemeinsamen Mount](docs/operations.md#empfohlen-gemeinsames-medienverzeichnis) und [native Debian-LXC-Installationen](docs/operations.md#proxmox-natives-debian-lxc) gibt es eigene Anleitungen.

### 2. Die erste Bibliothek scannen

1. Öffne [Ludus auf Port 8080](http://127.0.0.1:8080) und lege ein Administratorkonto mit mindestens zwölf Zeichen im Passwort an.
2. Lege eine eigene `.nes`-Datei in `data/roms/`. Ludus richtet dafür automatisch den Root Folder **ROMs** unter `/roms` ein. Weitere Wurzeln findest du unter **Settings → Media management → Root Folders**.
3. Öffne **Library → Scan** und starte **Preview scan**. Prüfe den Bericht und bestätige mit **Apply changes**. **Platform scope** begrenzt den Scan. **Assign ambiguous files to** hilft bei neuen Dateien mit mehreren möglichen Plattformen. Falls sich der Bestand seit der Vorschau geändert hat, erstelle eine neue Vorschau.
4. Lade bei Bedarf unter **Settings → DAT Files** eine Logiqx-XML-DAT für die passende Plattform hoch und scanne erneut. **Audit** in der Bibliothek zeigt Duplikate, Dateikonflikte und Laufberichte. **Audit** in den Spieldetails zeigt Disc-Sets und die DAT-Abdeckung.

Für Downloads richtest du anschließend **Indexers**, **Download clients** und plattformbezogene **Profiles** ein. Die [Anleitung für Indexer und Download-Clients](docs/operations.md#prowlarr-und-jackett) beschreibt den vollständigen Ablauf.

### 3. Dieselbe Vorschau per CLI erzeugen und per API abrufen

Öffne **Settings → General & security → Security** und wähle bei **API Key** den Button **Show API key**. Führe den Block im selben Checkout aus. Die Eingabe des Schlüssels bleibt im Terminal verdeckt.

```bash
read -r -s -p 'Ludus API-Key: ' LUDUS_API_KEY
printf '\n'
export LUDUS_API_KEY

docker compose exec -T -e LUDUS_API_KEY ludus \
  dotnet /app/Ludus.Api.dll library scan --dry-run --json

read -r -p 'Vorschau-ID aus run.id: ' preview_id
printf 'header = "X-Api-Key: %s"\n' "$LUDUS_API_KEY" |
  curl --fail --silent --show-error --config - \
    "http://127.0.0.1:8080/api/v1/system/library/runs/$preview_id"

unset LUDUS_API_KEY
```

Die CLI wartet auf `PreviewReady` und gibt `run` und `items` als JSON aus. `run.id` identifiziert die Vorschau. Du kannst sie unter **Library audit → Run history** öffnen. Über die CLI übernimmt `library apply --preview` die geprüfte Vorschau anhand dieser ID. Das [Betriebshandbuch](docs/operations.md#dat-verifikation-importe-und-benennung) enthält weitere CLI-Beispiele.

## Architektur

| Bereich | Aufgabe |
| --- | --- |
| [Weboberfläche und API](src/Ludus.Api/Features/LibraryRunsController.cs) | React und die CLI nutzen dieselbe versionierte REST-API unter `/api/v1`. SignalR liefert Fortschritt und Status an die Weboberfläche. |
| [Scan und Medienprüfung](src/Ludus.Infrastructure/Library/LibraryScanner.cs) | Der Scan inventarisiert die Roots. Header und DAT-Treffer helfen bei der Zuordnung. Gespeicherte Prüfsummen beschleunigen Folgescans. |
| [Suche und Import](src/Ludus.Infrastructure/Imports/ImportService.cs) | Profile bewerten Releases. Der Import prüft Downloads und Ziele, sichert ersetzte Dateien und nutzt ein Journal für den Wiederanlauf. |
| [Daten und Laufberichte](src/Ludus.Infrastructure/Operations/LibraryRuns.cs) | ASP.NET Core und EF Core 10 speichern Konfiguration und Bibliothek in SQLite im WAL-Modus. Die Laufberichte liegen unter `LibraryRuns` im Konfigurationsverzeichnis. |

## Entwicklung und Tests

Für Builds aus dem Checkout brauchst du das [.NET SDK 10](global.json), [Node.js](frontend/package.json) ab 22.12 und npm. Docker und CI verwenden Node 24. Führe die folgenden Befehle im Repository-Stamm aus.

```bash
dotnet restore src/Ludus.sln --locked-mode
dotnet build src/Ludus.sln -c Release --no-restore
dotnet test src/Ludus.sln -c Release --no-build --no-restore
npm --prefix frontend ci
npm --prefix frontend test
npm --prefix frontend run build
```

Die Backend-Tests decken unter anderem DAT-Matching, Scan-Vorschau, beschädigte Medien, Import-Upgrades und SQLite-Migrationen ab. Die Frontend-Tests prüfen UI-Abläufe und Live-Rückmeldungen. Der [Entwicklungs- und Playwright-Leitfaden](docs/step-5.md) zeigt den lokalen Start und Browser-Tests gegen eine isolierte Instanz. Der [CI-Workflow](.github/workflows/build.yml) prüft zusätzlich den LXC-Installer und erstellt Build-Artefakte.

## Dokumentation

| Thema | Einstieg |
| --- | --- |
| Installation, Rechte, Netz und Updates | [Betriebshandbuch](docs/operations.md) · [LXC-Fehlerdiagnose](docs/lxc-build-environment.md) |
| Dateipfade, Download-Handling und Recovery | [Importe und Worker](docs/step-3.md) |
| API, Authentifizierung und Metadaten | [API- und Sicherheitsdokumentation](docs/step-4.md) |
| Paketbau und Veröffentlichung | [Release-Builds](docs/releases.md) |
| Projektaufteilung und Datenmodell | [Architekturdetails](docs/architecture.md) |

### Sicherungen, Restore und Updates

Das Betriebshandbuch beschreibt [Backups, Wiederherstellung und Updates für Docker und LXC](docs/operations.md#sicherungen-restore-und-updates).

## Grenzen

- **DAT-Verifikation** setzt einen passenden, aktivierten Katalog voraus. **Full verification** liest auch Dateien mit unveränderten Zeitstempeln und gleicher Größe erneut.
- **CHD und RVZ** benötigen für die vertiefte Prüfung `chdman` beziehungsweise `dolphin-tool` im Dienst. RVZ benötigt Platz für das rekonstruierte ISO auf dem Konfigurationsvolume. CHDs mit erforderlicher Parent-Datei erhalten einen eingeschränkten Prüfstatus.
- **Automatische Importe** verarbeiten nur von Ludus registrierte Aufträge in der Kategorie beziehungsweise mit dem Label `ludus`. Für vorhandene Dateien ist der Bibliotheksscan der Einstieg.
- **Anwendungssicherungen** umfassen Datenbank, Konfiguration und Schlüssel. ROMs und Downloads brauchen eine eigene Sicherung.

## Mitwirken und Lizenz

Beschreibe Fehler in den [GitHub Issues](https://github.com/agzina0sicim/ludus/issues) mit Version oder Commit, Plattform, Installationsart und Schritten zur Reproduktion. Entferne API-Schlüssel und andere Zugangsdaten aus Logs. Führe vor einem Pull Request die betroffenen Tests aus und nutze für Medien-Regressionen synthetische Dateien.

Eine projektweite Lizenzdatei fehlt in diesem Checkout. Für die eingebundene [Schrift](frontend/public/fonts/bricolage-grotesque-OFL.txt) und die [7z-Testdatei](tests/Ludus.Infrastructure.Tests/Fixtures/SharpCompress.LICENSE.txt) liegen eigene Lizenzhinweise vor.

Die Abschlussprüfung vom 27.11.2026 umfasst erfolgreiche Backend- und Frontend-Produktionsbuilds, 146 Backend-Tests, 12 Frontend-Tests und 8 Browser-Abläufe gegen eine isolierte Produktionsinstanz. Formatprüfung und EF-Modellabgleich sind erfolgreich; die vorhandenen 56 Installer-Prüfungen bleiben unverändert. Live-Integrationen brauchen eigene Credentials. Ein echter Proxmox-LXC-/Linux-systemd-Installationslauf und ein Docker-Image-Build wurden in der vorhandenen Windows-Entwicklungsumgebung nicht durchgeführt.
