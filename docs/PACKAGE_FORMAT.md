# VI Mod Manager Package Format

VI Mod Manager treats package payloads as data. It does not execute them or inspect proprietary binary containers. An optional plain-JSON manifest named **`vmm-manifest.json`** at the root of a `.zip` archive (or unpacked folder) provides metadata, typed settings, and explicit file mappings. The older `vi-mod.json` name remains supported for existing packages; if both names are present, `vmm-manifest.json` takes precedence.

> **Responsible use:** Packages are supplied by you. Only import and deploy content you have the rights to use, and follow the terms that apply to the target software. VI Mod Manager does not host, download, or bundle third-party packages; the only bundled package is the original demo described below. It does not bypass DRM, license checks, or anti-cheat systems. See [DISCLAIMER.md](../DISCLAIMER.md).

---

## Accepted Inputs

| Input | Behavior |
| --- | --- |
| **`.zip` archive** | Imported directly into `mods/`. Uses root `vmm-manifest.json` if present; otherwise safe entries auto-deploy to matching relative paths. |
| **Folder** | Packed safely into a `.zip` inside `mods/` (ignoring symlinks/junctions). Uses root `vmm-manifest.json` if present. |
| **Single file** | Wrapped in a manifest-free `.zip` so any standalone asset can be tracked, enabled/disabled, and deployed reversibly. |
| **`.7z` / `.rar`** | Unpacked once, then inspected and imported like any other package. Password-protected and split-volume archives are refused. |
| **`.oiv`** | Root `assembly.xml` is read as inert data. Plain loose `<add>` files are imported; archive, text, XML, PSO, delete and script commands are refused with counted reasons. Nothing is executed. |

---

## `vmm-manifest.json` Example

```json
{
  "id": "example-package-demo",
  "name": "Example Package Demo",
  "version": "1.0.0",
  "author": "VI Mod Manager",
  "description": "A harmless demo package for testing the values editor, load order, and reversible deploy/unload flow. Writes only demo text files and a generated JSON config.",
  "kind": "Config",
  "requires": ["Example Base >= 1.0"],
  "manager_version": ">= 0.3",
  "settings": [
    {
      "key": "scale",
      "label": "Scale",
      "type": "float",
      "default": 1.0,
      "min": 0.1,
      "max": 10.0,
      "step": 0.1,
      "description": "A numeric value with a bounded range."
    },
    {
      "key": "preset",
      "label": "Preset",
      "type": "choice",
      "options": ["relaxed", "standard", "focused"],
      "default": "standard",
      "description": "Preset stored in the generated config."
    },
    {
      "key": "show_debug",
      "label": "Show debug note",
      "type": "bool",
      "default": false
    },
    {
      "key": "item_count",
      "label": "Item count",
      "type": "int",
      "default": 25,
      "min": 1,
      "max": 200,
      "step": 5
    },
    {
      "key": "label",
      "label": "Save label",
      "type": "text",
      "default": "Example Run"
    }
  ],
  "config": { "file": "packages/example-package-demo/settings.json" },
  "files": [
    { "source": "payload/install-note.txt", "destination": "packages/example-package-demo/install-note.txt" },
    { "source": "payload/demo-info.json", "destination": "packages/example-package-demo/demo-info.json" }
  ]
}
```

### Legacy manifest name

Packages created with the earlier `vi-mod.json` filename continue to import. New packages should use `vmm-manifest.json`. Both files use the same JSON schema.

### Top-Level Fields

