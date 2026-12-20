<p align="center">
  <img src="src/Assets/vimm-logo.svg" width="96" height="96" alt="VI Mod Manager logo" />
</p>

<h1 align="center">VI Mod Manager</h1>

<p align="center">
  An independent, open-source VI mod manager for Windows.
</p>

<p align="center">
  <img alt=".NET 10" src="https://img.shields.io/badge/.NET-10.0-512BD4" />
  <img alt="Avalonia 11" src="https://img.shields.io/badge/Avalonia-11-8B44AC" />
  <img alt="Windows x64" src="https://img.shields.io/badge/platform-Windows%20x64-0078D4" />
  <img alt="MIT License" src="https://img.shields.io/badge/license-MIT-FF5CA8" />
  <img alt="v1.0" src="https://img.shields.io/badge/version-v1.0-FF5CA8" />
</p>

> **Independent community project.** Not affiliated with, endorsed by, sponsored by, or authorized by any game publisher, developer, or platform holder. No third-party product compatibility or endorsement is claimed.
>
> **v1.0 is the stable release line.** It brings the data-safety contract (versioned schema with legacy migration and newer-root refusal, baseline drift detection, trash + one-step undo), release tooling (diagnostics bundle, progress/ETA, checksum manifests), optional ASI loader integration, a headless CLI, offline collections, delta updates, dependency planning, per-profile save-game backups, and the v0.5 library, deployment and repair features it builds on. Container parsing and title-specific compatibility are not included. [v0.5](https://github.com/frame18studios/VI-Mod-Manager/releases/tag/v0.5) is the latest previously published build; see the [releases page](https://github.com/frame18studios/VI-Mod-Manager/releases) for the current stable assets.
>
> **No game content or bypasses.** This repository and its releases contain no mods, game files, game assets, `.asi` plugins, or mod-download links. The app deploys mod files as data; the manager does not execute package code, inspect proprietary containers, or bypass DRM/anti-cheat. An optional ASI loader, built from source here, can load plugins you supply into the game only when you explicitly enable it; it is for offline use with games you own and must be disabled for online play. See [DISCLAIMER.md](DISCLAIMER.md) and [docs/ASI_LOADER.md](docs/ASI_LOADER.md). You supply your own packages and are responsible for your rights to use them.

---

## Download

Grab one of the two standalone Windows x64 executables from the [releases page](https://github.com/frame18studios/VI-Mod-Manager/releases). No installer or archive is required - just run the EXE. The previous [v0.5 release](https://github.com/frame18studios/VI-Mod-Manager/releases/tag/v0.5) remains available if the v1.0 assets are not published yet. The [`publish/` folder](publish/) holds local reference copies; the tagged release assets are authoritative.

| File | Size | Requirements |
| --- | --- | --- |
| `ViModManager.exe` | ~46 MB | None — self-contained, includes the .NET 10 runtime. |
| `ViModManager-light.exe` | ~26 MB | [.NET 10 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/10.0) must already be installed. |

The v0.3 changes, the v0.4 additions, the v0.5 updates and the v1.0 stable release are documented in [RELEASE_NOTES.md](RELEASE_NOTES.md). GitHub Releases are the authoritative download source; the committed `publish/` EXEs are local reference copies, not the authoritative assets. v1.0 is the current release. Those EXEs are unsigned while the SignPath application is pending, so Windows SmartScreen may show an "unknown publisher" prompt on first launch. Verify any download against `SHA256SUMS.txt` from the same release.

> **Where to put it:** Run the EXE from any writable folder. Avoid `Program Files` or other protected locations. On first launch the app creates a `VIMM/` folder beside the EXE and keeps everything it owns there — `VIMM/data/`, `VIMM/mods/`, `VIMM/backups/` — so a copy placed in a game folder never adds its folders to the game itself. An explicit root (`--data-root`) or `VIMM_DATA_ROOT` (or `VMM_DATA_ROOT`) overrides that. Only one instance can use a given data root at a time; a second launch is refused until the first is closed.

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
- **Baseline drift detection** — the original target bytes are recorded on first deploy. The dashboard warns when a deployed file changed or vanished outside VI Mod Manager, and unsafe unload/restore is blocked until you resolve it.
- **Trash + one-step undo** — removing a package moves its archive to a local `data/trash` recycle bin instead of deleting it; clearing the activity log moves restorable archives there too. **Undo last action** reverses the most recent reversible operation (deploy, unload, replace, repair, library deduplication, clear log, or remove). **Empty trash** is a separate, explicit permanent step.
- **Versioned data root** — every app-data JSON document uses a `{ "schemaVersion": 1, "data": … }` envelope. v0.3–v0.5 legacy roots are read as schema 0 and migrated on save; a newer `schemaVersion` is refused with a blocking message and never overwritten. See [docs/FORMATS.md](docs/FORMATS.md#app-data-root-schema-v10-compatibility).
- **Pre-deploy plan** — review every add, replace, conflict, dependency warning and exact byte total, including declared patch writes, retained payloads and free space on both target and backup volumes, before a single destination byte is written.
- **Advisory dependency checks** — manifest `requires`, `manager_version` and `game_version` declarations become warnings in the Library and plan. Nothing named in a manifest is installed, downloaded or executed.
- **Typed configuration editor** — generates `bool`, `int`, `float`, `choice`, and `text` controls from `vmm-manifest.json`, plus custom key/value entries. Generated JSON merges into an existing config file: only declared and custom keys are updated, every other key is preserved, and a sync whose owned values are unchanged writes nothing. Existing configs are read only within a 4 MiB / 4,096-key / depth-32 bound; oversized, malformed or non-object files are replaced after the usual backup.
- **Declared config patches** — a package can list `patches` entries for `.ini`, `.cfg`, `.json` and `.xml` files; only the declared keys change, comments and every other key survive, and unload restores the file through the normal backup chain. Targets are read within 4 MiB, XML never resolves a DTD or entity, and an unparseable file fails the install instead of being overwritten.
- **Verify and repair** — compare every deployed file with the hash recorded at install, then re-extract just the missing or externally changed payload files from the package. Auditing is read-only; repairs are staged and moved into place, so an interrupted pass is safe to repeat.
- **Optional hard-link deployment** — an opt-in setting can link same-volume payloads from a content-addressed payload cache instead of copying them, so a 40 GB pack costs one set of bytes. Every link failure, including a target on another volume or an existing destination file, falls back to an ordinary copy.
- **Package replacement** — replace a library package with a newer archive from a file: its load-order position, enabled state, chosen variants and saved values are kept. A deployed package is updated in place: payloads whose bytes did not change are neither extracted nor rewritten, and the original pre-deployment backups carry over so an unload still restores the untouched game files. Files the new version drops are restored to their originals, and a failed import or deployment puts the previous package back.
- **Restore from history** — deployment entries record the state they replaced. Select a *Deployed*, *Unloaded* or *Updated* entry in Activity → History and restore it: the package is redeployed from its library archive, or from the copy kept aside when a replacement retired it. The log keeps the latest 500 entries, kept copies are capped at 4 GiB oldest-first, and **Clear log** removes them.
- **Load order and conflict checks** — reorder enabled packages and inspect destination-path overlaps before deploying.
- **Workspace profiles** — save and restore named snapshots of enabled packages and configuration values.
- **`vmm://` install links** — an opt-in, per-user Windows handler opens `vmm://install?url=…` and pre-fills the same queued importer with the HTTPS link. Only validated HTTPS URLs are accepted; no system-wide file associations are changed.
- **Shareable `.vmmpack` modlists** — export a profile's name, enabled state, load order, variables, chosen variants, per-file winners and saved source links as a small metadata-only file. Import matches packages already in your library, warns about hash mismatches, and can open links for missing packages. No mod binaries, game assets, keys or scripts are bundled.
- **Opt-in link checks** — after enabling the setting, the **Updates** button in the Library re-queries saved public source pages and download headers one at a time. Changed ETag, last-modified or size values are reported as *possible* updates; the app never downloads a package body, logs in, solves CAPTCHAs or bypasses paywalls.
- **Conditional installs** — packages can declare optional `file_groups` (texture size, lighting preset, compatibility patch). Pick variants in the Library; choices are validated against the manifest and saved with the mod.
- **Declarative FOMOD choices** — a plain-XML `fomod/ModuleConfig.xml` becomes selectable file groups: explicit `<file>`/`<folder>` declarations, `SelectAll` groups and exactly-one or at-most-one group types are honored, and `<flagDependency>`/`<fileDependency>` rules filter options instead of being guessed at. Installer scripts and installer selection logic are never run, condition-gated file installs are not deployed automatically, and every option starts unselected.
- **Per-file conflict control** — the Load Order page lists every contested path with all claimants and the current winner. Pin one package per file or return to automatic load-order resolution; deployment follows the pin.
- **FOMOD conversion in the Mod Maker** — pick a third-party FOMOD archive and get a native `vmm-manifest.json` package: declared `<file>`/`<folder>` mappings become unselected `file_groups`, `requiredInstallFiles` become always-deployed base mappings, and the `fomod/` folder (including any `script.cs`) is dropped. Declarations that fail path validation are skipped with a note, and nothing from the archive is executed.
- **Live manifest lint** — the Mod Maker warns about missing names, invalid typed-setting bounds, unreadable dependencies and path collisions before a package is built.
- **Opt-in library deduplication** — after re-hashing both copies, an explicit pass can make byte-identical package archives share one physical file with Windows hard links. Nothing is linked until you enable the setting and run the pass; changed archives are skipped.
- **File-only script management** — the Target page (Scripts tab) lists user-supplied `.asi` files and renames them between `.asi` and `.asi.disabled`. You can save and reapply named script sets; only file names are recorded, never script bytes. No code is injected, no anti-cheat is bypassed, and no online-mode compatibility is claimed.
- **Opt-in ASI loader** - the Game page (Integration tab) accepts any game folder you pick, detects the proxy DLL the executable imports (winmm.dll is the common host, with dinput8, dsound, version, xinput, dxgi and others as safe alternatives), installs the bundled x64 loader under that name, and starts in probe mode. Probe only writes a local log; loading `.asi` is a separate confirmation that runs native code inside the game. Remove deletes only a VIMM loader it recognises, and refuses to overwrite a foreign `winmm.dll`. Launching the game is explicit and never automatic.
- **Data-only opaque adapters** — the Target page (Containers tab) lists `.rpf`/`.rpf9` files and extra types registered by `*.vmmadapter.json` descriptors in `data/adapters`. Copy a path or export a metadata-only JSON inventory for an external tool you choose; descriptors are bounded JSON with a fixed field set, run no commands, and never open, decrypt or rebuild a container.
- **Eight-destination interface** - a grouped sidebar (Workspace, Setup, History, System), a Home command center with a live game-state pill, a command palette (**Ctrl+K**) with `>` action and `@` profile scopes, composite tabs for Library, Profiles, Game, Target, Activity and Settings, a first-run setup wizard, toast feedback with **Undo**, and a shortcut sheet (**F1**).
- **Deep customization** - 8 curated themes with a pink default, two accent colours per theme driving every gradient and glow, an optional flat-accent mode, a circular palette-token colour selector, corner styles (`Sharp`, `Balanced`, `Rounded`, `Soft`), comfortable or compact spacing density, and a live text-size control.
- **Path safety** — rejects empty, absolute, drive-prefixed, `..`-traversal, reserved, and duplicate destinations, and skips symlinks and junctions.
- **Uncapped payloads** — large archives and assets stream to disk with no compressed-size, expanded-size, per-entry, entry-count, or ratio caps. Manifest text has a generous inspection bound so a malformed archive cannot exhaust memory.
- **Crash-aware operations** — a local journal resolves interrupted deploys on the next launch; a corrupt journal blocks destructive work until acknowledged, and external edits are never overwritten.
- **No package execution** - payload files are copied as opaque bytes; manifests are read as plain JSON. The manager never runs package code. Separately, an optional user-enabled game-side ASI loader can load `.asi` native code inside the game itself; it is opt-in, starts in probe mode, and is documented in `docs/ASI_LOADER.md`.
- **Local by default** — no runtime telemetry, no auto-updater, and no account requirement. Network activity is limited to downloads you explicitly start from **Add mods → From a download link** and, only after you opt in, read-only checks of public source pages and download headers for links saved with imported packages; nothing is uploaded. A local audit log is written under `data/logs`; build-time tooling is described in [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md).
- **Testable core seam** — library, deployment, configuration, and profile services sit behind a small ViewModel boundary, so core behavior can be tested without the UI.
- **Target intelligence without game control** — target folders stay format-neutral, with limited read-only executable-name hints, an in-use/read-only guard before deploy, and no proprietary container inspection. Deployments operate on loose files in a folder chosen by the user; game launching is not implemented.
- **`.oiv` loose-file translation** — a root `assembly.xml` is read as inert data; plain loose `<add>` entries are imported and archive/text/script commands are refused with counted reasons. Nothing is executed.
- **Configurable imports** — opt-in SHA-256 re-verification on import, staging new packages as disabled, an Auto or manual download ceiling, recent-link reuse, and clear guidance when a package ships as `.7z`, `.rar` or `.oiv`.

---

## Safety model

| Control | Behavior |
| --- | --- |
| **Target scope** | Files are written only into the target folder you select, resolved through a local folder adapter and blocked if the folder is read-only or a process is running from it. The app's own settings, library, and backups live in a separate data root. |
| **Path validation** | Every relative path is normalized and must resolve inside the target folder. Absolute paths, drive prefixes, `.`/`..` segments, Windows-reserved names, and symlinks or junctions in existing path components are rejected. Duplicate destinations, including a collision with the generated config file, are rejected case-insensitively. |
| **Archive structure** | ZIPs are checked for structural ambiguity, such as duplicate entry names. Payload bytes stream to disk with no size, entry-count, or compression-ratio caps; only manifest text is bounded during inspection. |
| **Backups** | Before replacing an existing file, the original is copied once into a content-addressed `backups/blobs/<prefix>/<sha256>` store, so identical originals are not duplicated. Unload preflights every file and refuses to clear deployment state if a required backup is missing or damaged. |
| **Config merge** | A generated `config.file` updates only the keys its package owns. Unrelated top-level keys in an existing JSON object are preserved; the existing file is parsed only up to 4 MiB, 4,096 top-level keys and depth 32, and anything outside those bounds is replaced after backup instead of merged. Packages that share a config destination compose key-by-key, with the most recent write winning on an overlapping key; unload still restores the previous file through the backup chain. |
| **Preflight** | One read-only plan drives both the dialog and the write path. It blocks on missing sources, unsafe paths, changed archives, directory collisions and insufficient space on either volume. |
| **Integrity** | The package SHA-256 is verified before deployment. Deployed files are hashed with SHA-256; on unload, backups are restored only if the deployed file has not been modified externally. |
| **Crash recovery** | A local deployment journal records destructive steps. Interrupted installs are rolled back or completed and interrupted unloads/config writes are finished on the next launch. An unreadable journal is preserved and blocks destructive work until you acknowledge it; recovery refuses to overwrite files changed outside the app. |
| **Concurrency** | One operation at a time owns library and deployment state, and a named lock keyed to the data root allows only one app instance to use that root. Overlapping UI actions and a second process cannot interleave writes. |
| **Auditability** | Local-only events are appended to `data/logs/vimm.log`, rotating to three bounded archives. Nothing is uploaded or sent to any service. |
| **No execution** | The app itself does not run package code, scripts, installers, or payload content. The optional VIMM loader is a separate DLL the user installs and explicitly switches from probe to loading; when it loads, `.asi` code runs inside the game process. Opening a folder in File Explorer is a separate user-initiated action. |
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

CI stages exactly two standalone EXEs and `SHA256SUMS.txt` in a flat `publish/` folder and attaches them to each release tag, including `v1.0`. The committed `publish/` folder holds local reference copies; it is not the authoritative download source. Full instructions are in [BUILDING.md](BUILDING.md).

---

## Documentation

| Document | Purpose |
| --- | --- |
| [docs/PACKAGE_FORMAT.md](docs/PACKAGE_FORMAT.md) | `vmm-manifest.json` specification, value types, and path safety |
| [docs/FORMATS.md](docs/FORMATS.md) | Which formats are read, which are opaque payloads, and why RPF9 needs more than a parser |
| [BUILDING.md](BUILDING.md) | Building from source, running tests, and publishing the two release EXEs |
| [RELEASE_NOTES.md](RELEASE_NOTES.md) | Release history, including `v1.0 · stable` |
| [DISCLAIMER.md](DISCLAIMER.md) | Independence notice, scope boundaries, user responsibility, and notice-and-takedown |
| [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md) | Open-source libraries and license references included in builds |
| [CONTRIBUTING.md](CONTRIBUTING.md) | Contribution guidelines, IP hygiene, and licensing of contributions |
| [SECURITY.md](SECURITY.md) | Private vulnerability reporting and takedown requests |

---

## Legal and responsible use

- **License:** The original source code is licensed under the [MIT License](LICENSE).
- **Third-party content:** The MIT License does not cover mods, assets, trademarks, or game content supplied by users or third parties. See [DISCLAIMER.md](DISCLAIMER.md).
- **No affiliation:** The project is independent of all game publishers and developers and makes no product compatibility, endorsement, or support claims.
- **No hosted content:** This repository and its releases do not host user packages, game assets, or mod downloads, and do not link to third-party mod repositories.
- **No circumvention:** The app and its optional ASI loader do not bypass DRM, license checks, anti-cheat, or access controls, and do not decrypt proprietary containers. Disable the loader for online play; use it only with games you own.
- **User responsibility:** Only import and deploy content you have the rights to use, and follow the terms that apply to the target software.
- **Notice and takedown:** If you believe material in this repository or its release assets infringes your rights, use the private process in [SECURITY.md](SECURITY.md).

This section is a summary, not legal advice.

---

## Related projects & credits

VI Mod Manager is an independent local package manager and bundles no third-party tool code. Format research in the wider community informed the scope decisions documented in this repository:

- **PercyStar** by rpatty-dev — an independent, clean-room Rust explorer for `9FPR` (RPF9) archives and their payloads. It is **not bundled, linked, or called** by this application; it is credited here only as an upstream reference for public format documentation.
- **[Avalonia UI](https://github.com/AvaloniaUI/Avalonia)** — the MIT-licensed UI framework this app is built on.

See [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md) for the dependency list and licence references.

---

## License

The original source code is licensed under the [MIT License](LICENSE). Third-party components retain their own licenses — see [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md). The MIT License does not grant rights to any third-party mods, assets, trademarks, or game content.
