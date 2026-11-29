# VI Mod Manager — v0.3 (Experimental)

Status: v0.3 release candidate — documentation, tests and local builds are ready for publication. This is the proposed release description, not a published release; no tag or GitHub Release has been created. The published download remains v0.2. See "Release readiness" below for the verification record.

## What's new in v0.3

### Safety and deployment

- **See the plan before anything is written.** Deploying a package now opens a compact plan showing every add and replace, the exact bytes to write and back up, conflict warnings, and advisory dependency/version notes. Deploy is disabled while a blocker exists (missing source, unsafe path, changed package, low disk space, read-only or running target process), so a blocked plan cannot touch the target folder.
- **Disk-space preflight.** Before a deploy, the app checks free space on the target volume for writes plus backups plus 64 MiB of headroom, and blocks with exact numbers if the volume is too full. This prevents half-finished deployments caused by a full disk.
- **Wrapper folders are stripped once.** Manifest-free ZIPs and folder imports whose files all live under one non-standard wrapper (for example `MyMod/scripts/plugin.dll`) now deploy to `scripts/plugin.dll` instead of `MyMod/scripts/plugin.dll`. Known game folders, multi-root archives, and packages containing a manifest are left alone.
- **Overlapping mods unload cleanly.** When two enabled packages claim the same destination, unloading the lower-priority one no longer fails on a hash mismatch. Its bytes are left to the winning package, and the true original is handed to that package so it restores the correct file when it is unloaded later.
- **Safer repeat deploys.** The UI plan reuses the cached digest for a fast preview, but the write path always hashes the whole archive again before touching the target. A same-size rewrite cannot slip past the integrity gate.
- **Cheaper large-file integrity.** Deployment and config snapshots are copied and fully SHA-256 hashed in one streaming pass; identical originals share one content-addressed backup blob, and unload prunes blobs no package references. A 70 GB asset is not read twice just to verify its backup.
- **Advisory dependency checks.** Manifest `requires`, `manager_version` and `game_version` declarations become warnings in the Library and pre-deploy plan. They never cause an install, download or script execution.
- **Bounded backup growth.** Each successful config resync removes the snapshot it superseded; pruning also sweeps any orphaned `transaction-*` files, while snapshots still referenced by a deployed package are retained for rollback.
- **New regression tests** cover plan byte accounting, full-disk refusal with zero writes, wrapper stripping, folder-import stripping, all three overlap-unload orders, manifest-free conflict detection, ID-based conflict resolution, and config snapshot pruning.

### Interface and workspace

- **Complete interface redesign** — a dark "Pink" design system (hot pink and violet by default) with layered surfaces, grouped sidebar navigation with an active rail, a refreshed header action bar, and animated page transitions. The logo container follows the same pink palette.
- **Command palette** — press **Ctrl+K** anywhere to search pages, packages and actions. `Ctrl+F` jumps to the library search, `Ctrl+D` and `F5` deploy the enabled queue, and `Ctrl+1…7` switch pages.
- **Tabbed settings hub** — Appearance, Behaviour, Imports & downloads, Storage & advanced, and About, with every control saving instantly.
- **Two-colour theming** — each of the 7 presets carries a primary and secondary accent driving gradients, glows and the hero canvas, with an option to flatten accents to a single colour.
- **Spacing density and readable headings** — comfortable or compact spacing across panels, cards, inputs and buttons; Bahnschrift headings with proper line-height headroom that scales with the text-size setting.
- **Less text, faster navigation** — page heroes, tagline badges, duplicate captions and the guarantees panel are gone. Pages show the controls and status you use; tooltips keep the useful one-line descriptions.
- **Target page** — the prose card is replaced by a live backups inventory plus read-only install hints: install count, file count, total size, newest backup, known executable names inside the chosen folder, and a visible guard status. The process/writability probe is cached until the folder changes or **Rescan** is pressed, so navigating pages no longer enumerates every running process.
- **Library** — package size on every card, a Sort control (load order, name, size), a Show file button that reveals the archive in Explorer, duplicate-package detection by SHA-256, and a one-line empty state. Dependency and version declarations appear as advisory notes.
- **Overlap reporting** — the conflict scan also covers manifest-free auto-deploy packages, identifies both sides by package ID so duplicate names and renames still resolve, shows winner and loser, and caps the Order page at 30 rows with a remainder note.
- **Assets page** — lists every file a package deploys with its type, size, and source-name filtering; Copy path and override-package creation work for exact paths. Container files such as `.rpf`/`.pak` are labelled as whole-file replacements and are not offered an "Extract" action, because the app does not list or parse archive contents. Ordinary files can be saved out of the manager's own package.
- **Mod maker rebuilt for large files** — packing runs off the UI thread with byte progress and Cancel; files at or above 16 MB are stored rather than re-compressed, and a second click cannot start a second build.
- **Configurable behaviour** — optional confirmations for remove and unload, SHA-256 verification on import, staging new packages as disabled, last-page memory or a fixed start page.

