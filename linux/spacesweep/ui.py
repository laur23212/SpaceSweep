"""The SpaceSweep UI, ported to Cairo. One custom-painted surface (like the Windows
StorageScreen): sidebar, header, storage bar, drive rings, cards, breadcrumbs, search,
busy overlay, footer and toast. Rendering is host-agnostic so the live SDL window and the
headless PNG self-test share exactly the same drawing code."""
import math
import time

try:
    import cairocffi as cairo
except Exception:  # pragma: no cover
    import cairo

from . import icons


# ----------------------------------------------------------------------------- theme
class Theme:
    bg = (18, 20, 24)
    side = (13, 15, 18)
    line = (36, 40, 47)
    card = (27, 30, 35)
    card_hover = (33, 37, 43)
    text = (238, 241, 244)
    dim = (138, 147, 160)
    faint = (86, 94, 106)
    accent = (62, 230, 181)
    danger = (255, 107, 107)
    warn = (255, 181, 71)
    free = (44, 49, 57)


def rgb(c, a=1.0):
    return (c[0] / 255.0, c[1] / 255.0, c[2] / 255.0, a)


FONT = "DejaVu Sans"


# ----------------------------------------------------------------------------- view model
class Button:
    def __init__(self, text="", icon=None, on_click=None, primary=False, danger=False,
                 tip=None, disabled=False):
        self.text = text
        self.icon = icon
        self.on_click = on_click
        self.primary = primary
        self.danger = danger
        self.tip = tip or text
        self.disabled = disabled
        self._rect = None


HEADER, NOTE, ITEM, DRIVE, PARA = "header", "note", "item", "drive", "para"


class Row:
    def __init__(self, kind=ITEM, text="", sub=None, size=None, badge=None, marker=None,
                 icon=None, fraction=-1.0, on_open=None, on_delete=None, tag=None):
        self.kind = kind
        self.text = text
        self.sub = sub
        self.size = size
        self.badge = badge
        self.marker = marker
        self.icon = icon
        self.fraction = fraction
        self.on_open = on_open
        self.on_delete = on_delete
        self.buttons = []
        self.tag = tag
        # drive card
        self.segments = None
        self.seg_total = 0
        self.ring_text = None
        self._cached_w = -1
        self._cached_h = 0


class NavItem:
    def __init__(self, key=None, icon=None, text="", sub=None, fraction=-1.0, on_click=None):
        self.key = key
        self.icon = icon
        self.text = text
        self.sub = sub
        self.fraction = fraction
        self.on_click = on_click


class Crumb:
    def __init__(self, text, on_click=None):
        self.text = text
        self.on_click = on_click


class Segment:
    def __init__(self, label, bytes_, color):
        self.label = label
        self.bytes = bytes_
        self.color = color


class ViewModel:
    def __init__(self, title="", subtitle=None, nav_key=None):
        self.title = title
        self.subtitle = subtitle
        self.crumbs = None
        self.bar = None
        self.bar_total = 0
        self.bar_right = None
        self.rows = []
        self.rebuild = None
        self.selected = 0
        self.scroll = 0.0
        self.nav_key = nav_key
        self.searchable = False
        self.search_hint = "Type to search"
        self.filter = ""
        self.all_rows = None


def fmt_size_import():
    from .model import fmt_size
    return fmt_size


# ----------------------------------------------------------------------------- screen
class Hit:
    __slots__ = ("x", "y", "w", "h", "row", "btn", "act", "tip")

    def __init__(self, x, y, w, h, row=-1, btn=None, act=None, tip=None):
        self.x, self.y, self.w, self.h = x, y, w, h
        self.row, self.btn, self.act, self.tip = row, btn, act, tip

    def contains(self, px, py):
        return self.x <= px < self.x + self.w and self.y <= py < self.y + self.h


