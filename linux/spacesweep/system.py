"""Linux system backend for SpaceSweep: drives, scanning, categories, processes,
installed apps, leftovers, trash. Everything degrades gracefully when an optional
tool (flatpak, snap, gio, pkexec) is missing."""
import os
import re
import sys
import shutil
import signal
import subprocess
import threading
import time
import glob

from . import model
from .model import DirNode, fmt_size, fmt_count

HOME = os.path.expanduser("~")
USER = os.environ.get("USER") or os.environ.get("LOGNAME") or "user"
UID = os.getuid()
PAGE = os.sysconf("SC_PAGE_SIZE") if hasattr(os, "sysconf") else 4096


# ----------------------------------------------------------------------------- helpers
def which(name):
    return shutil.which(name)


def run(args, timeout=20):
    try:
        p = subprocess.run(args, stdout=subprocess.PIPE, stderr=subprocess.DEVNULL,
                           timeout=timeout, text=True)
        return p.stdout
    except Exception:
        return ""


def sweepscan_bin():
    env = os.environ.get("SWEEPSCAN")
    if env and os.path.exists(env):
        return env
    here = os.path.dirname(os.path.abspath(__file__))
    for cand in (os.path.join(here, "sweepscan"),
                 os.path.join(here, "..", "sweepscan"),
                 os.path.join(here, "..", "native", "sweepscan")):
        if os.path.exists(cand):
            return os.path.abspath(cand)
    return which("sweepscan")


# ----------------------------------------------------------------------------- drives
class Drive:
    def __init__(self, mount, label, fstype, total, free):
        self.mount = mount
        self.label = label
        self.fstype = fstype
        self.total = total
        self.free = free

    @property
    def used(self):
        return max(0, self.total - self.free)


REAL_FS = {"ext2", "ext3", "ext4", "btrfs", "xfs", "f2fs", "jfs", "reiserfs",
           "vfat", "exfat", "ntfs", "ntfs3", "fuseblk", "zfs", "bcachefs"}
HIDE_MOUNT_PREFIXES = ("/proc", "/sys", "/dev", "/run", "/snap", "/var/snap",
                       "/boot/efi")


def list_drives():
    drives = []
    seen_dev = set()
    seen_mount = set()
    try:
        with open("/proc/mounts", "r") as f:
            lines = f.readlines()
    except Exception:
        lines = []
    # Keep the home/root first, removable after.
    entries = []
    for line in lines:
        parts = line.split()
        if len(parts) < 3:
            continue
        dev, mount, fstype = parts[0], parts[1].replace("\\040", " "), parts[2]
        if fstype not in REAL_FS:
            continue
        if not dev.startswith("/dev/"):
            continue
        if mount in seen_mount:
            continue
        # Only user-facing drives: the root, a separate home, and removable media.
        removable = any(mount == b or mount.startswith(b + "/")
                        for b in ("/media", "/mnt", "/run/media"))
        if not (mount == "/" or mount == "/home" or mount == HOME or removable):
            continue
        entries.append((dev, mount, fstype))
        seen_mount.add(mount)

    # Prefer / and /home; drop duplicate-device submounts except distinct useful mountpoints.
    def rank(m):
        if m == "/":
            return 0
        if m == HOME or m == "/home":
            return 1
        if m.startswith("/media") or m.startswith("/mnt") or m.startswith("/run/media"):
            return 2
        return 3

    entries.sort(key=lambda e: (rank(e[1]), e[1]))
    for dev, mount, fstype in entries:
        if dev in seen_dev and mount not in ("/", HOME, "/home"):
            continue
        seen_dev.add(dev)
        try:
            du = shutil.disk_usage(mount)
        except Exception:
            continue
        drives.append(Drive(mount, drive_label(mount, dev), fstype, du.total, du.free))
    if not drives:
        try:
            du = shutil.disk_usage("/")
            drives.append(Drive("/", "System", "", du.total, du.free))
        except Exception:
            pass
    return drives


def drive_label(mount, dev):
    if mount == "/":
        return "System (/)"
    if mount == "/home" or mount == HOME:
        return "Home (%s)" % mount
    # Try the filesystem label from /dev/disk/by-label
    try:
        for name in os.listdir("/dev/disk/by-label"):
            if os.path.realpath(os.path.join("/dev/disk/by-label", name)) == os.path.realpath(dev):
                return "%s (%s)" % (name.replace("\\x20", " "), mount)
    except Exception:
        pass
    return "%s" % mount


