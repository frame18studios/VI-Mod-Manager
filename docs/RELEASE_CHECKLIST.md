# Release checklist

Described by `ReleaseChecklist.Evaluate(...)`; the current GitHub workflow does not invoke the
evaluator, so these checks are not yet an automatic release block. No telemetry, no auto-updater,
no package execution, no privilege escalation. No committed secrets. Nothing is uploaded.

## Required gates

- [ ] **Release build succeeds** — `dotnet restore ViModManager.slnx`; `dotnet build src/ViModManager.csproj -c Release`.
- [ ] **Full test suite passes** — `dotnet test tests/ViModManager.Tests.csproj -c Release --nologo`.
- [ ] **Test suite present** — `tests/` with ≥1 test.
- [ ] **App version agrees** — `AppInfo.Version`, `DisplayVersion`, `.csproj` `Version`/`FileVersion`/`AssemblyVersion` match.
- [ ] **Release tag agrees** — `v*` tag and a matching `RELEASE_NOTES.md` heading match the app version. A `v1.0` tag requires `AppInfo.Channel=stable`.
- [ ] **Data schema versioned** (`DataSchema.CurrentVersion` ≥ 1; v0.3–v0.5 read; newer refused).
- [ ] **No telemetry.**
- [ ] **No auto-updater.**
- [ ] **Manager never executes package code.** (The optional game-side ASI loader is a separate, explicit opt-in action; see `docs/ASI_LOADER.md`.)
- [ ] **No privilege escalation.**
- [ ] **Signing status honest** (`signed:false` / "unsigned" unless externally signed; never claim signed).
- [ ] **Signed release (if required)** — external SignPath/`dotnet sign`/`signtool`; see `docs/RELEASE_SIGNING.md`. Required only when `RequireSignedRelease=true`.
- [ ] **No stage-as-level wording in docs.**
- [ ] **No committed secrets in docs.**
- [ ] **No accidental package-execution path added.**

## Advisory

- [ ] `docs/FORMATS.md`, `docs/RELEASE_SIGNING.md`, `docs/ROADMAP.md`, `docs/RELEASE_CHECKLIST.md`, `README.md`, `LICENSE`.
- [ ] `SHA256SUMS.txt` + `RELEASE-MANIFEST.json` produced for release artifacts.
- [ ] `AppInfo.SigningStatus` reflects reality.

## Accessibility

- [ ] Keyboard reachable; no keyboard trap; logical tab order.
- [ ] `AutomationProperties.Name`/`HelpText` on interactive controls.
- [ ] Visible focus; safe-default focus (Cancel on confirm; OK on info).
- [ ] Esc cancels dialogs; Enter activates; `Ctrl+K`, `Ctrl+F`, `Ctrl+D`, `Ctrl+Z`, `Ctrl+1..8`, `F5`.
- [ ] WCAG-style contrast + minimum target size retained.
