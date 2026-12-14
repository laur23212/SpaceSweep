"""Installed applications on Linux, the data they keep, leftovers, and removal.

Apps are discovered from (in order of trust for the "data it keeps" story):
  - Flatpak   -> each app's data is exactly ~/.var/app/<id>/{cache,config,data}
  - Snap      -> ~/snap/<name>/
  - dpkg      -> installed size from the package database
  - .desktop  -> anything else with a launcher (also how the self-test plants apps)
Data folders in ~/.config, ~/.cache, ~/.local/share and ~/.var/app are matched to
apps by id/name; the rest are shown as "possible leftovers"."""
import os
import re
import glob
import subprocess

from . import system, model
from .system import HOME, which, run, _home_sub

CONFIG = _home_sub(".config")
CACHE = _home_sub(".cache")
DATA = _home_sub(".local", "share")
STATE = _home_sub(".local", "state")
VARAPP = _home_sub(".var", "app")

STOP = {"org", "com", "net", "io", "app", "apps", "desktop", "gnome", "kde", "freedesktop",
        "the", "and", "gtk", "qt", "x11", "wayland", "linux", "data", "cache", "config",
        "share", "local", "user", "system", "default", "bin", "lib"}


def norm(s):
    return re.sub(r"[^a-z0-9]", "", (s or "").lower())


def tokens(s):
    out = []
    for w in re.split(r"[^a-z0-9]+", (s or "").lower()):
        if len(w) >= 3 and w not in STOP and not w.isdigit():
            if w not in out:
                out.append(w)
    return out


class App:
    def __init__(self, app_id, name, source):
        self.id = app_id
        self.name = name or app_id
        self.source = source           # flatpak | snap | apt | desktop
        self.icon = ""                 # icon name or path
        self.exec_path = ""
        self.install_bytes = 0
        self.size_measured = False
        self.data_dirs = []            # dirs clearly this app's
        self.cache_dirs = []           # subset that are caches (safe to clear)
        self.data_bytes = 0
        self.pkg = ""                  # package/ref name for uninstall
        self.keys = set()              # normalised id/name fragments for matching
        self.toks = []

    @property
    def total_bytes(self):
        return self.install_bytes + self.data_bytes

    def matches_dir(self, dirname):
        n = norm(dirname)
        if len(n) < 3:
            return False
        if n in self.keys:
            return True
        for k in self.keys:
            if len(k) >= 4 and (n == k or n.startswith(k) or k.startswith(n)) and abs(len(n) - len(k)) <= 3:
                return True
        t = tokens(dirname)
        for tk in self.toks:
            if tk in t or norm(tk) == n:
                return True
        return False


# ----------------------------------------------------------------------------- discovery
def desktop_dirs():
    dirs = [os.path.join(DATA, "applications"),
            "/usr/share/applications", "/usr/local/share/applications",
            "/var/lib/flatpak/exports/share/applications",
            os.path.join(DATA, "flatpak", "exports", "share", "applications")]
    xdg = os.environ.get("XDG_DATA_DIRS", "")
    for d in xdg.split(":"):
        if d:
            dirs.append(os.path.join(d, "applications"))
    seen, out = set(), []
    for d in dirs:
        rd = os.path.realpath(d)
        if rd in seen:
            continue
        seen.add(rd)
        if os.path.isdir(d):
            out.append(d)
    return out


def parse_desktop(path):
    info = {}
    try:
        with open(path, "r", errors="ignore") as f:
            section = None
            for line in f:
                line = line.strip()
                if line.startswith("[") and line.endswith("]"):
                    section = line
                    continue
                if section != "[Desktop Entry]" or "=" not in line:
                    continue
                k, v = line.split("=", 1)
                info[k.strip()] = v.strip()
    except Exception:
        return None
    return info