### Imports, links and formats

- **Queued link import** — paste one mod page or direct file link per line. Each page is read once to find the file it publishes, with no sign-in, paywall or CAPTCHA bypass; then the files stream in order with redirect checks, SHA-256, package validation, and one preview before the reviewed queue is imported.
- **Any local file can be a mod** — `.zip` archives, unpacked folders, and individual loose files import through the picker or drag-and-drop. A direct link to a single `.json`, `.ini`, `.lua`, `.c`, `.sav`, texture or any other file is stored under the server's filename and deployed to that exact path.
- **`.7z` and `.rar` support** — these archives are unpacked once through SharpCompress 0.50.12 (MIT), inspected, and imported like any other package. Foreign containers are handled in a temporary folder that is removed afterwards; password-protected and split-volume archives are refused with a clear message. There is no expanded-size or entry-count cap: free space is preflighted against the archive's declared size instead.
- **`.oiv` is translated, never executed** — a root `assembly.xml` is read as inert data; plain loose `<add>` files are imported while `<archive>`, `<text>`, `<xml>`, `<pso>` and script commands are refused with counted reasons. RPF files remain outside scope as opaque whole-file payloads; use an external explorer such as PercyStar if you need to inspect an RPF9 archive. No keys, key extraction, or pre-release material is used.
- **Interstitial pages and real archive links** — a page that publishes a direct file is followed by exactly one extra hop; a page that carries a CAPTCHA but also publishes a real `.zip`/`.7z`/`.rar` link still resolves and downloads normally.
- **Clear refusals** — HTML served instead of a file, login-gated or token-gated pages, `401`/`403` file hosts, CAPTCHA-only downloads, and unsupported containers all report why the import cannot continue and ask you to supply the file's own link or download it in your browser.
- **Configurable imports** — queued and resumable downloads with retries, a stable `.part` + JSON sidecar per source link, an Auto ceiling (25% of free space, capped at 64 GB) or a manual ceiling clamped to 64 GB even when the settings file was hand-edited, recent-link reuse, real server filenames for fetched archives, and opt-in SHA-256 re-verification on import.
- **Honest resume checkpoints** — a sidecar records only bytes that were written and appended to the rolling hash, and the partial is flushed to stable storage before the checkpoint is saved. A cancellation between reading a chunk and writing it can no longer make a resume hash zeros; invalid entries in a pasted queue are reported while the rest still downloads.
- **The rebuilt local reference EXEs include all v0.3 work.** The committed `publish/` binaries were previously v0.2 builds; they have been rebuilt from the current v0.3 source. Published release assets remain v0.2.

## Overview

**VI Mod Manager v0.3 (experimental)** is an independent, open-source local package library and reversible-deployment workbench for Windows, built with **.NET 10** and **Avalonia 11**. It focuses on GTA VI folder workflows without claiming compatibility: read-only executable-name hints, a process/writability guard, loose-file `.oiv` translation, and opaque whole-file `.rpf`/`.rpf9` payloads. It deliberately ships no RPF parsing, archive rebuilding, asset editing, mod discovery, or automatic mod generation. It provides generic package management, optional link fetching and mod making, pre-deploy planning, crash-aware deployment, fail-closed safety checks, single-instance data-root locking, and uncapped local payload streaming.