# ----------------------------------------------------------------------------- scanning
class ScanResult:
    def __init__(self, drive):
        self.drive = drive
        self.root = None
        self.total_bytes = drive.total
        self.free_bytes = drive.free
        self.files = 0
        self.denied = 0
        self.elapsed = 0.0

    @property
    def used_bytes(self):
        return max(0, self.total_bytes - self.free_bytes)

    def find(self, path):
        return model.find(self.root, path)


class Scanner:
    def __init__(self):
        self.bytes_scanned = 0
        self.files_scanned = 0
        self.current = ""
        self.cancel = False
        self._proc = None

    def scan(self, mount, big=model.BIG_FILE_THRESHOLD, cross_fs=False):
        binpath = sweepscan_bin()
        start = time.time()
        if not binpath:
            # Fallback: pure-python walk (slower). Only used if the binary is missing.
            return self._py_scan(mount, big)
        args = [binpath, mount, str(big)]
        if cross_fs:
            args.append("--cross-fs")
        self._proc = subprocess.Popen(args, stdout=subprocess.PIPE,
                                       stderr=subprocess.PIPE, text=True, bufsize=1 << 20)

        def read_progress():
            for line in self._proc.stderr:
                if line and line[0] == "p":
                    try:
                        _, b, f = line.split("\t")
                        self.bytes_scanned = int(b)
                        self.files_scanned = int(f)
                    except Exception:
                        pass
        t = threading.Thread(target=read_progress, daemon=True)
        t.start()
        root, summary = model.build_tree(self._proc.stdout, mount)
        self._proc.wait()
        t.join(timeout=1)
        res = ScanResult(Drive(mount, mount, "", 0, 0))
        res.root = root
        res.files = summary["files"]
        res.denied = summary["denied"]
        self.bytes_scanned = summary["bytes"]
        self.files_scanned = summary["files"]
        res.elapsed = time.time() - start
        return res

    def scan_drive(self, drive, cross_fs=False):
        res = self.scan(drive.mount, cross_fs=cross_fs)
        res.drive = drive
        res.total_bytes = drive.total
        res.free_bytes = drive.free
        return res

    def _py_scan(self, mount, big):
        root = DirNode(os.path.basename(mount) or mount, mount)
        nodes = {mount: root}
        dev = os.stat(mount).st_dev
        for dirpath, dirnames, filenames in os.walk(mount):
            try:
                if os.stat(dirpath).st_dev != dev:
                    dirnames[:] = []
                    continue
            except Exception:
                continue
            node = nodes.get(dirpath)
            if node is None:
                node = DirNode(os.path.basename(dirpath), dirpath)
                nodes[dirpath] = node
            for fn in filenames:
                fp = os.path.join(dirpath, fn)
                try:
                    st = os.lstat(fp)
                except Exception:
                    continue
                if not os.path.stat.S_ISREG(st.st_mode):
                    continue
                node.files_size += st.st_size
                node.file_count += 1
                self.bytes_scanned += st.st_size
                self.files_scanned += 1
                if st.st_size >= big:
                    node.big_files.append(model.FileEntry(fn, st.st_size, node))
            for dn in list(dirnames):
                dp = os.path.join(dirpath, dn)
                c = DirNode(dn, dp)
                c.parent = node
                node.children.append(c)
                nodes[dp] = c
        # aggregate sizes bottom-up
        for node in sorted(nodes.values(), key=lambda n: n.full_path.count("/"), reverse=True):
            node.size = node.files_size + sum(c.size for c in node.children)
            node.total_files = node.file_count + sum(c.total_files for c in node.children)
            node.children.sort(key=lambda c: c.size, reverse=True)
        res = ScanResult(Drive(mount, mount, "", 0, 0))
        res.root = root
        res.files = self.files_scanned
        return res


# ----------------------------------------------------------------------------- categories
CATS = ["Applications", "Your files", "App data & settings", "Caches",
        "Possible leftovers", "System", "Trash", "Other"]
APPS, USERF, APPDATA, CACHE, LEFT, SYSTEM, TRASH, OTHER = range(8)
CAT_COLORS = [
    (76, 201, 240), (255, 181, 71), (139, 124, 255), (62, 230, 181),
    (255, 107, 107), (124, 135, 152), (244, 114, 182), (190, 214, 90),
]


def _home_sub(*p):
    return os.path.join(HOME, *p)


