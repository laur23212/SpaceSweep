# SpaceSweep

Find out what's really filling your drives — and clean it up. SpaceSweep shows a clear
storage overview for every drive, lists your programs biggest‑first **including the data they
hide outside their own folder** (like a video editor's 100 GB of downloaded stock footage),
finds folders left behind by programs you already removed, and lets you drill into any folder
to the exact culprit.

Available for **Windows** (a single `.exe`) and **Linux** (a self‑contained `AppImage`).

## Download

| Platform | File | Link |
|---|---|---|
| Windows 10/11 | `SpaceSweep.exe` | [Latest release](https://github.com/laur23212/SpaceSweep/releases/latest/download/SpaceSweep.exe) |
| Linux (x86‑64) | `SpaceSweep-x86_64.AppImage` | [Releases page](https://github.com/laur23212/SpaceSweep/releases) → newest `linux-v…` |

**Windows:** double‑click `SpaceSweep.exe`. It isn't code‑signed yet, so SmartScreen may warn —
click **More info → Run anyway**. Click **Install** (in the banner or Settings) to add it for your
user with a Start‑menu shortcut and optional automatic updates. See
[`SIGNING.md`](SIGNING.md) about the antivirus false‑positive and how signing fixes it.

**Linux:** `chmod +x SpaceSweep-x86_64.AppImage` and run it. Nothing to install — it bundles its
own Python, Cairo, SDL and font, so it runs on any modern 64‑bit desktop.

## What it does

Both versions share the same look and the same core: a storage overview, biggest folders and
files with drill‑down, delete to the Recycle Bin / Trash, and a searchable **Running programs**
list you can end a process from. The rest is tailored to each system.

**Windows**
- **Storage bar** split into Applications, Your files, App data, Possible leftovers, Windows &
  system, Recycle Bin and Free space — click any slice to open it.
- **Programs, largest first**, each sized to include the data it keeps in AppData, ProgramData
  and Documents. Per‑row **Uninstall** and **open folder**.
- **Clear cache** and **Reset to fresh install** for any program.
- **Force remove** for programs whose own uninstaller is broken (ends it, then removes its
  folders, services, shortcuts, startup entries and its entry in Windows' installed apps).
- **Leftover check** after an uninstall, **folders‑in‑use** detection with End‑task, Temp,
  Downloads and Recycle Bin, and **optional self‑update** (SHA‑256 verified, rolls back on failure).

**Linux**
- **Overview** with a ring and bar per drive (`/`, a separate `/home`, removable media),
  broken down into applications, your files, app data, caches, possible leftovers, system and trash.
- **Installed apps** from Flatpak, Snap, apt and desktop entries, each showing the data it keeps
  in `~/.config`, `~/.cache`, `~/.local/share` and `~/.var/app`.
- **Clear cache**, **Reset to fresh install**, and **Uninstall** through the app's package manager.
- **Possible‑leftovers** finder for orphaned config/cache/data folders, delete to the **XDG Trash**,
  and the same **optional self‑update** (swaps the AppImage in place, SHA‑256 verified).

Keyboard everywhere: ↑/↓ move, Enter open, Esc / Backspace back, Del delete; the mouse "back"
button works too, and on Running programs / app lists you can just start typing to search.

## Safety

- Nothing is deleted without asking. Deletions go to the Recycle Bin / Trash (on Windows, hold
  **Shift** to delete permanently).
- SpaceSweep refuses to delete the OS, whole drives, or top‑level system folders — you can still
  delete things *inside* them.
- "Leftovers" and "data it keeps" are matched by folder name, so open a folder and check it before
  deleting.

## Building it yourself

**Windows** — no Visual Studio needed. On Windows 10/11 double‑click `build.bat`; it uses the C#
compiler that ships with Windows and produces `SpaceSweep.exe`.

**Linux** — on a 64‑bit machine with `libcairo2`, `libsdl2-2.0-0` and `fonts-dejavu-core`
installed, run `linux/packaging/build-appimage.sh`. It fetches a relocatable Python, bundles the
Cairo/SDL chain and a font, and produces `SpaceSweep-x86_64.AppImage`.

## Releasing a new version

Both platforms build, self‑test and publish on GitHub Actions:

- **Windows:** bump `Version` in `src/Version.cs`, add a section to `CHANGELOG.md`, push. The
  Windows runner compiles it, tests install/update/uninstall, and publishes `vX.Y.Z` with
  `SpaceSweep.exe` + `SHA256SUMS` (marked *latest*).
- **Linux:** bump `APP_VERSION` in `linux/spacesweep/updater.py`, add a section to
  `CHANGELOG-linux.md`, push. The Ubuntu runner builds the AppImage, renders every screen
  headlessly, launches it under a virtual display, and publishes `linux-vX.Y.Z` with the AppImage
  + `SHA256SUMS`. Installed copies of each pick up their own updates.

## Repository layout

```
src/                 Windows app (C# / WinForms), built by build.bat
linux/               Linux app (Python + Cairo + SDL) and the AppImage build script
.github/workflows/   build.yml (Windows) and linux.yml (Linux AppImage)
CHANGELOG.md         Windows changelog          CHANGELOG-linux.md   Linux changelog
SIGNING.md           Code signing & antivirus false positives
```
