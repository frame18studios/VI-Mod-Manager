# VIMM ASI loader

`VIMM.dll` is the project's own x64 ASI loader. One binary, built from
`native/AsiLoader`, with no CRT redistributable and no network, injection, or
memory-patching code. It loads `.asi` files with `LoadLibraryW` from the folder
that contains the DLL and writes a local log of what it did. The manager installs
this one binary under the host name the game loads, so the game folder holds a
single DLL.

The game is never assumed. The loader resolves its own folder and the hosting
process path, and records both.

## Why it is installed under a host name

A game only loads a DLL by the name it imports, so this binary is installed under
the name the compatibility layer already imports (`winmm.dll` for Darner). Windows
resolves it from the game folder before the system copy, the loader's exported
stubs forward the host's real functions to `System32`, and the `.asi` files load.
This is the only automatic route; the name must match an actual import of the
process that runs the game. Do not guess it: read the game process's PE imports
and only use a DLL it actually imports and does not already ship.

There is no second `VIMM.dll` beside the game. The build artifact still has that
name, and a layer that loads an explicit path can point at the installed file.

Compatibility layers differ. Some load plugins by absolute path; some run the
game with its folder as the working directory and the standard DLL search order;
some redirect or copy the install. The log's `self=` and `process=` lines show
which case applies before any `.asi` is executed.

## Configuration

`VIMM\VIMM.ini` in the game folder, all keys optional. A `VIMM.ini` beside the
DLL written by an earlier build is still read, and the manager moves it into the
folder on the next install or mode change:

```ini
[loader]
; 1 (default) loads .asi files, 0 lists them only
enabled=1
; 1 lists files without loading them
probe=0
; 1 skips every .asi
safe_mode=0
; milliseconds to wait before scanning (0-60000)
delay_ms=0
```

Environment overrides, useful for a one-off session:

| Variable | Effect |
| --- | --- |
| `VIMM_PROBE=1` | Probe: list, do not load. |
| `VIMM_SAFE_MODE=1` | Skip all `.asi` files. |

## Load order

Files load in case-insensitive alphabetical order. To pin an order, add
`VIMM\asi-load-order.txt` (or, for older layouts, `asi-load-order.txt` beside
the DLL):

```text
# loaded first, in this order
01-core.asi
02-ui.asi
```

Listed files that exist load first; everything else follows alphabetically.
`VIMM-asi-order.txt` is accepted as a fallback name. Files ending in
`.asi.disabled` are ignored.

## Log

`VIMM\loader.log` in the game folder, or `%TEMP%\VIMM-loader.log` when the
folder is not writable. Each run records the loader version, time, its own path, the
hosting process path and PID, the mode, how many `.asi` files and disabled files
were found, then one line per file with `loaded:` or `failed:` and the Win32
error. Nothing is uploaded.

## Safety

- Loading a `.asi` executes native code inside the game. Deploy the loader only
  when the user asks for it, and start with probe mode.
- The loader never injects into another process, reads game memory, patches
  bytes, elevates, or opens a network connection.
- It does not unload, repair, or sandbox a plugin. A crashing `.asi` still
  crashes the game.
- The binary is unsigned until the project's signing setup covers native
  artifacts. Ship a SHA-256 with it and verify before deployment.
- x64 only. A 32-bit game is unsupported, not silently attempted.
- `winmm.dll`, `dinput8.dll` and `version.dll` are the supported proxy hosts
  today. `winmm.dll` forwards the timer API used by compatibility layers such
  as Darner (it imports `timeBeginPeriod`). Other hosts need their export
  surface added to `exports.def` and the forwarding stubs.
- RPF containers are not read, parsed, or written by the loader.

## Legal and responsible use

