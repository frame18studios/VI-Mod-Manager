# VI Mod Manager roadmap

Three work areas. VI Mod Manager stays **local-only**: no telemetry, no auto-updater, no
privilege escalation, and the manager never executes package code. Destructive operations are
reversible or explicitly blocked. An optional, user-enabled game-side ASI loader can load `.asi`
native code inside the game itself; that is a separate, explicit action described in
`docs/ASI_LOADER.md`. This document uses stage names, not stage-as-level wording.

## Data safety (implemented)

**0.1 Data-format freeze + migration.** Every app-data JSON document is a versioned
`{ "schemaVersion": 1, "data": … }` envelope for `settings.json`, `mods.json`, `history.json`,
`profiles.json`, `script-sets.json`, `deployment-journal.json`, `baselines.json`, `trash.json`,
`undo.json`. Legacy unversioned v0.3–v0.5 documents are schema 0 and migrated stepwise on save;
unknown fields are preserved. **v1.0 reads every v0.3–v0.5 root** and refuses newer roots with a
blocking startup message, never overwriting or resetting them. Truly corrupt isolated JSON is
preserved separately, not treated as a newer schema. **v1.0 is the stable release** and reads
every v0.3-v0.5 root; the schema contract is version 1.

**0.6 Baseline drift detection.** `data/baselines.json` records original target bytes and deployed
hashes on first deploy. Unsafe unload/restore is blocked when a target file changed or vanished
outside the manager; the dashboard warns. Recorded baselines are never silently overwritten.

**0.2 Trash + one-step undo.** `data/trash/` with a versioned manifest. Removing a package moves
its archive to trash and keeps package + override metadata; clearing the activity log moves
restorable archives to trash; a trash bin restores or empties. One-step undo records reverse
**deploy, unload, replace, repair, library deduplication, clear-history, remove** (and profile /
script-set deletion). Retention is configurable; emptying trash is explicitly permanent.

## Release engineering (partially wired)

**Diagnostics bundle.** `DiagnosticBundle.Create(...)` writes a local-only `data/diagnostics/*.zip`
(no upload, no telemetry) with a manifest, safety summary, bounded logs, and corrupt markers.
The Settings action now passes settings for a redacted snapshot. Review redaction and confirm the
bundle contents before asking users to share it. Package contents are not copied.

**Performance budget + progress/ETA.** `OperationProgress` / `ProgressReporter` can emit
`{operation, stage, current, total, message, bytesProcessed, totalBytes, elapsed, estimatedRemaining}`
to an in-process `IProgress<OperationProgress>`. Bulk deploy now supplies an observer: the header
bar switches to determinate progress with the package name and a linear ETA. Budget checking still
runs after bulk deploy only, there is no RAM/startup budget, and no benchmark has been published.
These limits are advisory and are not benchmark results.

**Signed releases/packages.** Offline `ReleasePackaging.Pack` → ZIP + `SHA256SUMS.txt` +
`RELEASE-MANIFEST.json`; `ReleasePackaging.Verify(..., requireSigned)`. `ReleaseSigning` verifies
Windows Authenticode on a signed PE and **never** signs or stores a key. Cryptographic signing is
an external step; unsigned artifacts are labelled `signed: false`. The current GitHub workflow does
not use the packaging or verification helper, and no signer is configured. See
`docs/RELEASE_SIGNING.md`.

## Quality gate (in progress)

**Accessibility / input work.** Shared `Ui` factories make interactive controls keyboard-focusable
(`IsTabStop`) and set `AutomationProperties.Name`/`HelpText`; `IconBtn` names actions not glyphs;
`Field`/`Search`/`Readout` named. `Dialogs`: Esc cancels; safe-default focus (**Cancel** on
confirm/deploy, **OK** on info); Enter on a focused control; text-field Enter; no keyboard trap.
Command palette: `Ctrl+K`, arrow keys, Enter, Esc. Global shortcuts: `Ctrl+F` search, `Ctrl+D`
deploy, `Ctrl+K`, `Ctrl+1..0`, `F5`, **`Ctrl+Z` one-step undo**. Nothing removes existing
confirmations. A manual keyboard, screen-reader, scaling, and contrast pass is still needed.

**Delta updates (implemented).** `DeltaUpdate` builds and applies a format-agnostic block delta
(64 KiB SHA-256 blocks, copy/literal chunks). Source and result hashes are verified before output
replaces anything. Available as `vimm delta build|apply`; it is not yet wired into package updates.

**Offline collection v2 (implemented).** `.vmmpack` v2 pins package size when known and can be
matched against zips the user already has. `CollectionResolver` hashes the folder and reports
present / mismatch / missing plus extras; `collection install --yes` imports only verified
packages, then applies load order and settings. Nothing is hosted or downloaded. v1 packs still
read. The app exposes this as **Offline collection** on Profiles.

**Three-way conflict explanation (implemented).** `ConflictExplainer` names every claimant for a
destination, which keys each package declares, and where two packages set one key differently.
`PatchConflicts` covers patch targets that are not shipped by either package, shown separately
because a per-file override cannot stop a patch. Available per conflict in Load order and through
`vimm conflicts`.

**Pristine whole-tree baseline (implemented).** `TreeBaselineStore` records a metadata + SHA-256
snapshot of the target folder on demand and later reports added, removed and changed files with
the owning package. `vimm tree capture|verify|forget`; Target page has Record / Compare / Forget.
Unlike per-mod baselines, this is never written automatically.

