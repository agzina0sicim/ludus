<a name="schritt-2--releases-dat-verifikation-scoring-und-indexer"></a>

# Step 2 — Releases, DAT verification, scoring, and indexers

This document describes the Step 2 implementation. `AddInfrastructure` registers the components using the existing NuGet dependencies and database schema. Steps 3 and 4 cover controllers, periodic RSS workers, and download submission.

<a name="einstiegspunkte"></a>

## Entry points

| Component | File or contract | Responsibility |
|---|---|---|
| Release parser | `Ludus.Application/Releases/ReleaseParser.cs` | Title, regions, languages, revision, disc, status, serial number, and Switch identity |
| Custom formats | `Ludus.Application/Profiles/CustomFormatEvaluator.cs` | All/Any, required conditions, negation, regular expressions, and numeric version comparison |
| Scoring and decisions | `Ludus.Application/Profiles/ReleaseScoringEngine.cs` | Score contributions, cutoff, existing files, blocks, and rejection reasons |
| DAT reader | `Ludus.Infrastructure/Verification/LogiqxDatReader.cs` | Streaming reader for Logiqx ROM records |
| DAT import | `IDatImporter` | Transactional import per platform, deduplicated by SHA-256 |
| File hashes | `IFileHasher` | CRC32/IEEE, MD5, and SHA1 in one sequential pass |
| DAT matching | `IDatVerifier` | All available checksums, scoped by platform and dump status |
| Indexer transport | `IIndexerClient` / `TorznabClient` | Capabilities, search, RSS, bounded responses, and sanitized errors |
| Interactive search | `IInteractiveSearch` | Search enabled indexers, paginate, score, and return the full result list |

The application layer is independent of EF and HTTP. DAT import, verification, and interactive search use separate DbContext instances from a scoped factory. Clearing the change tracker during import affects only that import.

<a name="parsing-und-identität"></a>

## Parsing and identity

The parser removes known metadata tags and PlayStation serials from the search title and preserves unfamiliar title qualifiers such as `(Special Edition)`. It normalizes serials such as `SLUS_123.45`, `CUSA12345`, and `PPSA-12345`. Regions and languages can contain multiple values. `[!]` is a filename tag. DAT verification comes from matching checksums. The parser also recognizes numbered beta and demo tags, translations, hacks, and disc numbers. Title comparisons normalize trailing articles and preserve sequel numbers. Stable identities take precedence over titles when matching games.

The parser treats Switch IDs as 64-bit values in the application range. Within a block bounded by `0x1FFF`, `0x0000` identifies the base game, `0x0800` the update, and values above `0x1000` DLC. `id & ~0x1FFF` returns the base ID. This handles DLC IDs ending in `800` correctly. Program sub-IDs and the DLC base address alone are excluded from standalone DLC matches. Conflicting tags or multiple distinct title IDs produce rejection reasons.

This stage identifies releases from their names. Content inspection is separate. Name matching needs only the supplied release metadata.

<a name="dat-import-und-abgleich"></a>

## DAT import and matching

The importer accepts `<game>` and `<machine>` records and ROM entries with `crc`, `md5`, `sha1`, size, name, status, and merge references. It preserves the header name, description, version, and author. The upload's SHA-256 identifies duplicate imports for the same platform. `DatFile.Enabled` determines which imported catalogs participate in matching.

Uploads are spooled to an automatically removed temporary file in the configuration directory. The limits are 128 MiB, 250,000 games, and one million ROM entries. The XML reader processes one game at a time. The importer writes batches of 100 games inside one transaction, so an error at the end rolls back earlier batches. The reader ignores external DTD declarations and disables XML resolution and custom entity expansion.

A raw ROM is `VerifiedGoodDump` when every available DAT checksum and the declared size match, the catalog supplies MD5 or SHA1, and the dump status is good. Results include all matching canonical names. CRC32 alone leaves a file unverified. Known bad dumps and conflicting checksums are `Modified`. Unknown dumps are `Unverified`. An expected canonical name can help detect a modified ROM. Matching considers enabled DATs for the selected platform.

