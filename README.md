<p align="center">
  <img src="src/Assets/vimm-logo.svg" width="96" height="96" alt="VI Mod Manager logo" />
</p>

<h1 align="center">VI Mod Manager</h1>

<p align="center">
  An independent, open-source GTA VI mod manager for Windows.
</p>

<p align="center">
  <img alt=".NET 10" src="https://img.shields.io/badge/.NET-10.0-512BD4" />
  <img alt="Avalonia 11" src="https://img.shields.io/badge/Avalonia-11-8B44AC" />
  <img alt="Windows x64" src="https://img.shields.io/badge/platform-Windows%20x64-0078D4" />
  <img alt="MIT License" src="https://img.shields.io/badge/license-MIT-FF5CA8" />
  <img alt="v0.3" src="https://img.shields.io/badge/version-v0.3-FF5CA8" />
</p>

> **Independent community project.** Not affiliated with, endorsed by, sponsored by, or authorized by Rockstar Games or Take-Two Interactive. "Grand Theft Auto VI" and "GTA VI" are trademarks of their respective owners; references describe the project's folder workflow only and claim no endorsement, compatibility, or support.
>
> **v0.3 is experimental.** It provides generic package management, direct-link package fetching, read-only executable-name hints, a running-process and writability guard, a manifest-based mod maker, pre-deploy planning, and reversible file deployment to user-selected folders. RPF parsing/editing and game-file overrides are **not** included. GTA VI folder targets (Xbox build via external runner): loose files only; `.rpf`/`.rpf9` containers stay opaque payloads.
>
> **No game content or bypasses.** This repository and its releases contain no mods, game files, game assets, or mod-download links. The app copies files as data; it does not execute package code, inspect proprietary containers, or bypass DRM/anti-cheat. You supply your own packages and are responsible for your rights to use them.

---

## Download

