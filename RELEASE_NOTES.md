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

VI Mod Manager is an independent GTA VI mod manager for Windows. It imports packages, builds override mods and deploys them reversibly to a folder you choose. It makes no compatibility or endorsement claim. `.rpf`/`.rpf9` files are handled as whole-file payloads; the app does not list or edit archives.

> **Independent tool.** VI Mod Manager is not a Rockstar Games or Take-Two Interactive product and is not affiliated with, authorized by, endorsed by, or sponsored by Rockstar Games, Take-Two Interactive, or any other game publisher or developer. References to Grand Theft Auto VI describe the local folder workflow only and do not imply compatibility, support, or endorsement. That workflow is the Xbox build launched by an external runner: loose files only, with `.rpf`/`.rpf9` containers treated as opaque payloads. "Grand Theft Auto" and "GTA" are trademarks of their respective owners. This release contains no mods, game files, game assets, or links to third-party mod downloads, and it does not bypass DRM, license checks, or anti-cheat systems. The original source is MIT licensed; bundled third-party libraries are acknowledged separately in [THIRD-PARTY-NOTICES.md](https://github.com/frame18studios/VI-Mod-Manager/blob/main/THIRD-PARTY-NOTICES.md). See also [DISCLAIMER.md](https://github.com/frame18studios/VI-Mod-Manager/blob/main/DISCLAIMER.md).

## Downloads

| File | Notes |
| --- | --- |
| `ViModManager.exe` | Self-contained, ~46 MB, no prerequisites. |
| `ViModManager-light.exe` | ~26 MB, needs the [.NET 10 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/10.0). |

Download from the [v0.3 release](https://github.com/frame18studios/VI-Mod-Manager/releases/tag/v0.3); v0.2 remains available. Release assets are authoritative. The EXEs are unsigned while SignPath approval is pending, so SmartScreen may warn; verify downloads with `SHA256SUMS.txt`.

## Known limits

- Experimental release. No telemetry, no auto-updater; downloads start only when you start them.
- No GTA VI compatibility or endorsement claim, and no game-specific modding features.
- Windows x64 only. Data is created beside the EXE or under `VIMM_DATA_ROOT` / `VMM_DATA_ROOT`.
- The app checks paths and hashes, not intent. Only import content you have the rights to use.

## Verification

`dotnet build ViModManager.slnx -v q --nologo` — 0 warnings, 0 errors.
`dotnet test ViModManager.slnx -c Release -v q --nologo` — 153/153 passed.
Version label: `v0.3` only; both EXEs report `0.3.0.0`.

## License and legal scope

The original source code is released under the [MIT License](https://github.com/frame18studios/VI-Mod-Manager/blob/main/LICENSE). Third-party components retain their own terms; see [THIRD-PARTY-NOTICES.md](https://github.com/frame18studios/VI-Mod-Manager/blob/main/THIRD-PARTY-NOTICES.md). The MIT License does not grant rights to any third-party mods, assets, or game content. See [DISCLAIMER.md](https://github.com/frame18studios/VI-Mod-Manager/blob/main/DISCLAIMER.md) for scope, user responsibilities and notice-and-takedown.
