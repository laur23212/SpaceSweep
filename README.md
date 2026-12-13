# SpaceSweep

A Windows storage cleaner with a PlayStation-style "System Storage" screen. It shows what is filling your drive, which programs are biggest **including the data they hide in Documents / AppData / ProgramData**, and folders left behind by programs you already uninstalled.

## What it does

- **Storage bar**: one coloured bar for the drive: Applications, Your files, App data, Possible leftovers, Windows & system, Recycle Bin, Other and Free space. Click a category to open it.
- **Programs, largest first**: every installed program with its real size on disk plus the data it keeps outside its own folder (e.g. a video editor's 100 GB of downloaded stock footage in Documents). Each row has an **Uninstall** button and an **open folder** button.
- **Leftover check after uninstalling**: after you uninstall from SpaceSweep, it waits for the uninstaller to finish and then lists the folders that program left behind.
- **Possible leftovers**: big folders in AppData, ProgramData, Documents and Program Files that no installed program seems to own.
- **Drill down**: double-click (or press Enter) on any folder to see its subfolders by size, as deep as you like. Every folder has an **open in File Explorer** button and a **Delete** button (goes to the Recycle Bin; hold Shift to delete permanently).
- **Largest files**, **Temp folder**, **Downloads**, **Recycle Bin** (with Empty button).

Keyboard: ↑/↓ move, Enter open, Esc / Backspace back, Del delete. The mouse "back" button works too.

## Running it

Download `SpaceSweep.exe` from the [latest release](../../releases/latest) and double-click it. Windows SmartScreen may warn because the file isn't signed: click **More info → Run anyway**.

Click **Run as admin** (top right) to also measure protected folders.

## Building it yourself

No Visual Studio needed. On Windows 10/11 just double-click `build.bat`; it uses the C# compiler that comes with Windows and produces `SpaceSweep.exe`.

## Safety

- Nothing is deleted without asking. Deleted items go to the Recycle Bin unless you hold Shift.
- SpaceSweep refuses to delete Windows, drive roots and important folders such as Program Files, Users, AppData or Documents themselves (you can still delete things *inside* them).
- "Possible leftovers" and "data it keeps" are matched by folder names, so always open a folder and check before deleting it.