Grab one of the two standalone Windows x64 executables from the [v0.3 release](https://github.com/frame18studios/VI-Mod-Manager/releases/tag/v0.3). No installer or archive is required — just run the EXE. The previous [v0.2 release](https://github.com/frame18studios/VI-Mod-Manager/releases/tag/v0.2) remains available. The [`publish/` folder](publish/) holds local reference copies; the tagged release assets are authoritative.

| File | Size | Requirements |
| --- | --- | --- |
| `ViModManager.exe` | ~46 MB | None — self-contained, includes the .NET 10 runtime. |
| `ViModManager-light.exe` | ~26 MB | [.NET 10 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/10.0) must already be installed. |

The published v0.2 highlights and the v0.3 changes are documented in [RELEASE_NOTES.md](RELEASE_NOTES.md). GitHub Releases are the authoritative download source; the committed `publish/` EXEs are local reference copies, not the authoritative assets. Those EXEs are unsigned while the SignPath application is pending, so Windows SmartScreen may show an "unknown publisher" prompt on first launch. Verify any download against `SHA256SUMS.txt` from the same release.

> **Where to put it:** Run the EXE from any writable folder. Avoid `Program Files` or other protected locations. On first launch the app creates `data/`, `mods/`, and `backups/` beside the EXE, or under `VIMM_DATA_ROOT` (or `VMM_DATA_ROOT`) if that variable is set. Only one instance can use a given data root at a time; a second launch is refused until the first is closed.

---

## Planned code signing policy

Free code signing provided by SignPath.io, certificate by SignPath Foundation.

- **Committers and reviewers:** `frame18studios`
- **Approvers:** `frame18studios`

This program will not transfer any information to other networked systems unless specifically requested by the user or the person installing or operating it.

The SignPath Foundation application is still pending, so published EXEs are unsigned until it is approved. Once approved, future release EXEs will be signed through SignPath.io, and `SHA256SUMS.txt` will be generated after signing.

---

## Quick start

1. Download one of the two EXEs above.
2. Run it and choose a target folder you control — a test folder is a good place to start.
3. Drag and drop a package `.zip`, an unpacked folder, or a single file onto the window, or use **Add mods** to import, fetch a direct link, or build a package.
4. Review the package, adjust any options, then click **Deploy**.
5. Use **Unload** to restore backups and remove deployed files. The app verifies SHA-256 hashes first and refuses to overwrite files that changed outside the app.

Try the workflow safely with [`examples/example-package-demo.zip`](examples/example-package-demo.zip), a small text-and-JSON demo created for this project.

---

## Features

- **Import anything local** — `.zip` archives, unpacked folders, or individual loose files, via the file picker or drag-and-drop.
- **Queued link import** — paste one mod page or direct file link per line. Each page is read once to find the file it publishes (no sign-in, no paywall bypass), then files stream in order with resumable `.part` sidecars, retries, a 64 GB ceiling (or Auto: 25% of free space), redirect checks, full SHA-256 and package validation. Review a preview before importing the whole queue. `.zip`, `.7z` and `.rar` all work, foreign containers are unpacked before import, and a single file of any type (`.json`, `.ini`, `.lua`, `.c`, `.sav`, textures) imports as a one-file package that keeps its filename.
- **Mod maker** — choose your own files, map each to a destination, and build a standard `vmm-manifest.json` package that imports like any other. Runs off the UI thread with byte progress, cancellation, and streamed storage for large payloads.
- **Asset overrides** — browse every file a package deploys (name, type, size) and replace one file to get a ready override package for that exact path.
- **Reversible by design** — content-addressed backups deduplicate identical originals, and a safe unload path detects external edits, hands ownership to the winning package when mods overlap, and prunes orphaned blobs.
- **Pre-deploy plan** — review every add, replace, conflict, dependency warning and exact byte total, including free space on both target and backup volumes, before a single destination byte is written.
- **Advisory dependency checks** — manifest `requires`, `manager_version` and `game_version` declarations become warnings in the Library and plan. Nothing named in a manifest is installed, downloaded or executed.
- **Typed configuration editor** — generates `bool`, `int`, `float`, `choice`, and `text` controls from `vmm-manifest.json`, plus custom key/value entries.
- **Load order and conflict checks** — reorder enabled packages and inspect destination-path overlaps before deploying.
- **Workspace profiles** — save and restore named snapshots of enabled packages and configuration values.
- **Full redesign with a settings hub** — grouped navigation, a command palette (**Ctrl+K**) for jumping to any page, package or action, instant page transitions, and a tabbed preferences surface covering appearance, behaviour, imports & downloads, and storage.
- **Deep customization** — 7 curated themes with a pink default, two accent colours per theme driving every gradient and glow, an optional flat-accent mode, a circular palette-token colour selector, corner styles (`Sharp`, `Balanced`, `Rounded`, `Soft`), comfortable or compact spacing density, and a live text-size control.
- **Path safety** — rejects empty, absolute, drive-prefixed, `..`-traversal, reserved, and duplicate destinations, and skips symlinks and junctions.
- **Uncapped payloads** — large archives and assets stream to disk with no compressed-size, expanded-size, per-entry, entry-count, or ratio caps. Manifest text has a generous inspection bound so a malformed archive cannot exhaust memory.
- **Crash-aware operations** — a local journal resolves interrupted deploys on the next launch; a corrupt journal blocks destructive work until acknowledged, and external edits are never overwritten.
- **No package execution** — payload files are copied as opaque bytes; manifests are read as plain JSON.
- **Local by default** — no runtime telemetry, no auto-updater, and no account requirement. The only network request is a download you explicitly start from **Add mods → From a download link**; nothing is uploaded. A local audit log is written under `data/logs`; build-time tooling is described in [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md).
- **Testable core seam** — library, deployment, configuration, and profile services sit behind a small ViewModel boundary, so core behavior can be tested without the UI.
- **Target intelligence without game control** — target folders stay format-neutral, with read-only executable-name hints, an in-use/read-only guard before deploy, and no proprietary container inspection. Current workflow: GTA VI Xbox folder via external runner, loose files only.
- **`.oiv` loose-file translation** — a root `assembly.xml` is read as inert data; plain loose `<add>` entries are imported and archive/text/script commands are refused with counted reasons. Nothing is executed.
- **Configurable imports** — opt-in SHA-256 re-verification on import, staging new packages as disabled, an Auto or manual download ceiling, recent-link reuse, and clear guidance when a package ships as `.7z`, `.rar` or `.oiv`.

---

## Safety model

| Control | Behavior |
| --- | --- |
| **Target scope** | Files are written only into the target folder you select, resolved through a generic folder adapter and blocked if the folder is read-only or a process is running from it. The app's own settings, library, and backups live in a separate data root. |
| **Path validation** | Every relative path is normalized and must resolve inside the target folder. Absolute paths, drive prefixes, `.`/`..` segments, Windows-reserved names, and symlinks or junctions in existing path components are rejected. Duplicate destinations, including a collision with the generated config file, are rejected case-insensitively. |
| **Archive structure** | ZIPs are checked for structural ambiguity, such as duplicate entry names. Payload bytes stream to disk with no size, entry-count, or compression-ratio caps; only manifest text is bounded during inspection. |
| **Backups** | Before replacing an existing file, the original is copied once into a content-addressed `backups/blobs/<prefix>/<sha256>` store, so identical originals are not duplicated. Unload preflights every file and refuses to clear deployment state if a required backup is missing or damaged. |
| **Preflight** | One read-only plan drives both the dialog and the write path. It blocks on missing sources, unsafe paths, changed archives, directory collisions and insufficient space on either volume. |
| **Integrity** | The package SHA-256 is verified before deployment. Deployed files are hashed with SHA-256; on unload, backups are restored only if the deployed file has not been modified externally. |
| **Crash recovery** | A local deployment journal records destructive steps. Interrupted installs are rolled back or completed and interrupted unloads/config writes are finished on the next launch. An unreadable journal is preserved and blocks destructive work until you acknowledge it; recovery refuses to overwrite files changed outside the app. |
| **Concurrency** | One operation at a time owns library and deployment state, and a named lock keyed to the data root allows only one app instance to use that root. Overlapping UI actions and a second process cannot interleave writes. |
| **Auditability** | Local-only events are appended to `data/logs/vimm.log`, rotating to three bounded archives. Nothing is uploaded or sent to any service. |
| **No execution** | The app does not run package code, scripts, installers, or payload content; opening a folder in File Explorer is a separate user-initiated action. |
| **No privilege escalation** | The app runs as the current user and does not request administrator rights. |
| **Downloads** | Only explicit user-started HTTPS links are fetched. Read-only resolvers look only at links the page publishes; no login, paywall, CAPTCHA or ticket bypass is attempted. Non-HTTPS redirects are refused, the transfer stops at a 64 GB ceiling (or automatically at 25% of free space), and interrupted transfers keep a validated `.part` + JSON sidecar for resume. Final files are removed after import; partials survive cancellation. |
| **Content trust** | The app validates paths and hashes, not intent. It does not scan for malware. Only import packages from sources you trust. |

---

## Package format

A package is a `.zip` archive (or unpacked folder) that contains an optional root manifest named **`vmm-manifest.json`**. The legacy `vi-mod.json` name is still recognized; if both exist, `vmm-manifest.json` wins.

```json
{
  "id": "example-package",
  "name": "Example Package",
  "version": "1.0.0",
  "author": "Package Author",
  "description": "Example package with typed configuration values.",
  "requires": ["Example Base >= 1.0"],
  "manager_version": ">= 0.3",
  "settings": [
    { "key": "scale", "label": "Scale", "type": "float", "default": 1.0, "min": 0.1, "max": 5.0, "step": 0.1 },
    { "key": "preset", "type": "choice", "options": ["relaxed", "standard", "focused"] },
    { "key": "debug", "type": "bool", "default": false }
  ],
  "config": { "file": "packages/example-package/settings.json" },
  "files": [
    { "source": "payload/note.txt", "destination": "packages/example-package/note.txt" }
  ]
}
```

Archives without a manifest are supported too: every safe entry deploys to its matching relative path. See [docs/PACKAGE_FORMAT.md](docs/PACKAGE_FORMAT.md) for the full schema, value types, and path-safety rules.

---

## Build from source

Requires the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0).