def discover():
    apps = {}

    def add(app):
        apps[app.id] = app
        app.keys = set(filter(None, [norm(app.id.split(".")[-1]), norm(app.name)]))
        app.keys |= set(norm(p) for p in app.id.split(".") if len(p) >= 3 and p.lower() not in STOP)
        app.toks = tokens(app.name) + tokens(app.id.split(".")[-1])
        return app

    # 1) Flatpak (precise data mapping)
    if which("flatpak"):
        out = run(["flatpak", "list", "--app", "--columns=application,name"], timeout=15)
        for line in out.splitlines():
            parts = line.split("\t")
            if not parts or not parts[0]:
                continue
            app_id = parts[0].strip()
            name = parts[1].strip() if len(parts) > 1 else app_id
            a = add(App(app_id, name, "flatpak"))
            a.pkg = app_id
            a.icon = app_id

    # 2) Snap
    if which("snap"):
        out = run(["snap", "list"], timeout=15)
        for line in out.splitlines()[1:]:
            parts = line.split()
            if not parts:
                continue
            name = parts[0]
            if name in apps:
                continue
            a = add(App(name, name, "snap"))
            a.pkg = name
            a.icon = name

    # 3) .desktop launchers (covers apt apps and anything with a menu entry; used by the self-test)
    for d in desktop_dirs():
        for path in glob.glob(os.path.join(d, "*.desktop")):
            info = parse_desktop(path)
            if not info or info.get("NoDisplay", "").lower() == "true":
                continue
            if info.get("Type", "Application") != "Application":
                continue
            app_id = os.path.splitext(os.path.basename(path))[0]
            if app_id in apps:
                continue
            name = info.get("Name", app_id)
            a = add(App(app_id, name, "desktop"))
            a.icon = info.get("Icon", "")
            exe = info.get("Exec", "").split()[0] if info.get("Exec") else ""
            a.exec_path = which(os.path.basename(exe)) or exe

    # 4) dpkg sizes (for apt-installed apps that matched a .desktop id/name)
    if which("dpkg-query"):
        out = run(["dpkg-query", "-W", "-f", "${Package}\\t${Installed-Size}\\n"], timeout=20)
        sizes = {}
        for line in out.splitlines():
            parts = line.split("\t")
            if len(parts) == 2 and parts[1].strip().lstrip("-").isdigit():
                sizes[parts[0].strip()] = int(parts[1]) * 1024
        for a in apps.values():
            if a.source != "desktop":
                continue
            cand = norm(a.id.split(".")[-1])
            for pkg, sz in sizes.items():
                if norm(pkg) == cand or (len(cand) >= 4 and norm(pkg).startswith(cand)):
                    a.install_bytes = sz
                    a.size_measured = True
                    a.pkg = pkg
                    a.source = "apt"
                    break

    return list(apps.values())


# ----------------------------------------------------------------------------- data folders
def _size(path, finder):
    n = finder(path)
    if n is not None:
        return n.size
    return _du(path)


def _du(path):
    total = 0
    try:
        for dirpath, dirnames, filenames in os.walk(path):
            for fn in filenames:
                try:
                    total += os.lstat(os.path.join(dirpath, fn)).st_size
                except Exception:
                    pass
    except Exception:
        pass
    return total


def measure(apps, finder):
    """Attach data_dirs/cache_dirs/data_bytes and size to each app; return leftover dirs."""
    bases = [CONFIG, CACHE, DATA, STATE, VARAPP]
    claimed = set()

    for a in apps:
        a.data_dirs, a.cache_dirs, a.data_bytes = [], [], 0

    # Flatpak: exact ~/.var/app/<id>
    for a in apps:
        if a.source == "flatpak":
            base = os.path.join(VARAPP, a.id)
            if os.path.isdir(base):
                for sub, is_cache in (("cache", True), ("config", False), ("data", False)):
                    p = os.path.join(base, sub)
                    if os.path.isdir(p):
                        a.data_dirs.append(p)
                        if is_cache:
                            a.cache_dirs.append(p)
                        claimed.add(p)
                claimed.add(base)
        elif a.source == "snap":
            p = os.path.join(HOME, "snap", a.id)
            if os.path.isdir(p):
                a.data_dirs.append(p)
                claimed.add(p)

    # Generic matching in ~/.config, ~/.cache, ~/.local/share, ~/.local/state
    for base, is_cache in ((CONFIG, False), (CACHE, True), (DATA, False), (STATE, False)):
        if not os.path.isdir(base):
            continue
        for name in os.listdir(base):
            full = os.path.join(base, name)
            if not os.path.isdir(full) or os.path.islink(full):
                continue
            best = None
            for a in apps:
                if a.source in ("flatpak", "snap"):
                    continue
                if a.matches_dir(name):
                    best = a
                    break
            if best is not None:
                best.data_dirs.append(full)
                if is_cache:
                    best.cache_dirs.append(full)
                claimed.add(full)

    for a in apps:
        if not a.size_measured:
            # best-effort install size from exec path's package already tried; else 0
            a.install_bytes = a.install_bytes
        a.data_bytes = sum(_size(d, finder) for d in a.data_dirs)

    # Leftovers: dirs in the data roots not claimed by any app and not a known system dir.
    leftovers = []
    for base, label in ((CONFIG, "~/.config"), (DATA, "~/.local/share"),
                        (CACHE, "~/.cache"), (VARAPP, "~/.var/app")):
        if not os.path.isdir(base):
            continue
        for name in sorted(os.listdir(base)):
            full = os.path.join(base, name)
            if full in claimed or not os.path.isdir(full) or os.path.islink(full):
                continue
            if name in SKIP_LEFTOVER or name.startswith("."):
                continue
            sz = _size(full, finder)
            if sz < 5 * 1024 * 1024:
                continue
            leftovers.append((full, label, sz))
    leftovers.sort(key=lambda x: x[2], reverse=True)
    return leftovers


