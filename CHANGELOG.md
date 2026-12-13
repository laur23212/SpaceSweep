# Changelog

## 1.2.1

- Reduced antivirus false positives: removed the `ping`-timer self-delete idiom used after uninstall (a pattern heuristics flag) in favour of a helper that waits on the process and then removes the folder, and added clearer program metadata. See `SIGNING.md` for how to sign the app, which is the real fix.
- When this copy is code-signed, the updater now accepts a new version only if it's signed by the same publisher, on top of the existing SHA-256 check.

## 1.2.0

- **End task for folders in use**: when Windows says a folder or file is "open in another program", SpaceSweep shows which programs are using it, with an End task button for each, and deletes it once they're closed.
- **Running programs**: a new page listing every running program by memory. Just start typing to search, then end it with one click, no hunting through Task Manager.
- **Force remove** for programs whose own uninstaller is broken or missing: ends the program and removes its folders, services, shortcuts, startup entries and its entry in Windows' installed apps (one administrator prompt).
- SpaceSweep notices when an uninstaller closes but the program is still installed, and offers Force remove.
- Company folders shared by several programs (for example a "Wondershare" folder) are no longer added to every one of them; they're shown separately as shared data.
- **Install and automatic updates**: install SpaceSweep on this PC (no administrator rights needed). It can check GitHub for new versions and update itself; both are optional in Settings. Downloads are checked against their SHA-256 checksum, and if a new version doesn't start, the previous one is put back.
- **Clear cache** for any program: removes only the files it rebuilds by itself (Cache, GPUCache, logs, crash dumps…). Settings and sign-ins stay; downloaded content is optional.
- **Reset to fresh install**: removes a program's settings and data (to the Recycle Bin) so it starts like it was just installed. The program stays.
- More precise sizes: a folder named after a company (for example "Google") no longer counts as one program's data. SpaceSweep looks inside it for the program's own folder and lists the company folder as "not counted".
- New app icon.

## 1.1.0

- Scans every drive at once and shows each one separately, with its own page.
- New look: sidebar, drive cards with ring charts, clickable folder paths.

## 1.0.0

- First version: storage overview, programs by size including the data they keep, possible leftovers, folder drill-down, uninstall and delete.
