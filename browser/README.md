# Music Sorter in the browser

From this directory use Node 24, `npm ci --ignore-scripts` and `npm run build`.
The existing Pages job packages site/app with the download site on the existing deployment triggers.
For manual testing serve site/ over trusted HTTPS and follow **Web app**. HTTP localhost is intentionally rejected.
No server processing, bundled API keys, CDN, worker service or telemetry. The artifact includes the tag parser and streaming SHA-256.

* Desktop Chrome and Edge require matching User-Agent Client Hints, secure HTTPS and showDirectoryPicker. Privacy settings can hide the brand. Browser identity cannot be authenticated. Unsupported clients get a desktop link.
* Add disjoint read-only inputs and a separate writable output. Rescan after changes. Folder grants and scan results are session-only. Saved templates use origin-local storage, separate from desktop profiles.
* Scan recursively, review destinations and copy. SHA-256 deduplication is per scan. Artist/title groups use NFKC, whitespace folding and uppercase, retaining different hashes. Variants use a 12-digit hash suffix. No existing library reconciliation. Tag coverage depends on music-metadata. Unreadable tags fall back to Unknown. Use {filename} for untagged collections.
* Each run creates a fresh UUID subdirectory and checks for collisions before writing. Keep the destination private and idle. The browser has no atomic create-if-absent guarantee against another process racing a write. Errors stop the run and may leave partial files in that new folder. Verify before discarding anything.
* Large collections can slow the preview. No watcher, external fpcalc process, tag editing or external metadata lookup (cross-origin restrictions and no client secrets).
* This is an independent JS adapter and planner. Desktop SortEngine depends on System.IO paths, file moves and native filesystem checks. [Avalonia WebAssembly](https://docs.avaloniaui.net/docs/platform-specific-guides/webassembly) would still need a handle-based I/O layer for [Chromium folder access](https://developer.chrome.com/docs/capabilities/web-apis/file-system-access). Keep planner tests aligned when changing desktop rules.

After building, run `npx playwright install chromium --only-shell` and `npm test` (or set CHROMIUM to a local executable). Tests use synthetic ID3 fixtures, an intercepted HTTPS origin, a test brand and picker returning real browser-private filesystem handles. Native picker prompts, actual Chrome/Edge builds, external drives, symlinks and deployed Pages require manual validation. In each browser test cancellation, nested folders, denied output, a changed source, repeated exports and byte comparisons. Also check the download link in Safari and Firefox.

**Settings → AcoustID key** saves, replaces or deletes your own application key in localStorage. It is plaintext accessible to scripts across the same origin, including other projects hosted there. Clearing site data removes it. No online lookup or validation is performed and the key is never sent or included in templates.
