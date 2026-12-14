"""Controller: owns the scans and apps, builds every screen, and runs the actions.
The Linux counterpart of the Windows MainForm. Deletes go to the Trash (Linux lets you
remove files even while they're open, so there's no 'folder in use' step)."""
import os
import threading
import time

from . import model, system, apps as appmod
from .model import fmt_size, fmt_count
from .system import CATS, CAT_COLORS, APPS, USERF, APPDATA, CACHE, LEFT, SYSTEM, TRASH, OTHER
from .ui import (ViewModel, Row, NavItem, Crumb, Segment, Button,
                 HEADER, NOTE, ITEM, DRIVE, PARA)

PALETTE = [(76, 201, 240), (255, 181, 71), (139, 124, 255), (62, 230, 181),
           (244, 114, 182), (255, 107, 107), (190, 214, 90)]
GREY = (104, 114, 130)
ACCENT = (62, 230, 181)
WARN = (255, 181, 71)
DANGER = (255, 107, 107)
CAT_ICONS = ["apps", "user", "gear", "broom", "warn", "system", "trash", "folder"]


class Controller:
    def __init__(self, screen, shot_dir=None):
        self.s = screen
        self.shot_dir = shot_dir
        self.drives = []
        self.scans = {}       # mount -> ScanResult
        self.cats = {}        # mount -> categorize() dict
        self.apps = []
        self.leftovers = []   # list of Leftover-likes: objects with .node, .where
        self.running_scan = None
        self.log_lines = []
        self.updater = None
        try:
            from . import updater
            self.updater = updater.Updater(self)
        except Exception as e:
            self.log("updater unavailable: %s" % e)

    # ------------------------------------------------------------------ lifecycle
    def start(self):
        self.drives = system.list_drives()
        self.build_nav()
        self.s.side_buttons = [Button("Rescan", icon="refresh", tip="Scan all drives again",
                                      on_click=self.rescan)]
        if self.shot_dir is None and self.updater:
            self.updater.startup()
        self.start_scan([d.mount for d in self.drives], None)

    def log(self, msg):
        self.log_lines.append(str(msg))

    # ------------------------------------------------------------------ sidebar
    def build_nav(self):
        nav = [NavItem("overview", "home", "Overview", on_click=self.show_overview),
               NavItem(None, None, "Drives")]
        for d in self.drives:
            mount = d.mount
            item = NavItem("drive:" + mount, "drive", d.label,
                           on_click=lambda m=mount: self.open_drive(m, False))
            sc = self.scans.get(mount)
            if sc:
                item.sub = "%s free of %s" % (fmt_size(sc.free_bytes), fmt_size(sc.total_bytes))
                item.fraction = (sc.used_bytes / sc.total_bytes) if sc.total_bytes else 0
            else:
                item.sub = "Scanning…" if self.running_scan else "Not scanned"
            nav.append(item)
        nav.append(NavItem(None, None, "Clean up"))
        nav.append(NavItem("programs", "apps", "Programs",
                           sub=("%d installed" % len(self.apps)) if self.apps else None,
                           on_click=lambda: self.show_root(self.build_programs, "programs")))
        left = sum(l.node.size for l in self.leftovers)
        nav.append(NavItem("leftovers", "broom", "Leftovers",
                           sub=(fmt_size(left) + " to check") if self.cats else None,
                           on_click=lambda: self.show_root(self.build_leftovers, "leftovers")))
        nav.append(NavItem("files", "file", "Largest files",
                           on_click=lambda: self.show_root(self.build_largest_files, "files")))
        nav.append(NavItem("running", "task", "Running programs", sub="Find and end a program",
                           on_click=lambda: self.show_root(self.build_running, "running", True)))
        nav.append(NavItem(None, None, "App"))
        sub = ("Update %s available" % self.updater.available.version) if (self.updater and self.updater.available) else "Updates and install"
        nav.append(NavItem("settings", "gear", "Settings", sub=sub,
                           on_click=lambda: self.show_root(self.build_settings, "settings", True)))
        self.s.nav = nav
        self.s.needs_redraw = True

    def show_root(self, builder, key, no_scan=False):
        if self.s.busy or (not self.cats and not no_scan):
            return
        vm = builder()
        vm.rebuild = builder
        vm.nav_key = key
        self.s.show_root(vm)
        self.update_status()

    def show_overview(self):
        self.show_root(self.build_overview, "overview")

    def rescan(self):
        if self.s.busy:
            return
        key = self.s.current.nav_key if self.s.current else None
        if key and key.startswith("drive:"):
            self.start_scan([key[6:]], key[6:])
        else:
            self.start_scan([d.mount for d in self.drives], None)

    # ------------------------------------------------------------------ scanning
    def start_scan(self, mounts, show_after):
        scanners = {m: system.Scanner() for m in mounts}
        self.running_scan = scanners
        used = {}
        for d in self.drives:
            if d.mount in scanners:
                used[d.mount] = d.used
        self.s.busy = True
        self.s.busy_title = ("Scanning " + self._drive_name(mounts[0])) if len(mounts) == 1 else ("Scanning %d drives" % len(mounts))
        self.s.busy_line1 = "Starting"
        self.s.busy_line2 = "The first scan of a big drive can take a few minutes."
        self.s.busy_details = []
        self.s.busy_progress = 0.0
        self.build_nav()

        results = {}

        def worker(mount):
            d = next((x for x in self.drives if x.mount == mount), system.Drive(mount, mount, "", 0, 0))
            results[mount] = scanners[mount].scan_drive(d)

        threads = [threading.Thread(target=worker, args=(m,), daemon=True) for m in mounts]
        for t in threads:
            t.start()

        def progress():
            while any(t.is_alive() for t in threads):
                total_b = sum(sc.bytes_scanned for sc in scanners.values())
                total_u = sum(used.values())
                files = sum(sc.files_scanned for sc in scanners.values())
                self.s.busy_progress = min(0.99, total_b / total_u) if total_u else 0
                self.s.busy_line1 = fmt_count(files) + " files found"
                self.s.busy_details = ["%s   %s files  ·  %s%s" % (
                    system.os.path.basename(m.rstrip('/')) or m, fmt_count(scanners[m].files_scanned),
                    fmt_size(scanners[m].bytes_scanned),
                    (" of about " + fmt_size(used.get(m, 0))) if used.get(m) else "")
                    for m in mounts]
                self.s.busy_line2 = next((scanners[m].current for m in mounts if scanners[m].current), "")
                self.s.needs_redraw = True
                time.sleep(0.15)
            self._finish_scan(results, mounts, show_after)

        threading.Thread(target=progress, daemon=True).start()

    def _finish_scan(self, results, mounts, show_after):
        for m in mounts:
            if m in results:
                self.scans[m] = results[m]
                r = results[m]
                self.log("Scanned %s: %s files, %s in %.1fs, %d unreadable" % (
                    m, r.files, fmt_size(r.root.size), r.elapsed, r.denied))
        self.running_scan = None
        self.reanalyze()
        self.build_nav()
        self.s.busy = False
        if not self.cats:
            self.show_overview()
            return
        if show_after and show_after in self.cats:
            self.open_drive(show_after, False)
        else:
            self.show_overview()
        self.update_status()
        if self.shot_dir is not None:
            self.run_shots()

    def reanalyze(self):
        finder = lambda p: model.find_in(self.scans.values(), p)
        self.apps = appmod.discover()
        raw_left = appmod.measure(self.apps, finder)
        self.apps.sort(key=lambda a: a.total_bytes, reverse=True)
        # Leftover objects carry a node + where label
        self.leftovers = []
        for path, where, sz in raw_left:
            node = finder(path)
            if node is None:
                continue
            self.leftovers.append(_Leftover(node, where))
        self.cats = {}
        # attach leftovers per drive
        for m, sc in self.scans.items():
            mine = [l for l in self.leftovers if l.node.full_path.startswith(m.rstrip('/') + '/') or m == '/']
            self.cats[m] = system.categorize(sc, mine)

    def update_status(self):
        rs = list(self.scans.values())
        if not rs:
            self.s.status = ""
            return
        files = sum(r.files for r in rs)
        denied = sum(r.denied for r in rs)
        secs = max((r.elapsed for r in rs), default=1)
        st = "Scanned %s files on %d drive%s in %d s" % (
            fmt_count(files), len(rs), "" if len(rs) == 1 else "s", max(1, int(secs)))
        if denied:
            st += "  ·  %s protected folders skipped" % fmt_count(denied)
        self.s.status = st

    def _drive(self, mount):
        return next((d for d in self.drives if d.mount == mount), None)

    def _drive_name(self, mount):
        d = self._drive(mount)
        return d.label if d else mount

    # ------------------------------------------------------------------ helpers
    def cat_segments(self, cat):
        return [Segment(CATS[i], cat["bytes"][i], CAT_COLORS[i]) for i in range(8)]

    def top_segments(self, items, total):
        segs, used, i = [], 0, 0
        for label, val in sorted(items, key=lambda kv: kv[1], reverse=True):
            if i >= len(PALETTE) or val <= 0:
                break
            segs.append(Segment(label, val, PALETTE[i]))
            used += val
            i += 1
        if total - used > 0:
            segs.append(Segment("Everything else", total - used, GREY))
        return segs

    def open_button(self, path):
        return Button("Open", icon="folder_open", tip="Open in file manager",
                      on_click=lambda: system.open_in_file_manager(path))

    def drive_card(self, mount):
        cat = self.cats.get(mount)
        d = self._drive(mount)
        sc = self.scans.get(mount)
        if not cat or not sc:
            return Row(kind=DRIVE, text=self._drive_name(mount), sub="Not scanned yet", ring_text="?",
                       on_open=lambda m=mount: self.open_drive(m, True))
        pct = int(round(100 * sc.used_bytes / sc.total_bytes)) if sc.total_bytes else 0
        r = Row(kind=DRIVE, text=self._drive_name(mount),
                sub="%s used  ·  %s free  ·  %s files" % (fmt_size(sc.used_bytes), fmt_size(sc.free_bytes), fmt_count(sc.files)),
                size=fmt_size(sc.total_bytes), tag=mount,
                on_open=lambda m=mount: self.open_drive(m, True))
        r.segments = self.cat_segments(cat)
        r.seg_total = sc.total_bytes
        r.ring_text = "%d%%" % pct
        return r

    def folder_row(self, node, parent_size, sub, marker):
        details = fmt_count(node.total_files) + " files"
        if node.child_count:
            details += ", %s folder%s" % (fmt_count(node.child_count), "" if node.child_count == 1 else "s")
        r = Row(text=(node.full_path if node.parent is None else node.name),
                sub=(sub + "  ·  " + details) if sub else details,
                size=fmt_size(node.size),
                fraction=(node.size / parent_size) if parent_size else -1,
                icon="folder", marker=marker, tag=node,
                on_open=lambda n=node: self.open_folder(n),
                on_delete=lambda n=node: self.delete_node(n))
        r.buttons = [self.open_button(node.full_path),
                     Button("Delete", icon="trash", danger=True, tip="Move to Trash",
                            on_click=lambda n=node: self.delete_node(n))]
        return r

    def file_row(self, f, parent_size, show_dir):
        path = f.full_path
        r = Row(text=f.name, sub=(f.dir.full_path if show_dir else "File"),
                size=fmt_size(f.size),
                fraction=(f.size / parent_size) if parent_size else -1,
                icon="file", marker=GREY, tag=f,
                on_open=lambda: system.open_in_file_manager(os.path.dirname(path)),
                on_delete=lambda ff=f: self.delete_file(ff))
        r.buttons = [Button("Show", icon="folder_open", on_click=lambda: system.open_in_file_manager(os.path.dirname(path))),
                     Button("Delete", icon="trash", danger=True, on_click=lambda ff=f: self.delete_file(ff))]
        return r

    def program_row(self, a):
        sub = []
        sub.append({"flatpak": "Flatpak", "snap": "Snap", "apt": "APT package", "desktop": "App"}.get(a.source, a.source))
        if a.install_bytes and a.data_bytes:
            sub.append("app %s + data %s" % (fmt_size(a.install_bytes), fmt_size(a.data_bytes)))
        elif a.data_bytes:
            sub.append("data %s" % fmt_size(a.data_bytes))
        r = Row(text=a.name, sub="  ·  ".join(sub),
                size=fmt_size(a.total_bytes) if a.total_bytes else "—",
                icon="apps", marker=CAT_COLORS[0], tag=a,
                on_open=lambda ap=a: self.navigate_to(lambda: self.build_program(ap)))
        if a.data_bytes >= 50 * 1024 * 1024:
            r.badge = "+%s data" % fmt_size(a.data_bytes)
        r.buttons = [Button("Uninstall", icon="trash", primary=True, danger=True,
                            tip="Remove this app", on_click=lambda ap=a: self.uninstall_app(ap))]
        return r

    def crumbs_for(self, path):
        parts = path.strip("/").split("/")
        crumbs = [Crumb("/", on_click=lambda: self.navigate_to(lambda: self.build_folder("/")))]
        acc = ""
        for p in parts:
            acc += "/" + p
            tgt = acc
            crumbs.append(Crumb(p, on_click=lambda t=tgt: self.navigate_to(lambda: self.build_folder(t))))
        return crumbs

    def navigate_to(self, builder, nav_key=None):
        vm = builder()
        vm.rebuild = builder
        if nav_key:
            vm.nav_key = nav_key
        self.s.navigate(vm)

    def open_folder(self, node):
        path = node.full_path
        self.navigate_to(lambda: self.build_folder(path))

    def open_drive(self, mount, from_overview):
        if self.s.busy:
            return
        if mount not in self.cats:
            self.start_scan([mount], mount)
            return
        b = lambda: self.build_drive(mount)
        vm = b()
        vm.rebuild = b
        vm.nav_key = "drive:" + mount
        if from_overview:
            self.s.navigate(vm)
        else:
            self.s.show_root(vm)
        self.update_status()

    def open_category(self, mount, cat):
        c = self.cats[mount]
        if cat == APPS:
            self.navigate_to(lambda: self.build_programs_on(mount))
        elif cat == USERF:
            self.navigate_to(lambda: self.build_node_list("Your files", self._drive_name(mount) + "  ·  your visible files", c["user"]))
        elif cat == APPDATA:
            self.navigate_to(lambda: self.build_node_list("App data & settings", "~/.config, ~/.local/share and ~/.var/app", c["appdata"]))
        elif cat == CACHE:
            self.navigate_to(lambda: self.build_node_list("Caches", "~/.cache, /var/cache and /tmp — safe to clear", c["cache"]))
        elif cat == LEFT:
            self.navigate_to(lambda: self.build_leftovers_on(mount))
        elif cat == TRASH:
            self.navigate_to(lambda: self.build_trash(mount))
        elif cat == OTHER:
            self.navigate_to(lambda: self.build_node_list("Other", "Folders that aren't apps, your files or system", c["other"]))
        else:
            self.navigate_to(lambda: self.build_folder(self.scans[mount].root.full_path))

    # ------------------------------------------------------------------ views
    def build_overview(self):
        vm = ViewModel("Overview")
        used = sum(c and self.scans[m].used_bytes or 0 for m, c in self.cats.items())
        total = sum(self.scans[m].total_bytes for m in self.cats)
        vm.subtitle = "%d drive%s  ·  %s used of %s  ·  open a drive to see what's on it" % (
            len(self.drives), "" if len(self.drives) == 1 else "s", fmt_size(used), fmt_size(total))
        for d in self.drives:
            vm.rows.append(self.drive_card(d.mount))
        vm.rows.append(Row(kind=HEADER, text="Worth a look"))
        left = sum(l.node.size for l in self.leftovers)
        vm.rows.append(Row(text="Possible leftovers", sub="Folders no installed app seems to own",
                           icon="broom", marker=CAT_COLORS[4], size=fmt_size(left),
                           badge="%d folder%s" % (len(self.leftovers), "" if len(self.leftovers) == 1 else "s"),
                           on_open=lambda: self.navigate_to(self.build_leftovers, "leftovers")))
        files_total = sum(sum(f.size for f in model.largest_files(self.scans[m].root, 50)) for m in self.cats)
        vm.rows.append(Row(text="Largest files", sub="The biggest single files on each drive",
                           icon="file", marker=PALETTE[1], size=fmt_size(files_total),
                           on_open=lambda: self.navigate_to(self.build_largest_files, "files")))
        trash_total = sum((c["trash"].size if c["trash"] else 0) for c in self.cats.values())
        if trash_total >= 1024 * 1024:
            vm.rows.append(Row(text="Trash", sub="Deleted files keep using space until you empty the Trash",
                               icon="trash", marker=CAT_COLORS[6], size=fmt_size(trash_total),
                               on_open=self.empty_trash,
                               tag="trash"))
            vm.rows[-1].buttons = [Button("Empty", icon="trash", primary=True, danger=True,
                                          tip="Empty the Trash", on_click=self.empty_trash)]
        vm.rows.append(Row(kind=HEADER, text="Apps  ·  largest first  ·  size includes the data they keep",
                           size="%d apps" % len(self.apps)))
        for a in self.apps:
            vm.rows.append(self.program_row(a))
        if not self.apps:
            vm.rows.append(Row(kind=NOTE, text="No installed applications were found."))
        return vm

    def build_drive(self, mount):
        c = self.cats[mount]
        sc = self.scans[mount]
        vm = ViewModel(self._drive_name(mount))
        vm.subtitle = "%s used  ·  %s free  ·  %s files" % (fmt_size(sc.used_bytes), fmt_size(sc.free_bytes), fmt_count(sc.files))
        vm.bar = self.cat_segments(c)
        vm.bar_total = sc.total_bytes
        vm.bar_right = fmt_size(sc.total_bytes)
        vm.rows.append(Row(kind=HEADER, text="What's on this drive"))
        for i in range(8):
            b = c["bytes"][i]
            if b <= 0 and i != APPS:
                continue
            if i == TRASH and b < 1024 * 1024:
                continue
            row = Row(text=CATS[i], size=fmt_size(b), marker=CAT_COLORS[i], icon=CAT_ICONS[i],
                      fraction=(b / sc.total_bytes) if sc.total_bytes else -1,
                      on_open=lambda cat=i: self.open_category(mount, cat))
            if i == LEFT:
                row.badge = "%d folder%s" % (len([l for l in self.leftovers]), "")
            if i == TRASH:
                row.buttons = [Button("Empty", icon="trash", primary=True, danger=True, on_click=self.empty_trash)]
            vm.rows.append(row)
        vm.rows.append(Row(text="Free space", size=fmt_size(sc.free_bytes), marker=(120, 130, 146),
                           icon="drive", fraction=(sc.free_bytes / sc.total_bytes) if sc.total_bytes else -1))
        vm.rows.append(Row(kind=HEADER, text="Worth a look"))
        files = model.largest_files(sc.root, 50)
        vm.rows.append(Row(text="Largest files", sub="The 50 biggest files on this drive", icon="file",
                           marker=PALETTE[1], size=fmt_size(sum(f.size for f in files)),
                           on_open=lambda: self.navigate_to(lambda: self.build_files_of(mount))))
        vm.rows.append(Row(text="Browse the whole drive", sub="Every folder, biggest first. Double-click to go deeper.",
                           icon="folder_open", marker=PALETTE[0], size=fmt_size(sc.root.size),
                           on_open=lambda: self.open_folder(sc.root)))
        return vm

    def build_folder(self, path):
        node = model.find_in(self.scans.values(), path)
        vm = ViewModel(os.path.basename(path.rstrip("/")) or path)
        vm.crumbs = self.crumbs_for(path)
        if node is None:
            vm.rows.append(Row(kind=NOTE, text="This folder no longer exists."))
            return vm
        items = [(c.name, c.size) for c in node.children]
        if node.files_size > 0:
            items.append(("Files in this folder", node.files_size))
        vm.bar = self.top_segments(items, node.size)
        vm.bar_total = max(1, node.size)
        vm.bar_right = fmt_size(node.size)
        color_of = {s.label: s.color for s in vm.bar}
        if node.denied:
            vm.rows.append(Row(kind=NOTE, text="Some contents couldn't be read."))
        for ch in node.children:
            vm.rows.append(self.folder_row(ch, node.size, None, color_of.get(ch.name, GREY)))
        for f in node.big_files:
            vm.rows.append(self.file_row(f, node.size, False))
        big = sum(f.size for f in node.big_files)
        small = node.files_size - big
        small_count = node.file_count - len(node.big_files)
        if small_count > 0:
            vm.rows.append(Row(text="%s%s file%s in this folder" % (fmt_count(small_count), " smaller" if node.big_files else "", "" if small_count == 1 else "s"),
                               sub="Each under %s" % fmt_size(model.BIG_FILE_THRESHOLD),
                               size=fmt_size(small), icon="file", marker=GREY,
                               fraction=(small / node.size) if node.size else -1,
                               on_open=lambda: system.open_in_file_manager(path)))
            vm.rows[-1].buttons = [self.open_button(path)]
        if not vm.rows:
            vm.rows.append(Row(kind=NOTE, text="This folder is empty."))
        return vm

    def build_node_list(self, title, subtitle, nodes):
        vm = ViewModel(title, subtitle)
        live = sorted([n for n in nodes if n.parent and n in n.parent.children], key=lambda n: n.size, reverse=True)
        total = sum(n.size for n in live)
        vm.bar = self.top_segments([(n.name, n.size) for n in live], total)
        vm.bar_total = max(1, total)
        vm.bar_right = fmt_size(total)
        color_of = {s.label: s.color for s in vm.bar}
        for n in live:
            if n.size <= 0:
                continue
            vm.rows.append(self.folder_row(n, total, n.parent.full_path, color_of.get(n.name, GREY)))
        if not vm.rows:
            vm.rows.append(Row(kind=NOTE, text="Nothing here."))
        return vm

    def build_largest_files(self):
        vm = ViewModel("Largest files", "The 50 biggest single files on each drive")
        per = [(m, model.largest_files(self.scans[m].root, 50)) for m in self.cats]
        total = sum(sum(f.size for f in files) for _, files in per)
        vm.bar = [Segment(os.path.basename(m.rstrip("/")) or m, sum(f.size for f in files), PALETTE[i % len(PALETTE)])
                  for i, (m, files) in enumerate(per)]
        vm.bar_total = max(1, total)
        vm.bar_right = fmt_size(total)
        for m, files in per:
            vm.rows.append(Row(kind=HEADER, text=self._drive_name(m), size=fmt_size(sum(f.size for f in files))))
            mx = files[0].size if files else 0
            for f in files:
                vm.rows.append(self.file_row(f, mx, True))
        return vm

    def build_files_of(self, mount):
        files = model.largest_files(self.scans[mount].root, 50)
        total = sum(f.size for f in files)
        vm = ViewModel("Largest files on " + self._drive_name(mount))
        vm.bar = self.top_segments([(f.name, f.size) for f in files], total)
        vm.bar_total = max(1, total)
        vm.bar_right = fmt_size(total)
        mx = files[0].size if files else 0
        for f in files:
            vm.rows.append(self.file_row(f, mx, True))
        return vm

    def build_running(self):
        groups = system.running_programs()
        total = sum(g.memory for g in groups)
        vm = ViewModel("Running programs", "%d programs  ·  %s of memory  ·  biggest first" % (len(groups), fmt_size(total)))
        vm.searchable = True
        vm.search_hint = "Type a program name…"
        vm.bar = self.top_segments([(g.name, g.memory) for g in groups], total)
        vm.bar_total = max(1, total)
        vm.bar_right = fmt_size(total)
        mx = groups[0].memory if groups else 0
        for g in groups:
            sub = [g.key if not g.exe else os.path.basename(g.exe)]
            sub.append("%d processes" % len(g.pids) if len(g.pids) > 1 else "PID %d" % g.pids[0])
            if g.exe:
                sub.append(os.path.dirname(g.exe))
            row = Row(text=g.name, sub="  ·  ".join(sub), size=fmt_size(g.memory),
                      icon="task", marker=PALETTE[0], tag=g,
                      fraction=(g.memory / mx) if mx else -1)
            if g.exe:
                row.on_open = lambda e=g.exe: system.open_in_file_manager(os.path.dirname(e))
                row.buttons.append(Button("Show", icon="folder_open", on_click=lambda e=g.exe: system.open_in_file_manager(os.path.dirname(e))))
            if g.critical:
                row.badge = "System"
            else:
                row.buttons.append(Button("End", icon="stop", primary=True, danger=True,
                                          tip="End this program", on_click=lambda gg=g: self.end_group(gg)))
            vm.rows.append(row)
        return vm

    def build_programs(self):
        return self._program_list("Programs", "%d installed apps  ·  size includes the data they keep" % len(self.apps), self.apps)

    def build_programs_on(self, mount):
        return self._program_list("Applications", self._drive_name(mount), self.apps)

    def _program_list(self, title, subtitle, apps_list):
        vm = ViewModel(title, subtitle)
        total = sum(a.total_bytes for a in apps_list)
        vm.bar = self.top_segments([(a.name, a.total_bytes) for a in apps_list], total)
        vm.bar_total = max(1, total)
        vm.bar_right = fmt_size(total)
        for a in apps_list:
            vm.rows.append(self.program_row(a))
        if not apps_list:
            vm.rows.append(Row(kind=NOTE, text="No apps here."))
        return vm

    def build_program(self, a):
        vm = ViewModel(a.name)
        src = {"flatpak": "Flatpak app", "snap": "Snap", "apt": "APT package", "desktop": "Application"}.get(a.source, a.source)
        vm.subtitle = src + ("  ·  " + a.id if a.id != a.name else "")
        vm.bar = [Segment("Program files", a.install_bytes, CAT_COLORS[0]),
                  Segment("Data it keeps", a.data_bytes, CAT_COLORS[2])]
        vm.bar_total = max(1, a.total_bytes)
        vm.bar_right = fmt_size(a.total_bytes)
        finder = lambda p: model.find_in(self.scans.values(), p)
        vm.rows.append(Row(kind=HEADER, text="Data it keeps (config, cache, data)", size=fmt_size(a.data_bytes)))
        if not a.data_dirs:
            vm.rows.append(Row(kind=NOTE, text="No separate data folders found for this app."))
        for d in a.data_dirs:
            node = finder(d)
            if node:
                vm.rows.append(self.folder_row(node, a.total_bytes, node.full_path, CAT_COLORS[2]))
            elif os.path.isdir(d):
                vm.rows.append(Row(text=os.path.basename(d), sub=d, size="", icon="folder",
                                   marker=CAT_COLORS[2]))
        # Clean up
        vm.rows.append(Row(kind=HEADER, text="Clean up"))
        cache_items = appmod.cache_plan(a, finder)
        cache_bytes = sum(s for _, _, s in cache_items)
        vm.rows.append(Row(text="Clear cache",
                           sub=("No cache found" if not cache_items else "%s in %d cache folders  ·  settings and sign-ins stay" % (fmt_size(cache_bytes), len(cache_items))),
                           size=fmt_size(cache_bytes) if cache_bytes else None,
                           icon="broom", marker=PALETTE[3],
                           on_open=lambda ap=a: self.show_clean(ap, False)))
        vm.rows[-1].buttons = [Button("Clear cache", icon="broom", primary=True, disabled=not cache_items,
                                      on_click=lambda ap=a: self.show_clean(ap, False))]
        reset_items = appmod.reset_plan(a, finder)
        reset_bytes = sum(s for _, _, s in reset_items)
        vm.rows.append(Row(text="Reset to fresh install",
                           sub=("No data to reset" if not reset_items else "Removes its data (%s) so it starts like new  ·  the app stays" % fmt_size(reset_bytes)),
                           icon="refresh", marker=WARN,
                           on_open=lambda ap=a: self.show_clean(ap, True)))
        vm.rows[-1].buttons = [Button("Reset", icon="refresh", disabled=not reset_items,
                                      on_click=lambda ap=a: self.show_clean(ap, True))]
        # Remove
        cmd, _ = appmod.uninstall_command(a)
        vm.rows.append(Row(kind=HEADER, text="Remove"))
        if cmd:
            vm.rows.append(Row(text="Uninstall " + a.name, sub="Removes the app with " + src.split()[0].lower(),
                               icon="trash", marker=DANGER, on_open=lambda ap=a: self.uninstall_app(ap)))
            vm.rows[-1].buttons = [Button("Uninstall", icon="trash", primary=True, danger=True,
                                          on_click=lambda ap=a: self.uninstall_app(ap))]
        else:
            vm.rows.append(Row(kind=NOTE, text="This app isn't managed by a package manager SpaceSweep can use — remove it from your software manager. You can still clear its cache or reset it above."))
        return vm

    def build_leftovers(self):
        vm = ViewModel("Possible leftovers", "Folders in ~/.config, ~/.cache, ~/.local/share and ~/.var/app that no installed app seems to own")
        total = sum(l.node.size for l in self.leftovers)
        vm.bar = self.top_segments([(l.node.name, l.node.size) for l in self.leftovers], total)
        vm.bar_total = max(1, total)
        vm.bar_right = fmt_size(total)
        vm.rows.append(Row(kind=NOTE, text="Matched by folder name, so open each one and check before deleting. Folders under 5 MB are hidden."))
        color_of = {s.label: s.color for s in vm.bar}
        for l in self.leftovers:
            vm.rows.append(self.folder_row(l.node, total, l.where + "  ·  " + l.node.full_path, color_of.get(l.node.name, GREY)))
        if not self.leftovers:
            vm.rows.append(Row(kind=NOTE, text="No leftovers found. Nice and clean."))
        return vm

    def build_leftovers_on(self, mount):
        return self.build_leftovers()

    def build_trash(self, mount):
        c = self.cats[mount]
        node = c["trash"]
        size = node.size if node else 0
        vm = ViewModel("Trash", "Deleted files keep using space until you empty the Trash")
        vm.rows.append(Row(text="Trash", size=fmt_size(size), icon="trash", marker=CAT_COLORS[6],
                           on_open=self.empty_trash))
        vm.rows[-1].buttons = [Button("Empty Trash", icon="trash", primary=True, danger=True, on_click=self.empty_trash)]
        return vm

    def build_clean(self, a, reset):
        finder = lambda p: model.find_in(self.scans.values(), p)
        plan = appmod.reset_plan(a, finder) if reset else appmod.cache_plan(a, finder)
        vm = ViewModel(("Reset " if reset else "Clear cache of ") + a.name,
                       "Make it start like new" if reset else "Remove files it can rebuild")
        total = sum(s for _, _, s in plan)
        vm.rows.append(Row(kind=PARA, marker=(238, 241, 244),
                           text=("Removes everything %s keeps about you — its settings, sign-ins and data (%s) — and sends it to the Trash so you can restore it. The app itself stays installed." % (a.name, fmt_size(total)))
                           if reset else
                           ("Cache folders only hold files the app rebuilds, so your settings and sign-ins stay. They're deleted directly to free %s." % fmt_size(total))))
        vm.rows.append(Row(text=("Reset now" if reset else "Clear now"), sub="%d item%s  ·  %s" % (len(plan), "" if len(plan) == 1 else "s", fmt_size(total)),
                           icon=("refresh" if reset else "broom"), marker=(WARN if reset else PALETTE[3]),
                           on_open=lambda: self.run_clean(a, reset)))
        vm.rows[-1].buttons = [Button(("Reset now" if reset else "Clear now"), icon=("refresh" if reset else "broom"),
                                      primary=True, danger=reset, on_click=lambda: self.run_clean(a, reset))]
        vm.rows.append(Row(kind=HEADER, text=("Its data folders" if reset else "Cache folders"), size=fmt_size(total)))
        for kind, path, sz in plan:
            vm.rows.append(Row(text=os.path.basename(path), sub=path, size=fmt_size(sz),
                               icon="folder", marker=(WARN if reset else PALETTE[3]),
                               on_open=lambda p=path: system.open_in_file_manager(p)))
            vm.rows[-1].buttons = [self.open_button(path)]
        return vm

    def build_settings(self):
        vm = ViewModel("Settings", "SpaceSweep for Linux")
        if self.updater:
            self.updater.settings_rows(vm)
        else:
            vm.rows.append(Row(kind=NOTE, text="Updates aren't available in this build."))
        vm.rows.append(Row(kind=HEADER, text="About"))
        vm.rows.append(Row(text="SpaceSweep on GitHub", sub="github.com/laur23212/SpaceSweep", icon="info",
                           marker=GREY, on_open=lambda: system.open_in_file_manager("https://github.com/laur23212/SpaceSweep")))
        return vm

    # ------------------------------------------------------------------ actions
    def confirm(self, title, message, on_yes, danger=False, yes_label="Yes"):
        vm = ViewModel(title)
        vm.rows.append(Row(kind=PARA, text=message, marker=(238, 241, 244)))

        def do():
            self.s.back()
            on_yes()
        vm.rows.append(Row(text=yes_label, icon=("trash" if danger else "check"), marker=(DANGER if danger else ACCENT),
                           on_open=do))
        vm.rows[-1].buttons = [Button(yes_label, primary=True, danger=danger, on_click=do),
                               Button("Cancel", on_click=self.s.back)]
        self.s.navigate(vm)

    def delete_node(self, node):
        path = node.full_path
        self.confirm("Move to Trash?",
                     "Move this folder to the Trash?\n\n%s\n%s  ·  %s files" % (path, fmt_size(node.size), fmt_count(node.total_files)),
                     lambda: self._do_delete(path, node), danger=True, yes_label="Move to Trash")

    def delete_file(self, f):
        path = f.full_path
        self.confirm("Move to Trash?", "Move this file to the Trash?\n\n%s\n%s" % (path, fmt_size(f.size)),
                     lambda: self._do_delete(path, f), danger=True, yes_label="Move to Trash")

    def _do_delete(self, path, node_or_file):
        ok = system.to_trash(path)
        if ok:
            if isinstance(node_or_file, model.FileEntry):
                model.remove_file(node_or_file)
            else:
                model.remove_node(node_or_file)
            self.after_change()
            self.s.toast("Moved %s to the Trash" % fmt_size(getattr(node_or_file, "size", 0)))
        else:
            self.s.toast("Couldn't move it to the Trash")

    def empty_trash(self):
        self.confirm("Empty the Trash?", "Permanently delete everything in the Trash? This can't be undone.",
                     self._do_empty_trash, danger=True, yes_label="Empty Trash")

    def _do_empty_trash(self):
        system.empty_trash()
        self.rescan_quiet()
        self.s.toast("Trash emptied")

    def end_group(self, g):
        self.confirm("End " + g.name + "?",
                     "End %s%s? It closes immediately — anything unsaved is lost." % (g.name, (" (%d processes)" % len(g.pids)) if len(g.pids) > 1 else ""),
                     lambda: self._do_end(g), danger=True, yes_label="End")

    def _do_end(self, g):
        still, msg = system.end_processes(g.pids)
        if still:
            self.s.toast("Couldn't end " + g.name)
        else:
            self.s.toast("Ended " + g.name)
        self.s.refresh_all()

    def show_clean(self, a, reset):
        finder = lambda p: model.find_in(self.scans.values(), p)
        plan = appmod.reset_plan(a, finder) if reset else appmod.cache_plan(a, finder)
        if not plan:
            self.s.toast("Nothing to " + ("reset" if reset else "clear"))
            return
        self.navigate_to(lambda: self.build_clean(a, reset))

    def run_clean(self, a, reset):
        finder = lambda p: model.find_in(self.scans.values(), p)
        if reset:
            freed, failed = appmod.reset(a, finder)
        else:
            freed, failed = appmod.clear_cache(a, finder)
        self.rescan_quiet()
        self.s.back()
        self.s.toast(("%s was reset" % a.name) if reset else ("Cleared %s of cache from %s" % (fmt_size(freed), a.name)))

    def uninstall_app(self, a):
        cmd, _ = appmod.uninstall_command(a)
        if not cmd:
            self.s.toast("Remove this one from your software manager")
            return
        self.confirm("Uninstall " + a.name + "?",
                     "Remove %s from this computer? Its %d MB of data can be cleared separately." % (a.name, a.data_bytes // (1024 * 1024)),
                     lambda: self._do_uninstall(a), danger=True, yes_label="Uninstall")

    def _do_uninstall(self, a):
        self.s.busy = True
        self.s.busy_title = "Removing " + a.name + "…"
        self.s.busy_line1 = ""
        self.s.busy_progress = 0

        def work():
            ok, msg = appmod.uninstall(a)
            self.s.busy = False
            if ok:
                if a in self.apps:
                    self.apps.remove(a)
                self.rescan_quiet()
                self.s.back()
                self.s.toast(a.name + " was removed")
            else:
                self.s.toast("Couldn't remove " + a.name)
        threading.Thread(target=work, daemon=True).start()

    def after_change(self):
        for m, sc in self.scans.items():
            try:
                du = system.shutil.disk_usage(m)
                sc.free_bytes = du.free
                sc.total_bytes = du.total
            except Exception:
                pass
        # recompute leftovers/apps sizes cheaply from the (mutated) tree
        self.reanalyze_sizes()
        self.update_status()
        self.build_nav()
        self.s.refresh_all()

    def reanalyze_sizes(self):
        finder = lambda p: model.find_in(self.scans.values(), p)
        for a in self.apps:
            a.data_bytes = sum((finder(d).size if finder(d) else 0) for d in a.data_dirs)
        self.apps.sort(key=lambda a: a.total_bytes, reverse=True)
        self.leftovers = [l for l in self.leftovers if l.node.parent and l.node in l.node.parent.children]
        for m, sc in self.scans.items():
            mine = [l for l in self.leftovers if l.node.full_path.startswith(m.rstrip('/') + '/') or m == '/']
            self.cats[m] = system.categorize(sc, mine)

    def rescan_quiet(self):
        """After a change that may have deleted files outside the tree model: rescan drives silently."""
        for m in list(self.scans.keys()):
            try:
                self.scans[m] = system.Scanner().scan_drive(self._drive(m) or system.Drive(m, m, "", 0, 0))
            except Exception:
                pass
        self.reanalyze()
        self.update_status()
        self.build_nav()
        self.s.refresh_all()


    # ------------------------------------------------------------------ self-test (CI)
    def run_selftest(self):
        self.drives = system.list_drives()
        self.s.side_buttons = [Button("Rescan", icon="refresh", on_click=self.rescan)]
        self.build_nav()
        for d in self.drives:
            try:
                self.scans[d.mount] = system.Scanner().scan_drive(d)
            except Exception as e:
                self.log("SCAN ERROR %s: %s" % (d.mount, e))
        self.reanalyze()
        self.build_nav()
        self.show_overview()
        self.run_shots()

    def _shot(self, name):
        import cairocffi as cairo
        W, H = 1280, 840
        self.s.settle_scroll()
        surf = cairo.ImageSurface(cairo.FORMAT_ARGB32, W, H)
        cr = cairo.Context(surf)
        self.s.draw(cr, W, H)
        surf.write_to_png(os.path.join(self.shot_dir, name))
        self.log("shot %s: %s (%d rows)" % (name, self.s.current.title if self.s.current else "-",
                                            len(self.s.current.rows) if self.s.current else 0))

    def _step(self, what, fn):
        try:
            fn()
        except Exception as e:
            import traceback
            self.log("STEP FAILED %s: %s" % (what, e))
            self.log(traceback.format_exc())

    def run_shots(self):
        os.makedirs(self.shot_dir, exist_ok=True)
        self._step("overview", lambda: (self.show_overview(), self._shot("01-overview.png")))
        self._step("drive", lambda: (self.open_drive(self.drives[0].mount, False), self._shot("02-drive.png")))
        self._step("appdata", lambda: (self.open_category(self.drives[0].mount, APPDATA), self._shot("03-appdata.png")))

        def leftovers():
            self.show_root(self.build_leftovers, "leftovers")
            self._shot("04-leftovers.png")
            first = next((r for r in self.s.current.rows if r.tag and hasattr(r.tag, "children")), None)
            if first:
                first.on_open()
                self._shot("05-folder.png")
                sub = next((r for r in self.s.current.rows if r.tag and hasattr(r.tag, "children")), None)
                if sub:
                    sub.on_open()
                    self._shot("06-folder-crumbs.png")
        self._step("leftovers", leftovers)

        def program():
            a = next((x for x in self.apps if x.name.lower().startswith("lumina")), None) or (self.apps[0] if self.apps else None)
            if a:
                self.show_root(self.build_programs, "programs")
                self.navigate_to(lambda: self.build_program(a))
                self._shot("07-program.png")
                self.navigate_to(lambda: self.build_clean(a, False))
                self._shot("08-clear-cache.png")
                self.s.back()
                self.navigate_to(lambda: self.build_clean(a, True))
                self._shot("09-reset.png")
        self._step("program", program)
        self._step("programs", lambda: (self.show_root(self.build_programs, "programs"), self._shot("10-programs.png")))
        self._step("files", lambda: (self.show_root(self.build_largest_files, "files"), self._shot("11-largest-files.png")))

        def running():
            self.show_root(self.build_running, "running", True)
            self._shot("12-running.png")
            self.s.set_filter("sh")
            self._shot("13-running-search.png")
            self.s.set_filter("")
        self._step("running", running)
        self._step("settings", lambda: (self.show_root(self.build_settings, "settings", True), self._shot("14-settings.png")))

        def confirm():
            self.show_overview()
            self.s.toast("Moved 1.20 GB to the Trash")
            self.s.banner_text = "SpaceSweep 1.1.0 is available (you have 1.0.0)."
            self.s.banner_buttons = [Button("What's new"), Button("Update now", primary=True)]
            self._shot("15-banner-toast.png")
            self.s.banner_text = None
            self.s.banner_buttons = []
        self._step("banner", confirm)

        self.log("")
        for m, c in self.cats.items():
            self.log("CATEGORIES on %s" % m)
            for i in range(8):
                self.log("  %s: %s" % (CATS[i], fmt_size(c["bytes"][i])))
            sc = self.scans[m]
            self.log("  Free %s  Total %s  Unaccounted %s" % (fmt_size(sc.free_bytes), fmt_size(sc.total_bytes), fmt_size(c["unaccounted"])))
        self.log("")
        self.log("APPS (%d):" % len(self.apps))
        for a in self.apps[:15]:
            self.log("  %-32s %-9s install %s data %s  dirs=%s" % (
                a.name[:32], a.source, fmt_size(a.install_bytes), fmt_size(a.data_bytes), a.data_dirs[:3]))
        self.log("")
        self.log("LEFTOVERS (%d):" % len(self.leftovers))
        for l in self.leftovers[:20]:
            self.log("  %10s  %s" % (fmt_size(l.node.size), l.node.full_path))
        self.finish(True)

    def finish(self, ok):
        self.log("SELFTEST OK" if ok else "SELFTEST FAILED")
        try:
            with open(os.path.join(self.shot_dir, "log.txt"), "w") as f:
                f.write("\n".join(self.log_lines))
        except Exception:
            pass


class _Leftover:
    def __init__(self, node, where):
        self.node = node
        self.where = where