```bash
dotnet restore ViModManager.slnx
dotnet build src/ViModManager.csproj -c Release
dotnet test tests/ViModManager.Tests.csproj -c Release --nologo
dotnet run --project src/ViModManager.csproj
```

CI stages exactly two standalone EXEs and `SHA256SUMS.txt` in a flat `publish/` folder and attaches them to each release tag, including `v0.3`. The committed `publish/` folder holds local reference copies; it is not the authoritative download source. Full instructions are in [BUILDING.md](BUILDING.md).

---

## Documentation

| Document | Purpose |
| --- | --- |
| [docs/PACKAGE_FORMAT.md](docs/PACKAGE_FORMAT.md) | `vmm-manifest.json` specification, value types, and path safety |
| [docs/FORMATS.md](docs/FORMATS.md) | Which formats are read, which are opaque payloads, and why RPF9 needs more than a parser |
| [BUILDING.md](BUILDING.md) | Building from source, running tests, and publishing the two release EXEs |
| [RELEASE_NOTES.md](RELEASE_NOTES.md) | What is included in `v0.3 · experimental` |
| [DISCLAIMER.md](DISCLAIMER.md) | Independence notice, scope boundaries, user responsibility, and notice-and-takedown |
| [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md) | Open-source libraries and license references included in builds |
| [CONTRIBUTING.md](CONTRIBUTING.md) | Contribution guidelines, IP hygiene, and licensing of contributions |
| [SECURITY.md](SECURITY.md) | Private vulnerability reporting and takedown requests |

