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

That last row is the whole design: the manager moves files safely and reversibly. It is not an
asset editor, and it does not need to understand a texture or a model to deploy one.

A manifest may also declare `requires`, `manager_version` and `game_version`. These are read as
advisory metadata: the Library and pre-deploy plan show warnings for missing, disabled, undeployed
or version-mismatched dependencies, but nothing named in a manifest is installed, downloaded or
executed.

For the current local workflow, a GTA VI Xbox folder launched by an external runner is just a
target folder. The app can observe known executable names there and deploy loose files. It does
not identify an official PC SKU, claim compatibility, or rewrite `.rpf`/`.rpf9` containers.

## Why RPF9 is different

`.rpf` and `.rpf9` files are handled as **single opaque payloads**. The manager does not list,
parse, decrypt or rebuild their contents, and it ships no container reader, no keys, no
key-extraction routines, and no material from pre-release builds. It can copy a whole container
to a destination and restore that exact file on unload.

To inspect what is inside an RPF9 archive, use an external explorer such as
[PercyStar](https://github.com/rpatty-dev/PercyStar). It is an independent third-party project
under its own non-commercial copyleft licence. VI Mod Manager does not bundle it, reuse its code,
invoke it, or claim any compatibility with it. Use it only with archives you are authorized to
inspect, and follow its licence and the terms of the software involved. The project is credited
in `THIRD-PARTY-NOTICES.md` as a reference only.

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