- No `.asi` plugin, mod, game file, game asset, key, or decryption routine is bundled. You supply every plugin, and you need a lawful copy of the game.
- Use the loader offline, in single-player, and with games you own. Disable it before playing online; it does not bypass anti-cheat or DRM and must not be used to evade either. Online use can lead to account penalties.
- The loader only calls `LoadLibraryW` on files you placed beside it. It does not patch memory, inject into another process, or contact a network service.
- The binary is built from `native/AsiLoader` in this repository. Verify its SHA-256 against a build you trust; it is unsigned until native signing exists.
- You are responsible for the plugins you load and for complying with the game's licence, terms, and local law. The project is independent and claims no endorsement or compatibility.

## Manager integration

The Game page (Integration tab) accepts any folder that contains the game or its launcher. It lists the top-level executables, uses one as the launch executable, and resolves the loader host DLL from the executable's PE import table against a safe allowlist (`winmm.dll` first, then `dinput8.dll`, `dsound.dll`, `version.dll`, `xinput*.dll`, `dxgi.dll` and similar), preferring an existing VIMM loader under any known host. The game folder is separate from the deploy target:

- **Install loader** writes the resolved host alias (for example `winmm.dll`) and `VIMM\VIMM.ini` with `enabled=0`. It
  refuses to overwrite a foreign host DLL or a `VIMM\VIMM.ini` containing keys the app did not
  write. If the installed loader is a different VIMM build (any PE image exporting
  `VIMM_LoadPlugins`, so older releases qualify), it is replaced with the bundled build. A
  `VIMM.dll` left beside the game by an older install is deleted when it is ours and kept when it is
  not. Installation is blocked while a process runs from the folder.
- **Probe only / Loading on** rewrites only the `enabled` key, after a confirmation that loading
  runs native `.asi` code inside the game.
- **Remove** deletes the host alias when it is a VIMM loader (the bundled build or a PE image
  exporting `VIMM_LoadPlugins`), plus a legacy `VIMM.dll` of ours, and the config only when it
  contains just this app's keys. `.asi` files and the `VIMM` folder stay.
- **Folder layout:** the only file written beside the game is the host alias.
  Everything else — config, log, and the manager's own `data`, `mods` and `backups` folders — lives
  under `VIMM`, so a portable copy in the game folder never adds folders to the game itself.
- **View log** shows the last 60 lines of the loader log for that folder.

The embedded copy lives at `src/Loader/VIMM.dll`; `native/build.ps1` refreshes it after a native
build so the app and the standalone artifact stay the same binary. Installing, changing the mode,
or removing the loader is preflighted: the folder must be writable and the game must not be
running (the manager refuses and never kills a process). Each change appends a local record to
`data/game-sessions.json` (newest 100), shown on the Game page (Sessions tab).

The Game page (Integration tab) also lists plugins from the game root and its `mods`/`plugins`
subfolders (enabled and `.asi.disabled`), summarizes the last
loader log run (loaded/failed) with a bounded copyable tail, edits `safe_mode` and `delay_ms`, pins a load order
(`VIMM\asi-load-order.txt`), and shows the session history on its own tab. A fingerprint of the game executable
(length, write time, capped SHA-256) is recorded with each session; a later change is reported as a
possible game update. Launching the game is an explicit, confirmed action and is never automatic.

The plugin list shows each plugin with its enabled state, folder, size, version metadata, SHA-256, the
deployed mod that provides it (when one does), a manifest summary and any failure recorded in the last
loader run.
Enable/disable renames only between `.asi` and `.asi.disabled` (refused while the game runs), and
failed plugins can be disabled in one confirmed step. A readiness checklist summarizes the folder,
loader, mode, plugins, last run, save folder and build label, and warns when the deploy target and
the game folder are different directories.

## Build

```powershell
./native/build.ps1
```

or:

```powershell
msbuild native/AsiLoader/ViModManager.AsiLoader.vcxproj /p:Configuration=Release /p:Platform=x64
```

Output: `artifacts/asi/VIMM.dll`. The .NET build does not build the loader; the
Windows workflow does, so a broken native build fails CI.