---

## Legal and responsible use

- **License:** The original source code is licensed under the [MIT License](LICENSE).
- **Third-party content:** The MIT License does not cover mods, assets, trademarks, or game content supplied by users or third parties. See [DISCLAIMER.md](DISCLAIMER.md).
- **No affiliation:** The project is independent of Rockstar Games and Take-Two Interactive and makes no compatibility, endorsement, or support claims about Grand Theft Auto VI or any other title.
- **No hosted content:** This repository and its releases do not host user packages, game assets, or mod downloads, and do not link to third-party mod repositories.
- **No circumvention:** The app does not bypass DRM, license checks, anti-cheat, or access controls.
- **User responsibility:** Only import and deploy content you have the rights to use, and follow the terms that apply to the target software.
- **Notice and takedown:** If you believe material in this repository or its release assets infringes your rights, use the private process in [SECURITY.md](SECURITY.md).

This section is a summary, not legal advice.

---

## Related projects & credits

VI Mod Manager is an independent package workbench and bundles no third-party tool code. Format research in the wider community informed the scope decisions documented in this repository:

- **[PercyStar](https://github.com/rpatty-dev/PercyStar)** by rpatty-dev — an independent, clean-room Rust explorer for `9FPR` (RPF9) archives and their payloads. It is **not bundled, not linked, and not called** by this application; it is credited here as an upstream reference for public format documentation.
- **[Avalonia UI](https://github.com/AvaloniaUI/Avalonia)** — the MIT-licensed UI framework this app is built on.

See [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md) for the dependency list and licence references.

---

## License

The original source code is licensed under the [MIT License](LICENSE). Third-party components retain their own licenses — see [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md). The MIT License does not grant rights to any third-party mods, assets, trademarks, or game content.
