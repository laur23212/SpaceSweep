"""Optional update support for the AppImage. Both checking and installing are opt-in,
stored in ~/.config/spacesweep/settings.ini. An AppImage updates by downloading the new
.AppImage, verifying its SHA-256, and replacing the file it was launched from."""
import os
import time
import json
import hashlib
import threading
import configparser
import urllib.request

from .ui import Row, Button, HEADER, NOTE
from .model import fmt_size

APP_VERSION = "1.0.0"
REPO = "laur23212/SpaceSweep"
ASSET = "SpaceSweep-x86_64.AppImage"
API_RELEASES = "https://api.github.com/repos/%s/releases?per_page=30" % REPO
RELEASES_PAGE = "https://github.com/%s/releases" % REPO

CONFIG_DIR = os.path.join(os.path.expanduser("~"), ".config", "spacesweep")
CONFIG_FILE = os.path.join(CONFIG_DIR, "settings.ini")


class Release:
    def __init__(self):
        self.version = ""
        self.notes = ""
        self.url = ""
        self.sha256 = ""
        self.size = 0


def _cfg():
    c = configparser.ConfigParser()
    try:
        c.read(CONFIG_FILE)
    except Exception:
        pass
    if "updates" not in c:
        c["updates"] = {}
    return c


def get_bool(key, default):
    c = _cfg()
    return c["updates"].get(key, "1" if default else "0") == "1"


def set_bool(key, val):
    c = _cfg()
    c["updates"][key] = "1" if val else "0"
    _save(c)


def get_str(key, default=""):
    return _cfg()["updates"].get(key, default)


def set_str(key, val):
    c = _cfg()
    c["updates"][key] = val
    _save(c)


def _save(c):
    try:
        os.makedirs(CONFIG_DIR, exist_ok=True)
        with open(CONFIG_FILE, "w") as f:
            c.write(f)
    except Exception:
        pass


def cmp_version(a, b):
    def parts(v):
        v = (v or "").lstrip("vV").split("-")[0]
        return [int(x) if x.isdigit() else 0 for x in v.split(".")]
    pa, pb = parts(a), parts(b)
    for i in range(max(len(pa), len(pb))):
        x = pa[i] if i < len(pa) else 0
        y = pb[i] if i < len(pb) else 0
        if x != y:
            return (x > y) - (x < y)
    return 0


