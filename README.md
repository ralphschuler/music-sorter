# Music Sorter
Music-library sorting for Windows x64, macOS Apple Silicon and Linux x64/ARM64. The app uses .NET 11 and Avalonia and does not require a server.

## Workflow
1. Create or open a named profile. Setup uses two steps: choose one or more input folders and one separate output folder, then choose the path pattern and save. For example: `{artistInitial}/{artist}/{year}/{title}`.
2. Open the profile to see its local index. While the profile is open, file changes refresh the index, hashes, local tags and available fingerprints in the background.
3. Use **Start sorting** to copy the current indexed tracks. Review uncertain matches separately if useful; skipping review does not discard variants. An exact duplicate is not copied a second time.

Naming templates support `{bpm}`, `{album}`, `{isrc}` and ID3v2 fields by frame ID, e.g. `{id3:TBPM}`, `{id3:TKEY}`, `{id3:COMM}` or `{id3:TXXX:MOOD}`. Frame IDs and descriptions are matched without case sensitivity. Repeated distinct values are joined with ` + `; absent values display as `Unknown`. Embedded artwork, arbitrary binary payloads, and frames without a supported string representation are not serialized into paths. A BPM tag is read, not estimated from audio. Tag values cannot add directories.

Existing destination files are never overwritten and original music is not deleted or retagged. A reviewed tag suggestion changes only the exported copy. The live index scans locally only. Starting a sort enables online metadata enrichment by default; uncheck the option to sort completely offline. The sort can fill missing tags even when existing tags already satisfy its naming pattern. No tag is overwritten and only staged, verified copies are published.

| What matches | Result |
| --- | --- |
| Original-file SHA-256 | One copy in this export; other byte-identical entries are skipped. |
| Normalized artist and title, different SHA-256 | Keep distinct files with unique paths, and flag the group as variants. |
| Audio fingerprint, different SHA-256 | A possible audio match, never permission to discard a file. |

### Online tag enrichment