**Storage ledger (implemented).** `MeasureModStorage` estimates each package's archive, deployed
source bytes and backup bytes; shown in Settings and `vimm storage`. Backup bytes are shared per
original file, so totals are advisory.

**Saved targets (implemented).** `AppSettings.SavedTargets` keeps up to 12 folders locally. The
Target page lists them with Use/Remove; saving a path records it.

**Mod Organizer 2 bridge (implemented).** `ImportBridges.ReadMo2Profile` turns a MO2
`modlist.txt` into a metadata-only `.vmmpack` (`vimm bridge mo2`). No other manager is started or
modified, and no packages, hashes or links are invented.

**High-contrast preset and focus rings (implemented).** The theme list includes a black/white
focus-yellow preset, and Buttons, ToggleButtons, TextBoxes, ComboBoxes and CheckBoxes show a
visible focus border. Navigation items carry automation names and shortcuts in help text. A real
screen-reader, scaling and manual contrast pass is still required, and text is English-only (no
localization infrastructure yet).

**Profile switching.** `SwitchProfile` applies a saved profile and reconciles the target: packages
the profile disables are unloaded, enabled packages that are not deployed are installed in load
order, and packages that already match are left alone. It reuses the incremental and hard-link
paths, but it is not yet a desired-link-set diff (the roadmap's hard-link flip), so a switch still
costs one operation per changed package.

**Headless CLI.** `vimm doctor|list|verify|plan|lint|receipt|storage|tree|conflicts|delta|collection|bridge|diagnostics|help`
with `--json`, `--data-root` and `--out`. `plan`, `lint`, `receipt`, `verify` and `doctor` are read-only; the same
single-instance lock as the app is taken. `plan` and `lint` cover the curator/author workflows;
`deploy` and `unload` are deliberately not exposed yet because a headless write path needs its own
confirmation and receipt design. See `docs/CLI.md`.

**Impact report.** The deploy dialog now separates new files, replacements of existing files, and
script-like files (`.lua`, `.asi`, `.cs`, `.js`, `.py`, `.bat`, `.cmd`, `.ps1`), alongside write and
backup bytes. Nothing is executed; the count is descriptive only.

**Mod Doctor rules.** Health now also reports deployed-but-disabled packages, enabled-but-not-
deployed packages, dependency warnings across enabled packages, and low free space on the target
volume, each with a direct action.

**Release-checklist evaluator.** `ReleaseChecklist.Evaluate(...)` + `Render` can report failed gates;
`docs/RELEASE_CHECKLIST.md` describes them. The evaluator is not called by the GitHub workflow, so
it does not currently block a tag or release. The workflow does enforce matching app/project/tag
versions, a matching release-note heading, and a stable channel for a `v1.0` tag. Connect the full
evaluator only when its inputs come from actual build, test, and signature results. **No
level-as-name labels.**

## Game integration (Darner binding implemented)

An x64 ASI loader (`VIMM.dll`, see `docs/ASI_LOADER.md`) loads `.asi` files from its own folder,
forwards the host DLL's exports when used as a proxy (`winmm.dll`, `dinput8.dll`, `version.dll`),
and can run in probe mode that only logs. It never injects into another process, patches memory,
elevates, or uses the network. Compatibility layers vary, so the loader records its own path and
the hosting process path instead of assuming an executable.

Verified against Darner: `darner.exe` imports `winmm.dll` and loads it from the game folder; the
loader then loads `.asi` inside the Darner process. The Target page detects `darner.exe`, installs
the embedded loader as `winmm.dll` (hard link with copy fallback), switches between probe and
loading, shows the last run, and removes only files whose hash it wrote. It refuses a foreign
`winmm.dll`, a changed loader, or a config it did not create, and blocks while Darner runs.

Preflight (writable folder, game not running), explicit launch, local session records
(`data/game-sessions.json`), plugin inventory, log summary, safe-mode/delay config, load-order
editing, and a game-executable fingerprint are implemented; launch is always a confirmed user
action. RPF containers remain opaque.

## Implemented in this pass

- **Explicit game launch.** The Target page can start Darner after a confirmation; it refuses while
  the game runs and records a session. It is never automatic.
- **Per-profile save backups.** `vimm saves backup|list|restore --folder DIR --profile ID`; a restore
  first backs up the current folder and verifies every SHA-256.
- **Game build labels and compatibility hints.** A build fingerprint can be named once; mods whose
  declared game version differs are flagged (ranges are "unverified", never guessed).
- **Mod update manager.** Saved source links can be checked read-only and, after confirmation,
  downloaded and applied through the normal replacement path (old package kept for undo).
- **Dependency ordering.** A plan orders declared dependencies before dependents and reports
  missing, disabled and cyclic requirements.
- **Profile switch plan + undo.** The desired-state package diff is computed before applying, and
  one-step undo restores the previous deployed set. It is still one operation per changed package,
  not a hard-link flip.
- **CI release enforcement.** `vimm release-check` is wired into the Windows workflow; checksums
  are already produced. Cryptographic signing remains an external step.
- **RPF/RPF9** stay deliberately opaque: no public format spec is implemented, and the external
  handoff (copy path, reveal, export inventory) remains the supported route.
