# Format support: what the manager reads, and what it deliberately does not

This page answers one question: **which file formats does VI Mod Manager actually need?**
It is a factual support matrix, not a roadmap promise.

## What is read, and how

| Input | How it is handled |
| --- | --- |
| `.zip` with `vmm-manifest.json` | Fully parsed: metadata, typed variable schema, per-file destinations, optional config target. This is the canonical package format. |
| `.zip` with legacy `vi-mod.json` | Parsed with the same rules; `vmm-manifest.json` wins if both exist. |
| `.zip` without a manifest | Catalogued as a manifest-less package. Every safe entry is auto-mapped to a destination and can be deployed, or the package can be kept inert. |
| Unpacked folder | Packed into a `.zip` package on import, then treated exactly like an archive. |
| Single loose file | Wrapped into a one-file package whose destination is its own file name. |
| Direct `https://` link returning a `.zip` | Streamed to a temporary folder, hashed while downloading, ZIP signature checked, then inspected exactly like a local archive. |
| `.7z`, `.rar` | Unpacked once through SharpCompress, then inspected and imported like any other package. Password-protected and split-volume archives are refused. |
| `.oiv` | Parsed as inert data only: a root `assembly.xml` contributes plain loose `<add>` files; archive, text and script commands are refused and never executed. |
| `.rpf`, `.ytd`, `.ydd`, `.yft`, `.ymap`, `.meta`, `.pak`, `.dds`, `.png`, `.dll`, `.lua`, … | Treated as **opaque payload bytes**. They are copied to a destination you chose and restored on unload. Nothing is decoded, executed or rewritten. |

That last row is the whole design: the manager deploys mod files safely and reversibly. It is not an
asset editor, and it does not need to understand a texture or a model to deploy one.

A manifest may also declare `requires`, `manager_version` and `game_version`. These are read as
advisory metadata: the Library and pre-deploy plan show warnings for missing, disabled, undeployed
or version-mismatched dependencies, but nothing named in a manifest is installed, downloaded or
executed.

The app currently works with a local folder selected by the user. It can show limited executable
name hints and deploy loose files, but it does not identify a supported game edition or build,
claim game compatibility, or rewrite `.rpf`/`.rpf9` containers. Game- and launcher-specific
integration is deferred; compatibility-layer launchers vary and are not auto-detected.

## App data root schema (v1.0 compatibility)

VI Mod Manager keeps everything local in a data root. Every JSON document it owns is written as a
small versioned envelope:

```json
{ "schemaVersion": 1, "data": { /* … */ } }
```

- **Legacy v0.3–v0.5 documents are schema 0.** An unversioned document (the plain
  `settings.json`, `mods.json`, `history.json`, `profiles.json`, `script-sets.json`, or
  `deployment-journal.json` written by earlier builds) is read as version 0 and migrated to the
  versioned envelope by the next normal save. Unknown fields are preserved.
- **v1.0 reads every v0.3–v0.5 root.** Legacy roots are opened and upgraded in place on the first
  write; they are never replaced with fresh defaults.
- **A newer root is refused.** If `schemaVersion` is higher than this build supports, VI Mod
  Manager shows a blocking startup message and leaves the data root byte-for-byte untouched. Open
  it with a newer matching build or choose a different `VIMM_DATA_ROOT`. It is never silently
  overwritten, quarantined, or reset to defaults.
- **Truly corrupt isolated JSON is different.** A document whose *bytes* cannot be parsed is not a
  newer schema. A single corrupt app-data file is moved aside to `*.corrupt-*`, preserved, and
  replaced with an empty in-memory default; the rest of the root is unaffected. A newer
  `schemaVersion` is never quarantined.
- An invalid schema marker (for example a non-integer or negative `schemaVersion`) blocks startup
  without changing the file.

## Whole-file handoff

The Target page can list registered whole-file types in that folder by name and size. It can copy
a path or export a metadata-only JSON inventory for an external tool you choose; the manager
itself opens no container and launches no tool. `.rpf` and `.rpf9` are built in. Extra labels come
from bounded, data-only descriptors in `data/adapters/*.vmmadapter.json`:

```json
{
  "id": "my-type",
  "name": "My opaque type",
  "extensions": [ ".ext" ],
  "note": "Whole file only."
}
```

Only those four fields are accepted. Unknown fields — including commands, DLL paths or tool
arguments — are refused, as are duplicate ids or extensions. A descriptor changes the inventory
label only; it does not add parsing, decryption, rebuilding or execution.

## Why RPF9 is different

`.rpf` and `.rpf9` files are handled as **single opaque payloads**. The manager does not list,
parse, decrypt or rebuild their contents, and it ships no container reader, no keys or
key-extraction routines. It can copy a whole container to a destination and restore that exact
file on unload. VI Mod Manager makes no recommendation about third-party archive tools and claims
no compatibility with them.

This project does not implement RPF9 reading, repacking, or asset editing:

1. Its role is folder deployment: users supply packages, and the manager tracks and reverses
   those writes. No container parsing is needed for that.
2. A container writer would need a documented, legally obtained format source and would be a far
   larger commitment than a folder deployer.
3. Runtime asset overrides require a game-side loader or a proprietary asset compiler. Neither is
   included here, and neither is needed to move loose files safely.

## What a fully functional editor would still need

Ordered by dependency, not by wish:

1. **A public, documented container spec plus a legally obtained sample** to validate a reader
   against. Without both, any parser is guesswork that cannot be tested.
2. **A format-neutral archive adapter layer.** The current target registry already resolves a
   folder; an archive adapter would sit beside it and expose `List()` / `Read()` / `Write()`
   without the manager ever knowing which game the archive belongs to.
3. **Payload handlers** (texture, model, audio, text) each shipped as separate, optionally
   installed components with their own licences — never in the base MIT package.
4. **Validation inside the game.** That requires launching the game, which this tool will not do;
   the equivalent guarantee it can offer is hash-verified deployment plus a restore path, which
   is already implemented.
