# VI Mod Manager - v1.0

v1.0 is the stable release. It includes the v0.5 feature set plus the data-safety contract, game integration, release tooling and CLI described below.

## Highlights

- **Versioned data root** - every app-data JSON document uses a `{ "schemaVersion": 1, "data": ... }` envelope. v0.3-v0.5 roots are read as schema 0 and migrated on save; a newer root is refused with a blocking message and never overwritten.
- **Baseline drift detection** - original target bytes are recorded per package and target; unload/restore is blocked when a file changed outside the manager.
- **Trash and one-step undo** - removed packages and cleared logs move to `data/trash`; the last reversible action can be undone; emptying the bin is explicit.
- **Game integration** - detect Darner, install the ASI loader from source, probe/load modes, safe mode, load order, plugin inventory, log summary, explicit launch, session records and build labels. Loading `.asi` runs native code inside the game: offline, own copy, opt-in, no anti-cheat or DRM bypass.
- **Release tooling** - local diagnostics bundle, progress/ETA, performance budget, checksum packaging, signing verification and `vimm release-check`.
- **CLI** - read-only checks plus collections, delta, tree, saves and release-check commands.
- **Updates and dependencies** - saved source links can be checked and, after confirmation, updated; dependency order and missing/disabled/cyclic requirements are reported.
- **Redesigned desktop interface** - eight grouped destinations (Home, Library, Load order, Profiles, Game, Target, Activity, Settings) with composite tabs, a Home command center and live state pill, a first-run setup wizard, toast feedback with **Undo**, an **F1** shortcut sheet, keyboard-reachable lists and forms, remembered window size and Library layout, contrast-checked theme presets, and a sidebar update button that checks, verifies and installs a published build on request.

Verification: `dotnet build src/ViModManager.csproj -c Release --nologo` - 0 warnings, 0 errors; `dotnet test tests/ViModManager.Tests.csproj -c Release --nologo` - 381/381 passed. Version label: `1.0`.

Signing: builds are unsigned while the SignPath application is pending. Verify downloads with `SHA256SUMS.txt`.
# VI Mod Manager — v0.5