def category_rules():
    """Ordered (path, category). Longest match wins via the tree walk."""
    rules = {
        "/usr": APPS, "/opt": APPS, "/var/lib/flatpak": APPS, "/snap": APPS,
        "/bin": APPS, "/sbin": APPS, "/lib": APPS, "/lib64": APPS,
        "/boot": SYSTEM, "/etc": SYSTEM, "/var": SYSTEM, "/usr/src": SYSTEM,
        "/root": SYSTEM, "/srv": OTHER, "/tmp": CACHE, "/var/cache": CACHE,
        "/var/tmp": CACHE, "/var/log": SYSTEM,
        _home_sub(".cache"): CACHE,
        _home_sub(".config"): APPDATA,
        _home_sub(".local", "share"): APPDATA,
        _home_sub(".local", "state"): APPDATA,
        _home_sub(".var", "app"): APPDATA,
        _home_sub(".local", "share", "Trash"): TRASH,
        _home_sub(".local", "share", "flatpak"): APPS,
    }
    return rules


def categorize(scan, leftovers=None):
    cat_bytes = [0] * 8
    root = scan.root
    rules = category_rules()
    user_nodes, appdata_nodes, cache_nodes, other_nodes = [], [], [], []
    left_paths = set(l.node.full_path for l in (leftovers or []))

    mount = root.full_path.rstrip("/") or "/"
    is_root_fs = mount == "/"
    home_on_this = HOME.startswith(mount + "/") or mount == "/" or mount == HOME or HOME == mount

    def cat_of(path):
        best = None
        best_len = -1
        for pfx, c in rules.items():
            if path == pfx or path.startswith(pfx + "/"):
                if len(pfx) > best_len:
                    best_len = len(pfx)
                    best = c
        return best

    # Home directory: visible dirs are "Your files", dotfiles handled by rules above.
    home_node = model.find(root, HOME)

    def walk(node, inherited):
        c = cat_of(node.full_path)
        if node.full_path in left_paths:
            c = LEFT
        if c is None:
            c = inherited
        # Home special handling
        if home_node is not None and node.parent is home_node and not node.name.startswith("."):
            c = USERF
        cat_bytes[c] += node.files_size
        for ch in node.children:
            walk(ch, c)

    # root-level files
    base_cat = SYSTEM if is_root_fs else OTHER
    cat_bytes[base_cat] += root.files_size
    for ch in root.children:
        start = cat_of(ch.full_path)
        if ch.full_path in left_paths:
            start = LEFT
        if start is None:
            start = base_cat if ch is not home_node else USERF
        if ch is home_node:
            start = USERF
        walk(ch, start)

    # Collect drill-in lists
    if home_node is not None:
        for c in home_node.children:
            (appdata_nodes if c.name.startswith(".") else user_nodes).append(c)
    for base in (_home_sub(".config"), _home_sub(".local", "share"), _home_sub(".var", "app")):
        n = model.find(root, base)
        if n:
            appdata_nodes.extend(n.children)
    for base in (_home_sub(".cache"), "/var/cache", "/tmp"):
        n = model.find(root, base)
        if n:
            cache_nodes.extend(n.children)
    tagged = {APPS: None}
    for ch in root.children:
        if cat_of(ch.full_path) is None and ch is not home_node:
            other_nodes.append(ch)

    user_nodes.sort(key=lambda n: n.size, reverse=True)
    appdata_nodes.sort(key=lambda n: n.size, reverse=True)
    cache_nodes.sort(key=lambda n: n.size, reverse=True)
    other_nodes.sort(key=lambda n: n.size, reverse=True)

    # Unaccounted (reserved blocks, unreadable) -> System/Other
    scanned = root.size
    unaccounted = max(0, scan.used_bytes - scanned)
    cat_bytes[SYSTEM if is_root_fs else OTHER] += unaccounted

    return {
        "bytes": cat_bytes, "unaccounted": unaccounted,
        "user": user_nodes, "appdata": appdata_nodes, "cache": cache_nodes, "other": other_nodes,
        "trash": model.find(root, _home_sub(".local", "share", "Trash")),
    }


# ----------------------------------------------------------------------------- processes
CRITICAL_COMMS = {
    "systemd", "init", "systemd-journal", "systemd-logind", "systemd-udevd",
    "dbus-daemon", "dbus-broker", "Xorg", "Xwayland", "gnome-shell", "plasmashell",
    "kwin_x11", "kwin_wayland", "mutter", "gdm", "sddm", "lightdm", "pipewire",
    "pulseaudio", "wireplumber", "NetworkManager", "polkitd", "sshd", "login",
    "bash", "zsh", "fish", "sh",
}


class ProcGroup:
    def __init__(self, key, name, exe):
        self.key = key
        self.name = name
        self.exe = exe
        self.pids = []
        self.memory = 0
        self.critical = False