| Field | Required | Description |
| --- | --- | --- |
| `id` | Recommended | Stable identifier. Derived from filename if omitted. |
| `name` | Recommended | Display name shown in the Library. |
| `version`, `author`, `description` | Optional | Metadata shown in package details. |
| `kind` (or `category`) | Optional | Asset category badge (`Texture`, `Model`, `Script`, `Audio`, `Archive`, `Config`, `Other`). Auto-detected if omitted. |
| `settings` (or `variables`) | Optional | Array of typed configuration fields rendered in the UI. |
| `requires` / `requirements` / `dependencies` | Optional | Strings or objects naming other packages and optional version constraints. Advisory only: they produce warnings in the Library and pre-deploy plan; the manager never installs, downloads or executes anything they name. |
| `manager_version`, `game_version` | Optional | Advisory version declarations. Manager constraints are compared with the running build; game versions are shown as a note because this mod manager does not verify game versions or claim compatibility. |
| `config.file` | Optional | Relative destination inside the target folder where typed JSON values are written on deployment. When the file already exists as a JSON object, the generated values merge into it: only keys declared in `settings`/`variables` or saved as custom entries are updated, and every other key is preserved. Existing configs are read only up to 4 MiB, 4,096 top-level keys and nesting depth 32; a larger, malformed or non-object file is replaced after the normal backup. A sync whose owned values are already current writes nothing. Packages may share a `config.file` destination; keys from each package compose, the most recent write wins on an overlapping key, and unloading a package restores the file that was there before its write. |
| `files` | Optional | Array of `{ "source": "...", "destination": "..." }` copy mappings that always deploy. |
| `file_groups` | Optional | Array of named, selectable file-mapping groups for variants. Groups are alternatives; selected groups add mappings to the base `files` list. |
| `patches` | Optional | Array of `{ file, set }` objects that set declared keys in an existing text config. JSON keys are dotted paths, INI keys are `Section.Key` (or a bare key before any section), and XML keys are element paths such as `config/graphics/quality`. Only the declared keys change; comments, other keys and sibling elements survive, and unload restores the original through the normal backup chain. Targets are read within 4 MiB, XML never resolves a DTD or entity, and an unparseable file fails the install instead of being overwritten. Each target must differ from every deployed `files`/`file_groups` destination and from `config.file`; the pre-deploy plan rejects both collisions and includes the patch output size. |

---

## Supported Setting Types

| Type | Control | Supported Properties |
| --- | --- | --- |
| `bool` | Toggle switch | `default`, `description` |
| `int` | Integer stepper | `default`, `min`, `max`, `step`, `description` |
| `float` | Decimal stepper | `default`, `min`, `max`, `step`, `description` |
| `choice` | Dropdown | `options`, `default`, `description` |
| `text` | Text box | `default`, `description` |

Custom key/value string entries can also be added to any package directly in the Library UI.

### Dependency declarations

A requirement can be a string (`"Base Pack >= 1.2"`), a mapping (`{ "id": "Base Pack", "version": ">= 1.2", "optional": true }`), or an object under `requires`, `requirements` or `dependencies`. Accepted operators are `>=`, `>`, `<=`, `<`, `=`/`==`, `^` (minimum), `~` (exact) and a trailing `+` (minimum). A bare version is treated as a minimum.

Warnings are produced when a required package is absent from the library, disabled, not deployed, or deployed with an incompatible version. Optional entries never warn about absence. `manager_version` is compared with the running build; `game_version` is only reported as a note, with no compatibility claim.

### Conditional file groups

A manifest can offer optional variants without shipping different archives. Each group needs a unique token `id`, optional `label`, `description` and `default` flag, plus a `files` array using the same source/destination shape as the base list:

```json
"file_groups": [
  {
    "id": "textures-2k",
    "label": "2K textures",
    "default": true,
    "files": [ { "source": "variants/2k.png", "destination": "mods/example/textures/sky.png" } ]
  },
  {
    "id": "textures-4k",
    "label": "4K textures",
    "files": [ { "source": "variants/4k.png", "destination": "mods/example/textures/sky.png" } ]
  }
]
```

The user chooses groups in the Library. Group ids are validated as safe tokens, group file counts are bounded, and the final base-plus-selection mapping is rechecked for duplicate destinations before deployment. Choices are stored on the package record and included in `.vmmpack` modlists.

The Mod Maker can also convert a FOMOD archive into a normal package: the declared `<file>` and `<folder>` mappings are written as `file_groups`, `requiredInstallFiles` mappings become the base `files` list, and the `fomod/` folder is excluded from the result. Declarations with unsafe or missing sources are skipped and reported in the conversion notes rather than guessed at. The converted archive is an ordinary package with a `vmm-manifest.json`; nothing from the source archive is executed.