SKIP_LEFTOVER = {
    "gtk-3.0", "gtk-4.0", "dconf", "pulse", "ibus", "fontconfig", "mesa_shader_cache",
    "mesa_shader_cache_db", "thumbnails", "glib-2.0", "mime", "icons", "fonts", "themes",
    "applications", "autostart", "systemd", "environment.d", "pip", "Trash", "gvfs-metadata",
    "recently-used.xbel", "user-dirs.dirs", "nvidia", "nv", "keyrings", "gnome-session",
    "xdg-desktop-portal", "flatpak", "snap", "containers", "procps",
}


# ----------------------------------------------------------------------------- clean / reset / remove
def cache_plan(app, finder):
    """Cache dirs (safe to clear) + re-downloadable content, inside the app's data."""
    items = []
    for d in app.cache_dirs:
        items.append(("cache", d, _size(d, finder)))
    # Also any subfolder literally named cache inside config/data
    for d in app.data_dirs:
        if d in app.cache_dirs:
            continue
        for sub in ("cache", "Cache", "GPUCache", "Code Cache", "ShaderCache", "logs"):
            p = os.path.join(d, sub)
            if os.path.isdir(p):
                items.append(("cache", p, _size(p, finder)))
    return items


def reset_plan(app, finder):
    items = []
    for d in app.data_dirs:
        items.append(("data", d, _size(d, finder)))
    return items


def clear_cache(app, finder):
    freed, failed = 0, []
    for kind, path, sz in cache_plan(app, finder):
        if _clear_dir_contents(path):
            freed += sz
        else:
            failed.append(path)
    return freed, failed


def reset(app, finder):
    """Send all the app's data to the trash so it starts fresh."""
    freed, failed = 0, []
    for kind, path, sz in reset_plan(app, finder):
        if system.to_trash(path):
            freed += sz
        else:
            failed.append(path)
    return freed, failed


def _clear_dir_contents(path):
    import shutil
    ok = True
    try:
        for name in os.listdir(path):
            p = os.path.join(path, name)
            try:
                if os.path.isdir(p) and not os.path.islink(p):
                    shutil.rmtree(p)
                else:
                    os.remove(p)
            except Exception:
                ok = False
    except Exception:
        return False
    return ok


def uninstall_command(app):
    """The command (list) to uninstall the app, and whether it needs pkexec."""
    if app.source == "flatpak":
        return (["flatpak", "uninstall", "-y", app.pkg or app.id], False)
    if app.source == "snap":
        return (["snap", "remove", app.pkg or app.id], True)
    if app.source == "apt" and app.pkg:
        return (["apt-get", "remove", "-y", app.pkg], True)
    return (None, False)


def uninstall(app):
    cmd, need_root = uninstall_command(app)
    if cmd is None:
        return False, "This app isn't managed by a package manager SpaceSweep can use. Remove it with your software manager."
    if need_root:
        if not which("pkexec"):
            return False, "Removing this app needs administrator rights (pkexec), which isn't available."
        cmd = ["pkexec"] + cmd
    try:
        r = subprocess.run(cmd, timeout=600)
        return r.returncode == 0, None if r.returncode == 0 else "The uninstaller returned an error."
    except Exception as e:
        return False, str(e)
