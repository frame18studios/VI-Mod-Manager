# Headless commands

VI Mod Manager can run its local checks without opening a window. Nothing here executes package
code, opens a network connection, or uploads anything.

```
vimm doctor [--json]       Check data, target, archives, overlaps and the journal
vimm list [--json]         List packages in load order
vimm verify [--json]       Hash every package against its import record
vimm plan [--json]         Show what deploy-all would write, with blockers
vimm lint <file> [--json]  Lint a manifest.json or package.zip
vimm receipt [--out FILE]  Markdown receipt of the current deployment
vimm diagnostics [--json]  Write a local support ZIP
vimm release-check [--repo DIR] [--build-ok] [--tests-ok] [--tests-total N] [--tests-failed N] [--require-signed]
                           Enforce the release checklist and write release-checklist.md
vimm saves backup|list|restore --folder DIR --profile ID [--id BACKUP] [--label TEXT]
                           Per-profile backup of a game save folder (restore re-backs up first)
vimm --version             Print the version
vimm help                  Show this list
```

Run with no command to open the app. A `vmm://install` link still opens the app as before.

## Options

| Option | Meaning |
| --- | --- |
| `--data-root <folder>` | Use a specific data root instead of the default or `VIMM_DATA_ROOT`. |
| `--json` | Machine-readable output. |
| `--out <file>` | Write a receipt to a file instead of standard output. |

## Exit codes

| Code | Meaning |
| --- | --- |
| `0` | Command completed and found no problems. |
| `1` | Problems found, no library at that root, or the command failed. |
| `3` | Another instance holds this data root. |

## Behaviour

- The command runs only when the first non-flag argument is a known command; otherwise the normal
  window starts.
- The same single-instance lock as the app is taken, so `doctor` cannot inspect a root that a
  running window is writing.
- `doctor` and `list` do not prune the recycle bin or save settings. `diagnostics` writes one ZIP
  under `data/diagnostics` and redacts user names and URL query strings.
- `verify` reads every package once; a mismatch or missing archive exits with `1`.
- `plan` is read-only: it prints per-package adds, replacements of existing files, script-file
  counts and blockers, then exits `1` if any enabled package is blocked.
- `lint` needs no data root. It accepts a manifest JSON file or a package ZIP and reports errors
  and warnings without modifying either.
- `receipt` prints Markdown (package names, SHA-256 values and deployed paths) for support posts;
  it writes nothing unless `--out` is given.

## Collection, delta, storage and snapshot tools

```text
vimm storage [--json]                     Per-package archive, deployed, backup and total bytes
vimm tree capture|verify|forget           Snapshot or compare the target folder
vimm conflicts [--json]                   Explain destination conflicts
vimm delta build <old> <new> [--out f]    Build a block delta for two files
vimm delta apply <source> <delta> [--out] Rebuild and verify a file from a delta
vimm collection check <pack> --folder <dir>
vimm collection install <pack> --folder <dir> --yes
vimm bridge mo2 <profile|modlist.txt> --out setup.vmmpack
```

- `storage` is read-only. Deployed bytes use the recorded uncompressed source sizes; backups are
  shared per original file, so the sum is an estimate rather than unique disk usage.
- `tree capture` records sizes and SHA-256 for files up to 1 MB. `verify` lists `ADDED`, `REMOVED`
  and `CHANGED` paths with the owning package where known, and exits `1` when anything differs,
  which makes it usable in a launcher or CI check. `forget` deletes only the stored snapshot.
- `conflicts` reads manifests only; it reports who wins a shared destination, and separately
  lists patch targets that two packages set, with the keys where their values differ. Patch
  targets are listed apart because a per-file override cannot stop a patch from applying.
- `delta` copies unchanged 64 KiB blocks and rebuilds the target with both SHA-256 values checked
  before the output replaces anything. It is a transport format for files, not an installer.
- `collection check` is offline and read-only: it hashes zips already in `--folder` and reports
  present, mismatched and missing entries. Only a SHA-256 match counts as verified; a name match
  also requires the pinned size. `install`
  imports the present packages and applies the collection metadata; it requires `--yes`, downloads
  nothing, and exits `1` when entries remain missing.
- `bridge mo2` reads a Mod Organizer 2 `modlist.txt` and writes a normal `.vmmpack`. Names and
  enabled states only: no packages, hashes, links or other-manager configuration are copied, and
  MO2 itself is never started or modified.