MusicBrainz recording metadata and the optional AcoustID fingerprint identify the recording; existing artist/title, duration and recording identifiers must not conflict. Deezer can contribute album and BPM only when its recording shares the verified ISRC and exact artist/title with compatible duration. Discogs can contribute a non-conflicting genre only for an identified recording, verified release title and matching track/duration; it requires `DISCOGS_API_TOKEN`. AcoustID requires `ACOUSTID_API_KEY`; third-party availability and API terms apply. MusicBrainz, Deezer and Discogs receive limited catalog search fields, not file paths or audio. AcoustID receives the local fingerprint and duration, not audio. No audio is uploaded. Provider timeouts, missing credentials and ambiguous matches are not treated as positive evidence. Artwork and arbitrary provider payloads are not written. See the [Deezer API](https://developers.deezer.com/) and [Discogs API terms](https://support.discogs.com/hc/en-us/articles/360009334593-API-Terms-of-Use).

A local fingerprint is computed by the separate Chromaprint `fpcalc` executable and may be stored with the index. Set `MUSIC_SORTER_FPCALC` to its absolute path when it is not available on PATH. Use the official [Chromaprint releases](https://github.com/acoustid/chromaprint/releases) for the target CPU and OS. Local fingerprint calculation does not contact an online service. The index never uploads audio; the separate sort-time option is shown before sorting. The manually reviewed lookup remains available; [MusicBrainz](https://musicbrainz.org/doc/MusicBrainz_API) uses search metadata, and [AcoustID](https://acoustid.org/webservice) uses a fingerprint and duration. No provider match is proof that two files are interchangeable. AcoustID's free service is noncommercial only.

## Build and test

```sh
dotnet restore MusicSorter.slnx
dotnet build MusicSorter.slnx --no-restore
dotnet run --project tests/MusicSorter.Smoke --no-build
dotnet run --project src/MusicSorter.Desktop --no-build
```

On the development Mac, `./scripts/run-mac.sh` uses the locally isolated SDK and fingerprint helper when present. Add `-- --fingerprint` to the smoke test command to also exercise the local helper. The tests generate synthetic audio in a temporary directory; they never scan a real music library.

For release packaging on Windows:

```powershell
dotnet publish src/MusicSorter.Desktop -c Release -r win-x64 --self-contained true
```

## Licensed-file smoke test

The optional end-to-end test accepts a locally prepared JSON array of four or five licensed audio files with `Path`, `Artist`, and `Title`. It needs FFmpeg and Chromaprint `fpcalc`. Run `dotnet run --project tests/MusicSorter.Smoke -- --licensed-fixtures fixtures/manifest.json`. On macOS use a canonical temporary path, such as `TMPDIR=/private/tmp`. Add `--live-lookup` only when sending the public fixture artist/title to MusicBrainz and, if an official AcoustID key is configured, its fingerprint and duration to AcoustID is appropriate. Audio files are never sent or checked into Git.

## Release workflow

Open feature PRs against `next`. After a merge, GitHub builds/tests both desktop
archives and publishes a pre-release for the exact `next` commit. A successful
pre-release opens or refreshes one PR from `next` to `main`, with the changelog
and the exact download link. Review that build, then use **Create a merge commit**
on the promotion PR. This is one integration commit on the first-parent history
of `main`, retaining ancestry so that the next promotion only contains new work.
Feature PRs may still be squash-merged into `next`.

The stable workflow checks the actual merge commit and exact pre-release before
packaging. Pushing a tag, pushing directly to `main`, and merging a different
branch do not publish a stable release. Do not delete the `next` branch after promotion.

One-time repository setup:

- Enable **Allow GitHub Actions to create and approve pull requests** to use the
  built-in workflow token. This workflow does not approve or merge anything.
  If PR-triggered checks must run without an approval, optionally set
  `PROMOTION_TOKEN` to a fine-grained token scoped to this repository with
  Contents read and Pull requests read/write. Do not use a broad account token.
- Protect `main`: require a pull request, require the GitHub Actions status
  contexts `promotion/source` and `promotion/pre-release`, disable bypass,
  and allow only merge commits for `main`. These contexts appear as soon
  as a valid promotion and its next pre-release have each run. Enable merge
  commits at the repository level; keep squash enabled for feature PRs.
  Protect `next` against deletion, and optionally require its feature PR builds.
- For initial rollout, merge the setup PR into `next` first, then merge its
  genuine promotion into `main`. The branch-policy workflow is in effect once
  it reaches `main`. Enable the required checks only after they can report,
  to avoid locking the bootstrap promotion.

## Linux

Use a glibc desktop such as Ubuntu 24.04 with X11 or XWayland. The archive
includes .NET 11. Keep the extracted files together. No FUSE or system SDK
is needed. Minimal desktops need [Avalonia X11 libraries](https://docs.avaloniaui.net/docs/deployment/docker),
fonts, [native .NET dependencies](https://learn.microsoft.com/en-us/dotnet/core/install/linux-ubuntu-install)
and xdg-utils to open browser links. Chromaprint is optional and separate.

Run `uname -m`. Download **music-sorter-linux-x64.tar.gz** for x86_64 or
**music-sorter-linux-arm64.tar.gz** for aarch64, plus **SHA256SUMS.txt**
from the [same stable release](https://github.com/ralphschuler/music-sorter/releases/latest).
In that directory run the following commands (replace x64 with arm64 for aarch64).

```bash
file=music-sorter-linux-x64.tar.gz
grep -F "  $file" SHA256SUMS.txt | sha256sum --check - &&
  mkdir music-sorter-new &&
  tar -xzf "$file" -C music-sorter-new &&
  ./music-sorter-new/MusicSorter/MusicSorter
```

These archives are unsigned. Checksums detect corruption. Stable builds offer
the matching browser download under **Profiles → Updates**. Close the old app
and repeat the steps in a fresh directory. Linux has no in-place installer.

Avalonia Desktop and Velopack use MIT licenses. TagLibSharp 2.3.0 is a separate,
replaceable DLL under LGPL-2.1-only ([source](https://github.com/mono/taglib-sharp/tree/TaglibSharp-2.3.0.0)).
Third-party licenses do not grant a license to the application itself.

## Desktop updates

Stable desktop builds check the public GitHub release feed on launch. Use
**Profiles → Updates** to check again. Drafts, pre-releases, unsupported
platforms and downgrades are excluded. The app does not download or install
anything at startup. Portable ZIP installs open the official release in the
system browser; replace your copy manually. Saved profiles and tag caches live
outside the installed program.

For a signed Velopack installation, **Install and restart** downloads a full
update, checks that the package ID, version, SHA-256 and byte length match the
published release asset, and asks the installed updater to apply it. The app
will not use unsigned portable packages for in-place updates. Install the
platform's signed installer once when it is offered. Windows and Apple Silicon
use separate package IDs and feeds. No signing bypass or administrator access
is requested by this app.

### Release signing configuration (optional, stable only)

Enable a platform only after trusted signing is set up. Store keys in GitHub
Actions secrets, not in this repo or a chat. Existing unsigned ZIPs and the
browser fallback remain available without these settings.

- Windows: set repository Actions variable `SIGNED_UPDATES_WINDOWS=true` and
  provide `UPDATE_WINDOWS_CERT_BASE64` and `UPDATE_WINDOWS_CERT_PASSWORD` for a
  trusted code-signing PFX supported by SignTool and the runner. The workflow
  checks the installer's Authenticode signature before upload.
- macOS: set `SIGNED_UPDATES_MACOS=true`. Set `UPDATE_MAC_APP_IDENTITY` and
  `UPDATE_MAC_INSTALLER_IDENTITY` to the Developer ID Application and Installer
  identities. Provide Actions secrets `UPDATE_MAC_APP_CERT_BASE64`,
  `UPDATE_MAC_INSTALLER_CERT_BASE64`, `UPDATE_MAC_CERT_PASSWORD`,
  `UPDATE_MAC_NOTARY_KEY_BASE64`, `UPDATE_MAC_NOTARY_KEY_ID` and
  `UPDATE_MAC_NOTARY_ISSUER`. Both P12 exports use the configured password.
  The workflow checks the package signature and notarization staple before upload.
- Test an install and a second signed release update on each platform before
  relying on the signed path. No signing credential is supplied by the code.
  See [Velopack signing](https://docs.velopack.io/packaging/signing).