class Screen:
    def __init__(self, scale=1.0):
        self.scale = scale
        self.w = 1280
        self.h = 840
        self.current = None
        self.history = []
        self.nav = []
        self.side_buttons = []
        self.status = ""
        self.busy = False
        self.busy_title = ""
        self.busy_line1 = ""
        self.busy_line2 = ""
        self.busy_details = []
        self.busy_progress = 0.0
        self.banner_text = None
        self.banner_buttons = []
        self.scroll_target = 0.0
        self.hover_row = -1
        self.hover_hit = None
        self.hits = []
        self.toast_text = None
        self.toast_until = 0.0
        self.mouse = (-1, -1)
        self.focused = True
        self.needs_redraw = True
        self._bg = None
        self._bg_size = (0, 0)

    def S(self, v):
        return int(round(v * self.scale))

    # ---- navigation
    def show_root(self, vm):
        self.history = []
        self._set(vm)

    def navigate(self, vm):
        if self.current is not None:
            if vm.nav_key is None:
                vm.nav_key = self.current.nav_key
            self.history.append(self.current)
        self._set(vm)

    @property
    def can_go_back(self):
        return len(self.history) > 0

    def back(self):
        if not self.history:
            return
        prev = self.history.pop()
        if prev.rebuild:
            prev = self._rebuild_keeping(prev)
        self._set(prev)

    def refresh_all(self):
        newhist = []
        for v in self.history:
            newhist.append(self._rebuild_keeping(v) if v.rebuild else v)
        self.history = newhist
        if self.current and self.current.rebuild:
            self.current = self._rebuild_keeping(self.current)
        self._clamp()
        self.needs_redraw = True

    def _rebuild_keeping(self, old):
        try:
            vm = old.rebuild()
        except Exception:
            return old
        if vm is None:
            return old
        vm.rebuild = old.rebuild
        if vm.nav_key is None:
            vm.nav_key = old.nav_key
        if vm.searchable:
            vm.filter = old.filter or ""
            self._apply_filter(vm)
        vm.selected = min(old.selected, max(0, len(vm.rows) - 1))
        vm.scroll = old.scroll
        return vm

    def _set(self, vm):
        self.current = vm
        if vm is not None:
            if vm.searchable and vm.all_rows is None:
                self._apply_filter(vm)
            self.scroll_target = vm.scroll
            self._clamp()
            if vm.rows and not self._selectable(vm.rows[vm.selected]):
                self._move(1)
        self.hover_row = -1
        self.needs_redraw = True

    @staticmethod
    def _selectable(r):
        return r.kind in (ITEM, DRIVE)

    def _clamp(self):
        if not self.current:
            return
        if self.current.selected >= len(self.current.rows):
            self.current.selected = len(self.current.rows) - 1
        if self.current.selected < 0:
            self.current.selected = 0

    def toast(self, msg):
        self.toast_text = msg
        self.toast_until = time.time() + 4.5
        self.needs_redraw = True

    # ---- search
    def _apply_filter(self, vm):
        if vm.all_rows is None:
            vm.all_rows = vm.rows
        f = (vm.filter or "").strip().lower()
        if not f:
            vm.rows = vm.all_rows
            return
        words = f.split()
        rows = []
        for r in vm.all_rows:
            if r.kind != ITEM:
                continue
            hay = (r.text + " " + (r.sub or "")).lower()
            if all(w in hay for w in words):
                rows.append(r)
        if not rows:
            rows.append(Row(kind=NOTE, text="Nothing matches “%s”." % vm.filter))
        vm.rows = rows

    def set_filter(self, f):
        if not self.current or not self.current.searchable:
            return
        self.current.filter = f or ""
        self._apply_filter(self.current)
        self.current.selected = 0
        self.current.scroll = 0.0
        self.scroll_target = 0.0
        if self.current.rows and not self._selectable(self.current.rows[0]):
            self._move(1)
        self.needs_redraw = True

    # ---- layout metrics
    @property
    def side_w(self):
        return self.S(236)

    @property
    def content_x(self):
        return self.side_w + self.S(36)

    @property
    def content_right(self):
        return self.w - self.S(36)

    @property
    def footer_h(self):
        return self.S(44)

    def header_bottom(self):
        y = self.S(104)
        if self.current and self.current.bar:
            y += self.S(58)
        if self.banner_text:
            y += self.S(56)
        return y

    def row_height(self, r):
        if r.kind == HEADER:
            return self.S(40)
        if r.kind == NOTE:
            return self.S(34)
        if r.kind == DRIVE:
            return self.S(136)
        if r.kind == PARA:
            return self._para_height(r)
        return self.S(54) if not r.sub else self.S(62)

    @property
    def gap(self):
        return self.S(8)

    def _para_height(self, r):
        w = max(self.S(200), self.content_right - self.content_x - self.S(40))
        if r._cached_w == w and self._measure_cr is not None:
            return r._cached_h
        lines = self._wrap(self._measure_cr, r.text, self.S(9.5), w) if self._measure_cr else [r.text]
        r._cached_w = w
        r._cached_h = int(len(lines) * self.S(9.5) * 1.5) + self.S(14)
        return r._cached_h

    def list_rect(self):
        top = self.header_bottom()
        return (self.side_w, top, self.w - self.side_w, max(0, self.h - top - self.footer_h))

    def content_height(self):
        if not self.current:
            return 0
        h = 0
        for r in self.current.rows:
            h += self.row_height(r) + self.gap
        return h + self.S(16)

    def row_top(self, index):
        y = 0
        for i in range(index):
            y += self.row_height(self.current.rows[i]) + self.gap
        return y

    def max_scroll(self):
        _, _, _, lh = self.list_rect()
        return max(0, self.content_height() - lh)

    def ensure_visible(self, index):
        if not self.current or index < 0 or index >= len(self.current.rows):
            return
        top = self.row_top(index)
        h = self.row_height(self.current.rows[index])
        _, ly, _, lh = self.list_rect()
        if top < self.scroll_target + self.S(8):
            self.scroll_target = max(0, top - self.S(8))
        elif top + h > self.scroll_target + lh - self.S(8):
            self.scroll_target = top + h - lh + self.S(8)
        self.scroll_target = max(0, min(self.max_scroll(), self.scroll_target))

    def settle_scroll(self):
        if self.current:
            self.current.scroll = self.scroll_target

    def animate(self):
        dirty = False
        if self.current:
            d = self.scroll_target - self.current.scroll
            if abs(d) > 0.5:
                self.current.scroll += d * 0.35
                dirty = True
            elif d != 0:
                self.current.scroll = self.scroll_target
                dirty = True
        if self.toast_text and time.time() > self.toast_until:
            self.toast_text = None
            dirty = True
        if self.busy:
            dirty = True
        if dirty:
            self.needs_redraw = True
        return dirty

    # ---- input
    def selected_row(self):
        if not self.current or not (0 <= self.current.selected < len(self.current.rows)):
            return None
        return self.current.rows[self.current.selected]

    def open_selected(self):
        r = self.selected_row()
        if r and self._selectable(r) and r.on_open:
            r.on_open()

    def _move(self, d):
        if not self.current or not self.current.rows:
            return
        i = self.current.selected
        step = 1 if d == 0 else d
        if d != 0:
            i += d
        n = len(self.current.rows)
        while 0 <= i < n and not self._selectable(self.current.rows[i]):
            i += step
        if i < 0 or i >= n:
            if i < 0:
                self.scroll_target = 0
            self.needs_redraw = True
            return
        self.current.selected = i
        self.ensure_visible(i)
        self.needs_redraw = True

    def key(self, name, char=None):
        if not self.current or self.busy:
            return
        c = self.current
        if c.searchable and char and len(char) == 1 and char.isprintable():
            if not (char == " " and not (c.filter or "")):
                self.set_filter((c.filter or "") + char)
                return
        if c.searchable and c.filter and name in ("Backspace", "Escape"):
            self.set_filter("" if name == "Escape" else c.filter[:-1])
            return
        if name == "Down":
            self._move(1)
        elif name == "Up":
            self._move(-1)
        elif name in ("Page_Down", "PageDown"):
            for _ in range(8):
                self._move(1)
        elif name in ("Page_Up", "PageUp"):
            for _ in range(8):
                self._move(-1)
        elif name == "Home":
            c.selected = 0
            self._move(0)
        elif name == "End":
            c.selected = len(c.rows) - 1
            self._move(0)
        elif name in ("Return", "Enter", "Right"):
            self.open_selected()
        elif name in ("Escape", "BackSpace", "Backspace", "Left"):
            self.back()
        elif name == "Delete":
            r = self.selected_row()
            if r and r.on_delete:
                r.on_delete()

    def _hit_at(self, px, py):
        for hh in reversed(self.hits):
            if hh.contains(px, py) and (hh.btn or hh.act):
                return hh
        for hh in reversed(self.hits):
            if hh.contains(px, py):
                return hh
        return None

    def mouse_move(self, px, py):
        self.mouse = (px, py)
        hh = self._hit_at(px, py)
        row = hh.row if hh else -1
        if hh is not self.hover_hit or row != self.hover_row:
            self.hover_hit = hh
            self.hover_row = row
            self.needs_redraw = True
        return hh.tip if hh else None

    def mouse_down(self, px, py, button=1):
        self.focused = True
        if button == 8:  # back (mouse4)
            if not self.busy:
                self.back()
            return
        if button != 1:
            return
        hh = self._hit_at(px, py)
        if not hh:
            return
        if hh.btn:
            if hh.row >= 0 and self.current:
                self.current.selected = hh.row
            if not hh.btn.disabled and hh.btn.on_click:
                hh.btn.on_click()
            self.needs_redraw = True
            return
        if hh.act:
            hh.act()
            self.needs_redraw = True
            return
        if hh.row >= 0 and self.current and not self.busy:
            if self._selectable(self.current.rows[hh.row]):
                self.current.selected = hh.row
            self.needs_redraw = True

    def double_click(self, px, py):
        if self.busy:
            return
        hh = self._hit_at(px, py)
        if not hh or hh.btn or hh.act or hh.row < 0:
            return
        self.current.selected = hh.row
        self.open_selected()

    def wheel(self, dy):
        if not self.current:
            return
        self.scroll_target = max(0, min(self.max_scroll(), self.scroll_target - dy * self.S(60)))
        self.needs_redraw = True

    # ---- drawing entry
    _measure_cr = None

    def draw(self, cr, w, h):
        self.w, self.h = w, h
        Screen._measure_cr = cr
        self.hits = []
        cr.set_line_width(1)
        self._draw_bg(cr)
        self._draw_sidebar(cr)
        self._draw_header(cr)
        if self.busy:
            self._draw_busy(cr)
        else:
            self._draw_rows(cr)
        self._draw_footer(cr)
        if self.toast_text:
            self._draw_toast(cr)
        self.needs_redraw = False

    # (drawing helpers continue in ui_draw.py mixin)
    from .ui_draw import (_draw_bg, _draw_sidebar, _draw_header, _draw_rows, _draw_row,
                          _draw_drive_card, _draw_busy, _draw_footer, _draw_toast,
                          _text, _text_w, _ellipsize, _wrap, _rrect, _fill_round, _stroke_round,
                          _button, _measure_button, _capsule_bar, _legend, _ring, _logo, _tile)