def running_programs():
    groups = {}
    self_pid = os.getpid()
    for entry in os.scandir("/proc"):
        if not entry.name.isdigit():
            continue
        pid = int(entry.name)
        if pid == self_pid:
            continue
        try:
            with open("/proc/%d/comm" % pid) as f:
                comm = f.read().strip()
        except Exception:
            continue
        exe = ""
        try:
            exe = os.readlink("/proc/%d/exe" % pid)
        except Exception:
            # kernel threads have no exe; skip them
            try:
                with open("/proc/%d/cmdline" % pid, "rb") as f:
                    if not f.read().strip(b"\x00"):
                        continue
            except Exception:
                continue
        key = exe or comm
        g = groups.get(key)
        if g is None:
            g = ProcGroup(key, nice_name(exe, comm), exe)
            g.critical = comm in CRITICAL_COMMS or pid == 1
            groups[key] = g
        g.pids.append(pid)
        g.memory += rss_of(pid)
    return sorted(groups.values(), key=lambda g: g.memory, reverse=True)


def rss_of(pid):
    try:
        with open("/proc/%d/statm" % pid) as f:
            return int(f.read().split()[1]) * PAGE
    except Exception:
        return 0


def nice_name(exe, comm):
    name = os.path.basename(exe) if exe else comm
    # Title-case common lowercase binaries lightly
    return name


def proc_owned_by_me(pid):
    try:
        return os.stat("/proc/%d" % pid).st_uid == UID
    except Exception:
        return False


def end_processes(pids, use_pkexec_for_root=True):
    """Returns (still_running, message). Sends SIGTERM then SIGKILL; root-owned via pkexec."""
    mine, others = [], []
    for pid in pids:
        (mine if proc_owned_by_me(pid) else others).append(pid)
    for pid in mine:
        try:
            os.kill(pid, signal.SIGTERM)
        except Exception:
            pass
    time.sleep(0.4)
    for pid in mine:
        try:
            os.kill(pid, 0)
            os.kill(pid, signal.SIGKILL)
        except Exception:
            pass
    message = None
    if others:
        if use_pkexec_for_root and which("pkexec"):
            try:
                subprocess.run(["pkexec", "kill", "-9"] + [str(p) for p in others], timeout=60)
            except Exception as e:
                message = str(e)
        else:
            message = "Some processes belong to another user and need administrator rights to end."
    still = []
    for pid in pids:
        try:
            os.kill(pid, 0)
            still.append(pid)
        except Exception:
            pass
    return still, message


# ----------------------------------------------------------------------------- trash / open
def to_trash(path):
    """Move a file or folder to the trash. Returns True on success."""
    if which("gio"):
        r = subprocess.run(["gio", "trash", path], stdout=subprocess.DEVNULL,
                           stderr=subprocess.DEVNULL)
        if r.returncode == 0:
            return True
    return _home_trash(path)


def _home_trash(path):
    try:
        trash = _home_sub(".local", "share", "Trash")
        files = os.path.join(trash, "files")
        info = os.path.join(trash, "info")
        os.makedirs(files, exist_ok=True)
        os.makedirs(info, exist_ok=True)
        base = os.path.basename(path.rstrip("/"))
        dest = os.path.join(files, base)
        i = 1
        while os.path.exists(dest):
            dest = os.path.join(files, "%s.%d" % (base, i))
            i += 1
        with open(os.path.join(info, os.path.basename(dest) + ".trashinfo"), "w") as f:
            f.write("[Trash Info]\nPath=%s\nDeletionDate=%s\n" %
                    (path, time.strftime("%Y-%m-%dT%H:%M:%S")))
        shutil.move(path, dest)
        return True
    except Exception:
        return False


def empty_trash():
    freed = 0
    for base in [_home_sub(".local", "share", "Trash")] + _drive_trashes():
        for sub in ("files", "info"):
            d = os.path.join(base, sub)
            if os.path.isdir(d):
                for name in os.listdir(d):
                    p = os.path.join(d, name)
                    try:
                        if os.path.isdir(p) and not os.path.islink(p):
                            shutil.rmtree(p, ignore_errors=True)
                        else:
                            os.remove(p)
                    except Exception:
                        pass
    return freed


def _drive_trashes():
    out = []
    for d in list_drives():
        for cand in (os.path.join(d.mount, ".Trash-%d" % UID),):
            if os.path.isdir(cand):
                out.append(cand)
    return out


def open_in_file_manager(path):
    opener = which("xdg-open") or which("gio")
    if not opener:
        return False
    try:
        if opener.endswith("gio"):
            subprocess.Popen(["gio", "open", path])
        else:
            subprocess.Popen([opener, path])
        return True
    except Exception:
        return False


def delete_permanently(path):
    try:
        if os.path.isdir(path) and not os.path.islink(path):
            shutil.rmtree(path)
        else:
            os.remove(path)
        return True
    except Exception:
        return False
