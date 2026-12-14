# Changelog — SpaceSweep for Linux

## 1.0.0

First Linux release, as an AppImage. A separate app that shares SpaceSweep's look but is built for Linux.

- Storage overview with a card and ring per drive (`/`, a separate `/home`, and removable media), and a breakdown by category: applications, your files, app data, caches, possible leftovers, system, trash.
- Biggest folders and largest files, with drill-down and clickable path, and delete to the Trash.
- Installed apps from Flatpak, Snap, apt and desktop entries, each with the data it keeps in `~/.config`, `~/.cache`, `~/.local/share` and `~/.var/app`.
- Clear cache and Reset-to-fresh-install for any app; Uninstall through the app's package manager.
- Possible-leftovers finder for orphaned config/cache/data folders.
- Running programs with type-to-search and end-process.
- Optional update checking and self-update of the AppImage (both off/on in Settings); downloads are verified with SHA-256.
- Self-contained: bundles its own Python, Cairo and SDL, and a font, so it runs on any modern 64-bit Linux desktop with no dependencies to install.