v0.5 is the current release. Previous published release: [v0.4](https://github.com/frame18studios/VI-Mod-Manager/releases/tag/v0.4).

## What's new

- **Incremental version updates** — replacing a deployed package with a newer archive rewrites only the payloads that changed. A file is kept only when its archive entry (size and CRC-32) and its deployed SHA-256 both match, so unchanged files are not extracted, backed up or written; the original pre-deployment backup carries over and an unload still restores the true original. Files the new version drops are restored to their originals.
- **Restore from history** — *Deployed*, *Unloaded* and *Updated* entries record the deployment they replaced. Restore one from the History page to return to that state, redeploying from the library archive or from the copy kept aside when a replacement retired it. The log keeps the latest 500 entries, kept archives are capped at 4 GiB oldest-first, and **Clear log** removes them.
- **Patch writes in the pre-deploy plan** — declared `patches` targets now appear with their exact output size. Malformed or oversized targets, and a path that is both deployed and patched, block the deploy before anything is written.
- **Safe replacement preflight** — a replacement is planned before the current version is unloaded; a blocked plan (missing source, changed archive, full volume, bad patch target) leaves the deployed package exactly as it was.
- **Opt-in hard-link deployment** — same-volume payloads can be linked from a content-addressed payload cache instead of copied. Any link failure falls back to an ordinary copy.
- **Verify and repair** — compare every deployed file with the hash recorded at install and re-extract only the missing or externally changed payloads.
- **Declared text patches** — manifest `patches` entries update declared keys in `.ini`, `.cfg`, `.json` and `.xml` files while preserving every other key and comment; XML never resolves a DTD or entity.
- **Config merge** — generated values merge into an existing JSON config, changing only the keys the package owns. An unchanged sync writes nothing, and a crash during a merged write is recovered on the next launch.
- **Declarative FOMOD choices** — a plain-XML `fomod/ModuleConfig.xml` becomes selectable file groups with `SelectAll`, `SelectExactlyOne` and `SelectAtMostOne` types and `<flagDependency>`/`<fileDependency>` filtering. Installer scripts are never run.
- **Modpack queue** — missing entries in an imported `.vmmpack` that carry a saved HTTPS link can enter the existing download queue after confirmation; entries without a link are listed for manual import.
- **Storage report** — the Settings storage section reports library, backup and payload-cache usage.
- **Manifest schema v1** — `docs/vmm-manifest.schema.json` and `docs/manifest-template.json` describe the package format for editors and the Mod Maker.
- **Faster planning** — package and payload digests are memoized, so a large archive is fully read once per real change instead of once per plan and once per deploy.

## Fixes

- A blocked package replacement no longer unloads the current version first.
- Deploy-plan totals now include declared patch output and exclude retained payloads and carried backups.
- Kept restore archives can no longer grow without a size bound.

Verification: `dotnet build ViModManager.slnx -c Release -v q --nologo` — 0 warnings, 0 errors; `dotnet test tests/ViModManager.Tests.csproj -c Release --nologo` — 251/251 passed. Version label: `0.5`.

# VI Mod Manager — v0.4

v0.4 is published. Previous published release: [v0.3](https://github.com/frame18studios/VI-Mod-Manager/releases/tag/v0.3).

## What's new

- **Install links** — opt-in, per-user `vmm://install?url=…` handler opens validated HTTPS links in the existing queued importer.
- **Shareable modlists** — `.vmmpack` exports a profile's load order, enabled state, variables, variants, per-file winners and saved links as metadata only; import matches local packages and can fetch the missing ones.
- **Link checks** — opt-in **Check for updates** re-queries saved public source pages and download headers one link at a time and flags changed ETag, date or size as a possible update.
- **Conditional installs** — manifest `file_groups` let users pick variants such as texture size or lighting preset; FOMOD options are shown as a read-only preview only.
- **Per-file conflict control** — pin a winning package for each contested destination instead of relying only on load order.
- **Manifest lint** — the Mod Maker flags invalid settings, missing names, unreadable dependencies and path collisions before packaging.
- **Library deduplication** — an opt-in pass re-hashes byte-identical archives and links them with Windows hard links; changed or locked files are skipped.
- **File-only script management** — user-supplied `.asi` files can be renamed to `.asi.disabled` and back in the target folder; no loader, injection or online-mode claim.
- **Saved script sets** — record the current `.asi` file names and reapply them by renaming only; no script bytes are stored and no loader is installed. Keep scripts disabled while playing online.
- **Opaque container handoff** — built-in `.rpf`/`.rpf9` rules plus data-only `*.vmmadapter.json` descriptors inventory whole files by name and size; copy paths or export a JSON list. Nothing parses a container, runs a descriptor or launches an external tool.

## Fixes

- URL imports now save their source link and response validators, so modlists and update checks have a reliable baseline.

Verification: `dotnet build ViModManager.slnx -v q --nologo` — 0 warnings, 0 errors; `dotnet test ViModManager.slnx -c Release -v q --nologo` — 189/189 passed. Local reference EXEs report `0.4`.

# VI Mod Manager — v0.3 Experimental

Published release: [v0.3](https://github.com/frame18studios/VI-Mod-Manager/releases/tag/v0.3). Previous release: [v0.2](https://github.com/frame18studios/VI-Mod-Manager/releases/tag/v0.2).

## What's new

- **URL imports** — paste links to import packages and single files.
- **Queued downloads** — fetch several links in order, with resume, retries and a 64 GB ceiling.
- **More formats** — `.zip`, `.7z`, `.rar`, folders, loose files and `.oiv` loose-add packages.
- **Mod maker** — build a package from your own files, including large assets.
- **Asset overrides** — replace one file in a package and create an override mod for that path.
- **Pre-deploy plan** — review every write, conflict, warning and byte total before deploying.
- **Safer deployment** — full hash checks, disk-space checks, backups, rollback and crash recovery.
- **Dependency notes** — manifest requirements and version mismatches show as warnings.
- **Target guard** — read-only executable hints and a process/writability check before deploy.
- **New interface** — pink default theme, seven themes, command palette and a settings hub.

## Fixes

- Overlapping mods now unload in the right order and restore the correct original file.
- Full disks are blocked before any file is written.
- Wrapper folders in manifest-free packages are stripped once.
- Config snapshots no longer pile up; orphaned backups are pruned.
- Download resumes only record bytes that were actually written and hashed.
- Manual download limits are clamped to 64 GB, even in hand-edited settings.

## Overview

VI Mod Manager is an independent local package manager for Windows. It imports packages, builds override packages and deploys them reversibly to a folder you choose. It makes no product compatibility or endorsement claim. Opaque containers are handled as whole-file payloads; the app does not list or edit their contents.

> **Independent tool.** VI Mod Manager is not a product of, and is not affiliated with, authorized by, endorsed by, or sponsored by any game publisher or developer. It manages only files supplied by the user in a folder they choose. This release contains no game files, game assets, or third-party package downloads and does not bypass DRM, license checks, or anti-cheat systems. The original source is MIT licensed; bundled third-party libraries are acknowledged separately in [THIRD-PARTY-NOTICES.md](https://github.com/frame18studios/VI-Mod-Manager/blob/main/THIRD-PARTY-NOTICES.md). See also [DISCLAIMER.md](https://github.com/frame18studios/VI-Mod-Manager/blob/main/DISCLAIMER.md).

## Downloads

| File | Notes |
| --- | --- |
| `ViModManager.exe` | Self-contained, ~46 MB, no prerequisites. |
| `ViModManager-light.exe` | ~26 MB, needs the [.NET 10 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/10.0). |

Download from the [v0.3 release](https://github.com/frame18studios/VI-Mod-Manager/releases/tag/v0.3); v0.2 remains available. Release assets are authoritative. The EXEs are unsigned while SignPath approval is pending, so SmartScreen may warn; verify downloads with `SHA256SUMS.txt`.

## Known limits

- Experimental release. No telemetry, no auto-updater; downloads start only when you start them.
- No title-specific compatibility or endorsement claim, and no game-specific integration features.
- Windows x64 only. Data is created beside the EXE or under `VIMM_DATA_ROOT` / `VMM_DATA_ROOT`.
- The app checks paths and hashes, not intent. Only import content you have the rights to use.

## Verification

`dotnet build ViModManager.slnx -v q --nologo` — 0 warnings, 0 errors.
`dotnet test ViModManager.slnx -c Release -v q --nologo` — 153/153 passed.
Version label: `v0.3` only; both EXEs report `0.3.0.0`.

## License and legal scope

The original source code is released under the [MIT License](https://github.com/frame18studios/VI-Mod-Manager/blob/main/LICENSE). Third-party components retain their own terms; see [THIRD-PARTY-NOTICES.md](https://github.com/frame18studios/VI-Mod-Manager/blob/main/THIRD-PARTY-NOTICES.md). The MIT License does not grant rights to any third-party mods, assets, or game content. See [DISCLAIMER.md](https://github.com/frame18studios/VI-Mod-Manager/blob/main/DISCLAIMER.md) for scope, user responsibilities and notice-and-takedown.