> **Independent tool.** VI Mod Manager is not a Rockstar Games or Take-Two Interactive product and is not affiliated with, authorized by, endorsed by, or sponsored by Rockstar Games, Take-Two Interactive, or any other game publisher or developer. References to Grand Theft Auto VI describe the local folder workflow only and do not imply compatibility, support, or endorsement. That workflow is the Xbox build launched by an external runner: loose files only, with `.rpf`/`.rpf9` containers treated as opaque payloads. "Grand Theft Auto" and "GTA" are trademarks of their respective owners. This version and its releases contain no mods, game files, game assets, or links to third-party mod downloads, and it does not bypass DRM, license checks, or anti-cheat systems. The original source is MIT licensed; bundled third-party libraries are acknowledged separately in [THIRD-PARTY-NOTICES.md](https://github.com/frame18studios/VI-Mod-Manager/blob/main/THIRD-PARTY-NOTICES.md). See also [DISCLAIMER.md](https://github.com/frame18studios/VI-Mod-Manager/blob/main/DISCLAIMER.md).

## Downloads

Two standalone Windows x64 executables are built locally from the v0.3 source; no distribution ZIP archive and no installer. The published download remains [v0.2](https://github.com/frame18studios/VI-Mod-Manager/releases/tag/v0.2) until v0.3 is released.

| File | Type | Notes |
| --- | --- | --- |
| `ViModManager.exe` | Self-contained | Includes the .NET 10 runtime (~46 MB). Runs on Windows x64 without prerequisites. |
| `ViModManager-light.exe` | Framework-dependent | Compact (~26 MB). Requires the [.NET 10 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/10.0). |

The committed `publish/` folder holds local reference builds, not the authoritative download source. When a `v0.3` tag is published, its release assets will be authoritative and will include `SHA256SUMS.txt`; verify a download before running it.

## Planned code signing policy

Free code signing provided by SignPath.io, certificate by SignPath Foundation.

- **Committers and reviewers:** `frame18studios`
- **Approvers:** `frame18studios`

This program will not transfer any information to other networked systems unless specifically requested by the user or the person installing or operating it.

The SignPath Foundation application is still pending. Until it is approved, VI Mod Manager EXEs are unsigned and Windows SmartScreen may show an unknown-publisher prompt. Once approved, future release EXEs will be signed through SignPath.io, and `SHA256SUMS.txt` will be generated after signing.

## Highlights in the published v0.2 release

- **No artificial payload limits** — archives, folders, and loose files stream to disk without compressed-size, expanded-size, per-entry, entry-count, or compression-ratio caps. Manifest text has a generous inspection bound so a malformed archive cannot exhaust memory.
- **Crash-aware deployment** — a local journal records every destructive step. On the next launch, interrupted installs are rolled back or completed, and interrupted unloads/config writes are finished safely. An unreadable journal is preserved and blocks destructive work until acknowledged.
- **Package integrity before deploy** — the stored SHA-256 is verified before files are written. A package that changed after import is refused with a clear re-import message.
- **Serialized operations** — library changes and deployments are gated so overlapping actions cannot interleave, and a named lock keyed to the data root refuses a second app instance using the same files.
- **Stronger backup safety** — original files are hashed before and after copying; unload preflights every deployed file and backup, and tolerates retry after a partial interruption.
- **Improved cache fingerprint** — length, timestamps, and cheap head/tail samples detect same-size rewrites without hashing a multi-gigabyte archive on every UI refresh.
- **Local audit log** — deployment, recovery, and error events are written to `data/logs/vimm.log`, rotating to three bounded archives. Nothing is transmitted and no telemetry is collected.
- **Redesigned safety surface** — the overview explains the v0.2 guarantees, long operations show live progress, hash verification no longer blocks the UI, and Settings exposes the build version and log location.
- **Failure-injection coverage** — tests now exercise corrupt journals, locked journals, committed installs with tampered files, missing or damaged backups, committed config recovery, simultaneous installs to one destination, wide directories, large manifests, high entry counts, staging collisions, symlinked staging paths, failed generated-config updates, interrupted unloads with external edits, shared data roots, and uncapped large payloads.
- **Safer recovery paths** — a corrupt or temporarily locked journal is preserved instead of discarded, unload recovery refuses externally changed files and re-verifies backup hashes, and generated-config updates keep a separate transaction snapshot so a failed write restores the previous generated config without disturbing the original backup.
- **Layered core seam** — dedicated library, deployment, configuration, and profile services plus a UI-agnostic main ViewModel route every UI core operation through one testable boundary.
- **Format-neutral target adapters** — a single local-folder adapter resolves deployment targets. There is no game detection, executable-name matching, proprietary-format handling, mod-link fetching, or game-specific asset editing.
- **Uncapped directory preview** — the target folder scan counts every top-level file and folder instead of truncating at arbitrary display limits.

## Known limits

- v0.3 is experimental. The app performs no background network activity: no auto-updater and no telemetry. The only network request is a download you explicitly start.
- Grand Theft Auto VI is mentioned only as a local folder workflow. v0.3 does not claim or provide compatibility, support, or endorsement for that title, and it ships no game-specific modding features.
- Published binaries target Windows x64. Runtime data (`data/`, `mods/`, `backups/`) is created beside the EXE on first launch, or under `VIMM_DATA_ROOT` / `VMM_DATA_ROOT` if set. Only one instance can use a data root at a time.
- The current EXEs are unsigned while the SignPath Foundation application is pending. Verify `SHA256SUMS.txt` and use Windows SmartScreen's "More info" option only if you trust the source.
- The app validates paths and hashes, not intent. It does not scan packages for malware; only import content you have the rights to use.

## Release readiness

The v0.3 source tree is ready to publish as a normal GitHub Release when you choose to do so. The
record below is local only; no commit, tag, push, or release has been performed for v0.3.

| Check | Status |
| --- | --- |
| `dotnet build ViModManager.slnx -v q --nologo` | 0 warnings, 0 errors |
| `dotnet test ViModManager.slnx -c Release -v q --nologo` | 153/153 passed |
| Version label | `v0.3` only, in source and in both EXEs (`0.3.0.0`) |
| Legal documents | `DISCLAIMER.md`, `THIRD-PARTY-NOTICES.md`, `SECURITY.md`, `CONTRIBUTING.md`, `LICENSE` reviewed |
| Trademark notice | Non-affiliation and trademark notices retained in README, release notes, and in-app target text |
| Bundled content | No game files, mods, assets, keys, or third-party mod links; demo package is original MIT-licensed text/JSON |
| Network behaviour | No telemetry or background downloads; only user-started HTTPS fetches |
| Signing | Unsigned pending SignPath approval; SmartScreen warning documented |

Publication steps (only on explicit request): commit the source, tag `v0.3`, publish a normal
GitHub Release with these notes, attach the two freshly built EXEs and `SHA256SUMS.txt` from that
tag, and leave the `v0.2` download available for comparison. The `publish/` files in the repository
are reference copies; release assets must come from the tagged workflow build.

## License and legal scope

The original source code is released under the [MIT License](https://github.com/frame18studios/VI-Mod-Manager/blob/main/LICENSE). Third-party components retain their own terms; see [THIRD-PARTY-NOTICES.md](https://github.com/frame18studios/VI-Mod-Manager/blob/main/THIRD-PARTY-NOTICES.md). The MIT License does not grant rights to any third-party mods, assets, or game content. See [DISCLAIMER.md](https://github.com/frame18studios/VI-Mod-Manager/blob/main/DISCLAIMER.md) for the project's scope, user responsibilities, and notice-and-takedown process.