A package that declares its own manifest uses those groups. If a package has no manifest but contains a standard `fomod/ModuleConfig.xml`, its explicit `<file>` and `<folder>` declarations become selectable groups in the Library. Sources are matched against the archive after the same single-wrapper stripping used by auto-deploy, destinations are path-validated, unreferenced files form the always-deployed base set, and every FOMOD option starts unselected.

Group `type` attributes are honored: `SelectAll` includes every option of the group without a choice, `SelectExactlyOne` (the default for `<requiredGroup>`) refuses two selected options, and `SelectAtMostOne` refuses more than one. A required group with nothing selected deploys nothing from that group, so importing and saving a selection stay possible. Declared `conditionFlags`, `<flagDependency>`, `<fileDependency>` and `dependencyType` rules are evaluated declaratively: file requirements are checked against the archive when the options are built, and flag requirements against the flags of the chosen options. Unmet options are skipped, never executed. Installer scripts, custom installer logic and condition-gated file installs are never run.

A JSON Schema for this file is in [`vmm-manifest.schema.json`](vmm-manifest.schema.json), with a copyable starter in [`manifest-template.json`](manifest-template.json).

---

## What Manifests Cannot Do

A manifest is plain data. It cannot execute code, install services, create scheduled tasks, request elevation, or access the network. Declared paths are validated before any copy, and payload files are treated as opaque bytes.

---

## Path Safety & Backups

Every relative path (`files[].source`, `files[].destination`, `config.file`, and auto-detected ZIP entries) is validated against the target folder and rejected if it:

- Is empty, absolute, or begins with `/` or a drive letter (`C:`);
- Contains `.` or `..` traversal segments, Windows-reserved device names, or invalid filename characters;
- Resolves outside the chosen target directory after normalization;
- Passes through an existing symbolic link or junction inside the target folder;
- Duplicates another destination in the same package, including the generated `config.file` destination (compared case-insensitively, as Windows does).

The selected target is resolved through a local folder adapter. The manager can read known executable names inside that folder as hints, and it blocks deployment when a process is running from the folder or the folder is read-only. It never opens proprietary containers, identifies an official PC SKU, or claims compatibility; it only describes and writes into the folder you select. Data-only adapter descriptors can add labels for whole-file inventory, but they cannot change this deployment boundary or execute code.

ZIP archives are checked for structural ambiguity: duplicate entry names are rejected because they would make a destination plan ambiguous. There are no artificial compressed-size, expanded-size, per-entry, entry-count, or compression-ratio caps. Payload bytes stream directly to disk, so a 70 GB asset is handled the same way as a small file, subject only to available disk space and the filesystem. Manifest text is bounded during inspection so a malformed archive cannot exhaust memory; payload sizes are never capped. Manifests are read as UTF-8 JSON; a manifest that is not valid JSON is rejected without executing anything.

Before replacing any existing file in the target folder, VI Mod Manager copies the original once into a content-addressed store at `backups/blobs/<prefix>/<sha256>` and records both the original backup hash and the deployed file's SHA-256 hash. Identical originals from overlapping mods share one blob; unload prunes blobs no deployed package references. The copy and full SHA-256 are computed in one streaming pass, so a 70 GB asset is not read twice. The stored package hash is verified before any file is written; a changed archive is refused until it is re-imported. On unload, every file is preflighted first. If the deployed file was modified outside the manager, or a required backup is missing or damaged, the unload is refused and the deployment record is kept so no files are stranded.

Every destructive step is recorded in a local `deployment-journal.json` before a destination is touched. On the next launch, an interrupted install is rolled back (before commit) or completed (after commit), and interrupted unloads or config writes are finished. If recovery cannot verify a safe state, the journal is kept and the UI shows a warning instead of risking a partial deployment.

The manifest above is the exact manifest used by [`examples/example-package-demo.zip`](../examples/example-package-demo.zip), a harmless text-and-JSON reference package.