class Updater:
    def __init__(self, controller):
        self.c = controller
        self.available = None
        self.checking = False
        self.status = ""
        self.appimage = os.environ.get("APPIMAGE")  # set only when running as an AppImage

    # -------------------------------------------------- lifecycle
    def startup(self):
        if self.c.shot_dir is not None:
            return
        if get_bool("check", True) and self._due():
            threading.Timer(4.0, lambda: self.check(False)).start()

    def _due(self):
        last = get_str("last_check")
        if not last:
            return True
        try:
            return (time.time() - float(last)) > 23 * 3600
        except Exception:
            return True

    def check(self, manual):
        if self.checking:
            return
        self.checking = True
        self.status = "Checking…"
        self.c.s.refresh_all()

        def work():
            try:
                rel = self._fetch()
                set_str("last_check", str(time.time()))
                if cmp_version(rel.version, APP_VERSION) > 0 and get_str("skip") != rel.version:
                    self.available = rel
                    self.status = "SpaceSweep %s is available" % rel.version
                    self.c.build_nav()
                    if manual:
                        self.c.s.toast(self.status)
                else:
                    self.status = "You're up to date (%s)" % APP_VERSION
                    if manual:
                        self.c.s.toast("SpaceSweep is up to date")
            except Exception as e:
                self.status = "Couldn't check for updates: %s" % e
                if manual:
                    self.c.s.toast(self.status)
            finally:
                self.checking = False
                self.c.s.refresh_all()
        threading.Thread(target=work, daemon=True).start()

    def _fetch(self):
        # The repo also holds Windows releases, so pick the newest release that actually
        # carries the Linux AppImage rather than whatever happens to be tagged "latest".
        req = urllib.request.Request(API_RELEASES, headers={"User-Agent": "SpaceSweep/%s" % APP_VERSION,
                                                            "Accept": "application/vnd.github+json"})
        with urllib.request.urlopen(req, timeout=15) as resp:
            releases = json.loads(resp.read().decode("utf-8"))
        for data in releases:
            if data.get("draft") or data.get("prerelease"):
                continue
            asset = next((a for a in data.get("assets", []) if a.get("name") == ASSET), None)
            if not asset:
                continue
            rel = Release()
            rel.version = (data.get("tag_name", "") or "").replace("linux-", "").lstrip("vV")
            rel.notes = data.get("body", "")
            rel.url = asset.get("browser_download_url", RELEASES_PAGE)
            rel.size = asset.get("size", 0)
            dig = asset.get("digest", "")
            if dig.startswith("sha256:"):
                rel.sha256 = dig[7:]
            if not rel.sha256:
                sums = next((a for a in data["assets"] if a.get("name", "").startswith("SHA256SUMS")), None)
                if sums:
                    try:
                        with urllib.request.urlopen(sums["browser_download_url"], timeout=15) as r:
                            for line in r.read().decode().splitlines():
                                if ASSET in line:
                                    rel.sha256 = line.split()[0]
                    except Exception:
                        pass
            return rel
        raise RuntimeError("no AppImage release found yet")

    # -------------------------------------------------- apply
    def update_now(self):
        rel = self.available
        if not rel:
            return
        if not self.appimage:
            system_open(rel.url)
            self.c.s.toast("Opened the download page")
            return
        self.c.s.busy = True
        self.c.s.busy_title = "Downloading SpaceSweep %s…" % rel.version
        self.c.s.busy_progress = 0

        def work():
            try:
                path = self._download(rel)
                os.replace(path, self.appimage)
                os.chmod(self.appimage, 0o755)
                self.c.s.busy = False
                self.c.s.toast("Updated to %s — restart SpaceSweep to use it" % rel.version)
            except Exception as e:
                self.c.s.busy = False
                self.c.s.toast("Update failed: %s" % e)
            self.c.s.refresh_all()
        threading.Thread(target=work, daemon=True).start()

    def _download(self, rel):
        tmp = os.path.join(CONFIG_DIR, "update.AppImage.part")
        os.makedirs(CONFIG_DIR, exist_ok=True)
        req = urllib.request.Request(rel.url, headers={"User-Agent": "SpaceSweep"})
        h = hashlib.sha256()
        done = 0
        with urllib.request.urlopen(req, timeout=30) as resp, open(tmp, "wb") as f:
            total = int(resp.headers.get("Content-Length", rel.size or 0))
            while True:
                chunk = resp.read(262144)
                if not chunk:
                    break
                f.write(chunk)
                h.update(chunk)
                done += len(chunk)
                if total:
                    self.c.s.busy_progress = min(0.99, done / total)
                    self.c.s.needs_redraw = True
        if rel.sha256 and h.hexdigest().lower() != rel.sha256.lower():
            os.remove(tmp)
            raise RuntimeError("the download didn't match its SHA-256 checksum")
        return tmp

    # -------------------------------------------------- settings UI
    def settings_rows(self, vm):
        check = get_bool("check", True)
        auto = get_bool("auto", False)
        vm.rows.append(Row(kind=HEADER, text="Updates"))
        vm.rows.append(Row(text="Check for updates automatically",
                           sub="Looks on GitHub (%s) for a newer SpaceSweep. Nothing else is sent." % REPO,
                           icon="refresh", marker=(62, 230, 181)))
        vm.rows[-1].buttons = [_toggle(check, lambda: self._flip("check", not check), False)]
        vm.rows.append(Row(text="Download and install updates automatically",
                           sub=("Downloads in the background and swaps the AppImage." if self.appimage
                                else "Only works when SpaceSweep runs as an AppImage."),
                           icon="download", marker=(62, 230, 181)))
        vm.rows[-1].buttons = [_toggle(auto and bool(self.appimage),
                                       lambda: self._flip("auto", not auto),
                                       not self.appimage or not check)]
        status = self.status or ("Last checked " + _ago(get_str("last_check"))) if get_str("last_check") else "Not checked yet"
        vm.rows.append(Row(text="Check now", sub=status, icon="check", marker=(62, 230, 181),
                           on_open=lambda: self.check(True)))
        vm.rows[-1].buttons = [Button("Checking…" if self.checking else "Check now", icon="refresh",
                                      primary=True, disabled=self.checking, on_click=lambda: self.check(True))]
        if self.available:
            vm.rows.append(Row(text="SpaceSweep %s is available" % self.available.version,
                               sub="You have %s" % APP_VERSION, icon="download", marker=(255, 181, 71)))
            vm.rows[-1].buttons = [Button("Update now" if self.appimage else "Download",
                                          icon="download", primary=True, on_click=self.update_now)]
        vm.rows.append(Row(text="Version", sub="SpaceSweep for Linux %s%s" % (
            APP_VERSION, "  ·  AppImage" if self.appimage else ""), icon="info", marker=(138, 147, 160)))

    def _flip(self, key, val):
        set_bool(key, val)
        self.c.s.refresh_all()


def _toggle(on, click, disabled):
    return Button("On" if on else "Off", icon=("check" if on else None),
                  primary=on and not disabled, disabled=disabled,
                  on_click=None if disabled else click)


def _ago(ts):
    try:
        secs = time.time() - float(ts)
    except Exception:
        return "recently"
    if secs < 3600:
        return "%d min ago" % (secs // 60)
    if secs < 86400:
        return "%d h ago" % (secs // 3600)
    return "%d days ago" % (secs // 86400)


def system_open(url):
    try:
        import subprocess
        subprocess.Popen(["xdg-open", url])
    except Exception:
        pass
