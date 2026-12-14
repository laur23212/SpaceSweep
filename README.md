# SpaceSweep

A Windows storage cleaner with a clear storage overview for every drive. It shows what is filling your drive, which programs are biggest **including the data they hide in Documents / AppData / ProgramData**, and folders left behind by programs you already uninstalled.

## What it does

- **Storage bar**: one coloured bar for the drive: Applications, Your files, App data, Possible leftovers, Windows & system, Recycle Bin, Other and Free space. Click a category to open it.
- **Programs, largest first**: every installed program with its real size on disk plus the data it keeps outside its own folder (e.g. a video editor's 100 GB of downloaded stock footage in Documents). Each row has an **Uninstall** button and an **open folder** button.
- **Leftover check after uninstalling**: after you uninstall from SpaceSweep, it waits for the uninstaller to finish and then lists the folders that program left behind.
- **Possible leftovers**: big folders in AppData, ProgramData, Documents and Program Files that no installed program seems to own.
- **Drill down**: double-click (or press Enter) on any folder to see its subfolders by size, as deep as you like. Every folder has an **open in File Explorer** button and a **Delete** button (goes to the Recycle Bin; hold Shift to delete permanently).
- **Largest files**, **Temp folder**, **Downloads**, **Recycle Bin** (with Empty button).
- **Folders in use**: if Windows says a folder is "open in another program", SpaceSweep shows which programs are using it and lets you end them, then deletes it.
- **Running programs**: every running program by memory. Start typing to search, end it with one click.
- **Force remove**: for programs whose own uninstaller is broken. Removes their folders, services, shortcuts, startup entries and Windows entry.
- **Install and updates (optional)**: install SpaceSweep on your PC from Settings, then let it check GitHub for new versions and update itself. Downloads are verified with SHA-256, and a failed update rolls back.

Keyboard: ↑/↓ move, Enter open, Esc / Backspace back, Del delete. The mouse "back" button works too.

## Running it

Download `SpaceSweep.exe` from the [latest release](../../releases/latest) and double-click it. Windows SmartScreen may warn because the file isn't signed: click **More info → Run anyway**. Click **Install** in the banner (or in Settings) to install it for your user, with a Start menu shortcut and automatic updates.

## Releasing a new version

Bump the version in `src/Version.cs`, add a section to `CHANGELOG.md`, and push. The GitHub build compiles it, tests it on Windows and publishes release `vX.Y.Z` with `SpaceSweep.exe` and `SHA256SUMS`. Installed copies pick it up.

Click **Run as admin** (top right) to also measure protected folders.

## Linux (AppImage)

SpaceSweep is also available for Linux as a self-contained AppImage — a separate app that shares the look but is built for Linux internals (mounts, `/proc`, Flatpak/Snap/apt, the XDG trash and `~/.config`/`~/.cache`/`~/.local/share`). Download `SpaceSweep-x86_64.AppImage` from the releases page, `chmod +x` it, and run it. It bundles its own Python, Cairo and SDL, so there's nothing to install. The source and build script are in `linux/`.

## Building it yourself

No Visual Studio needed. On Windows 10/11 just double-click `build.bat`; it uses the C# compiler that comes with Windows and produces `SpaceSweep.exe`.

## Safety

- Nothing is deleted without asking. Deleted items go to the Recycle Bin unless you hold Shift.
- SpaceSweep refuses to delete Windows, drive roots and important folders such as Program Files, Users, AppData or Documents themselves (you can still delete things *inside* them).
- "Possible leftovers" and "data it keeps" are matched by folder names, so always open a folder and check before deleting it.