At Step 2, the verifier hashed the file bytes. Payloads inside ZIP or CHD containers required a separate check, and the importer rejected Logiqx `<disk>` records whose hashes represented logical disks. The supported catalogs at this stage supplied No-Intro or Redump ROM entries, including multi-file ROM sets. The [current README](../README.md#overview) describes the newer archive and disc verification paths.

<a name="score-cutoff-und-ablehnungen"></a>

## Scoring, cutoff, and rejections

Each result includes its score, individual custom format contributions, and structured reasons with stable codes and English text. The engine considers regions, beta/demo/prototype flags, platform extensions, minimum score, update and DLC settings, identity, cooldowns, and permanent blocks. Automatic decisions respect monitoring. Interactive search is available for unmonitored games.

An existing release below the cutoff is eligible for replacement when upgrades are enabled and the incoming score is higher. Missing files are eligible for replacement. The engine matches base games, updates, individual DLC IDs, and disc numbers separately. A base game at the cutoff can still receive new DLC or a different missing disc. The engine uses the stored file score for comparisons.

Custom formats support All/Any, Required, and Negate. Numeric revisions are compared component by component, so 1.10 sorts above 1.2. Regular expressions have a 50 ms time limit. Invalid or slow rules and arithmetic overflow produce visible rejections.

## Torznab/Newznab

The client supports Prowlarr endpoints and Jackett paths, query encoding, `caps`, search text, categories, offset, and limit. RSS uses `t=search` without `q`. Capabilities are fetched before RSS and interactive search, and the client respects advertised limits. It reads both attribute namespaces, multiple category attributes, enclosure and magnet links, size, seeders, peers, and publication time.

Interactive search queries every indexer enabled for it. Failures are reported per indexer alongside successful partial results. The client processes at most 20 pages of up to 100 results per indexer. It reports reached limits, repeated pages, and incomplete pagination. Rejected releases stay visible with reasons such as missing download URLs, conflicting categories, malformed feed entries, or too few seeders.

HTTP requests have a 30-second budget including the response body and a 16 MiB limit on decompressed responses. Redirects and feed DTDs are disabled. HTTP client loggers are disabled for this client to keep indexer keys in query strings out of logs. HTTP and XML errors omit the source URL and server error text. HTTP 429 responses expose Retry-After.

Download URLs are protected immediately with Data Protection and excluded from JSON. Release IDs and fingerprints are hashed. GUIDs that might contain access tokens are masked in responses. Following download links is handled in the next step.

<a name="verifikation"></a>

## Verification

The xUnit suite uses real SQLite imports and HTTP tests with a controlled `HttpMessageHandler`. It covers known hash vectors, DAT rollback after earlier batches have been written, XXE protection, duplicate imports, disabled catalogs, parser edge cases, cutoffs, blocks, both feed namespaces, query encoding, pagination, partial failures, redaction, redirects, and response size limits.

Expanded testing found a shutdown race. The host now owns its logger and releases the process lock on `ApplicationStopped`, so file handles are released with the host.

```powershell
dotnet build src/Ludus.sln -c Release --no-restore
dotnet test src/Ludus.sln -c Release --no-restore
npm --prefix frontend run build
dotnet tool run dotnet-ef migrations has-pending-model-changes --project src/Ludus.Infrastructure --startup-project src/Ludus.Api --configuration Release --no-build
```

Live verification against private indexers requires configured endpoints and credentials. See later steps for REST routes and the web interface.

<a name="quellen"></a>

## References

- Capabilities, search, RSS, namespaces, categories, and pagination. [Torznab specification](https://torznab.github.io/spec-1.3-draft/torznab/Specification-v1.3.html)
- ROM and disk entries, headers, checksums, and dump status. [Logiqx format and DTD on SabreTools](https://github.com/SabreTools/SabreTools/wiki/Logiqx-XML)
- Application ID range. [Atmosphère](https://github.com/Atmosphere-NX/Atmosphere/blob/master/libraries/libstratosphere/include/stratosphere/ncm/ncm_content_meta_id.hpp)
- DLC base address relative to the application ID. [cargo-nx](https://github.com/aarch64-switch-rs/cargo-nx)
