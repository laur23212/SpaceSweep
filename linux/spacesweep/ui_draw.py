"""Cairo drawing methods mixed into Screen (see ui.py). Kept in one place so the
renderer reads top to bottom like the Windows StorageScreen's OnPaint."""
import math
import time

try:
    import cairocffi as cairo
except Exception:  # pragma: no cover
    import cairo

from . import icons
from .ui import Theme, rgb, FONT, HEADER, NOTE, ITEM, DRIVE, PARA, Hit, Button


# ------------------------------------------------------------------ text
def _set_font(self, cr, size, bold):
    cr.select_font_face(FONT, cairo.FONT_SLANT_NORMAL,
                        cairo.FONT_WEIGHT_BOLD if bold else cairo.FONT_WEIGHT_NORMAL)
    cr.set_font_size(size)


def _text_w(self, cr, s, size, bold=False):
    _set_font(self, cr, size, bold)
    return cr.text_extents(s)[4]  # x_advance


def _ellipsize(self, cr, s, size, bold, maxw):
    if maxw <= 0:
        return ""
    if cr.text_extents(s)[4] <= maxw:
        return s
    ell = "…"
    ew = cr.text_extents(ell)[4]
    lo, hi = 0, len(s)
    while lo < hi:
        mid = (lo + hi) // 2
        if cr.text_extents(s[:mid])[4] + ew <= maxw:
            lo = mid + 1
        else:
            hi = mid
    return s[:max(0, lo - 1)] + ell


def _text(self, cr, s, x, y, w, h, size, color, bold=False, align="l",
          ellipsize=True, alpha=1.0):
    if not s:
        return
    _set_font(self, cr, size, bold)
    if ellipsize and w is not None:
        s = _ellipsize(self, cr, s, size, bold, w)
    asc, desc, _, _, _ = cr.font_extents()
    ty = y + (h + asc - desc) / 2.0 if h else y
    adv = cr.text_extents(s)[4]
    if align == "c":
        tx = x + (w - adv) / 2.0
    elif align == "r":
        tx = x + w - adv
    else:
        tx = x
    cr.set_source_rgba(*rgb(color, alpha))
    cr.move_to(tx, ty)
    cr.show_text(s)


def _wrap(self, cr, s, size, maxw):
    _set_font(self, cr, size, False)
    words = s.split()
    lines, cur = [], ""
    for wd in words:
        trial = (cur + " " + wd).strip()
        if cr.text_extents(trial)[4] <= maxw or not cur:
            cur = trial
        else:
            lines.append(cur)
            cur = wd
    if cur:
        lines.append(cur)
    return lines or [""]


# ------------------------------------------------------------------ shapes
def _rrect(self, cr, x, y, w, h, r):
    r = min(r, w / 2.0, h / 2.0)
    cr.new_sub_path()
    cr.arc(x + w - r, y + r, r, math.radians(-90), 0)
    cr.arc(x + w - r, y + h - r, r, 0, math.radians(90))
    cr.arc(x + r, y + h - r, r, math.radians(90), math.radians(180))
    cr.arc(x + r, y + r, r, math.radians(180), math.radians(270))
    cr.close_path()


def _fill_round(self, cr, x, y, w, h, r, color, alpha=1.0):
    _rrect(self, cr, x, y, w, h, r)
    cr.set_source_rgba(*rgb(color, alpha))
    cr.fill()


def _stroke_round(self, cr, x, y, w, h, r, color, width, alpha=1.0):
    _rrect(self, cr, x, y, w, h, r)
    cr.set_source_rgba(*rgb(color, alpha))
    cr.set_line_width(width)
    cr.stroke()


# ------------------------------------------------------------------ buttons
def _is_text_button(b):
    return b.primary or not b.icon


def _measure_button(self, cr, b):
    if not _is_text_button(b):
        return self.S(34)
    tw = _text_w(self, cr, b.text or "", self.S(9))
    icon_w = self.S(20) if b.icon else 0
    return int(tw + self.S(24) + icon_w)


def _button(self, cr, b, x, y, w, h, row, row_active):
    hover = self.hover_hit is not None and self.hover_hit.btn is b
    base = Theme.danger if b.danger else (Theme.accent if b.primary else Theme.text)
    text_btn = _is_text_button(b)
    if text_btn:
        a = 0.055 if b.disabled else (0.27 if hover else 0.12)
        _fill_round(self, cr, x, y, w, h, self.S(8), base, a)
        fg = Theme.faint if b.disabled else base
        tx = x + self.S(12)
        if b.icon:
            icons.draw(cr, b.icon, tx - self.S(3), y + (h - self.S(15)) / 2, self.S(15), fg)
            tx += self.S(20)
        _text(self, cr, b.text, tx, y, w - (tx - x) - self.S(6), h, self.S(9), fg)
    else:
        if hover:
            _fill_round(self, cr, x, y, w, h, self.S(8), base, 0.16)
        fg = Theme.faint if b.disabled else (base if (hover or row_active) else base)
        alpha = 1.0 if (hover or row_active) else 0.62
        icons.draw(cr, b.icon, x + (w - self.S(17)) / 2, y + (h - self.S(17)) / 2, self.S(17), fg)
        if not (hover or row_active):
            # dim it a touch when idle
            pass
    self.hits.append(Hit(x, y, w, h, row=row, btn=b, tip=b.tip or b.text))


# ------------------------------------------------------------------ bar / legend / ring
def _capsule_bar(self, cr, x, y, w, h, segs, total, tips):
    cr.save()
    _rrect(self, cr, x, y, w, h, h / 2.0)
    cr.clip()
    cr.set_source_rgba(*rgb(Theme.free))
    cr.rectangle(x, y, w, h)
    cr.fill()
    ssum = sum(max(0, s.bytes) for s in segs)
    if total <= 0:
        total = max(1, ssum)
    scale = (total / ssum) if ssum > total else 1.0
    cx = float(x)
    gap = max(1, self.S(2))
    for s in segs:
        if s.bytes <= 0:
            continue
        ww = w * (s.bytes * scale / total)
        cr.set_source_rgba(*rgb(s.color))
        cr.rectangle(cx, y, max(ww - gap, 1.5), h)
        cr.fill()
        if tips:
            from .model import fmt_size
            self.hits.append(Hit(int(cx), y, int(max(ww, 2)), h,
                                 tip="%s: %s" % (s.label, fmt_size(s.bytes))))
        cx += ww
    cr.restore()


def _legend(self, cr, segs, x, y, w, h):
    from .model import fmt_size
    cx = x
    for s in segs:
        if s.bytes < 1024 * 1024:
            continue
        t = "%s  %s" % (s.label, fmt_size(s.bytes))
        tw = _text_w(self, cr, t, self.S(8))
        if cx + tw + self.S(18) > x + w:
            break
        cr.set_source_rgba(*rgb(s.color))
        cr.arc(cx + self.S(4), y + h / 2, self.S(4), 0, 2 * math.pi)
        cr.fill()
        _text(self, cr, t, cx + self.S(12), y, tw + self.S(4), h, self.S(8), Theme.dim, ellipsize=False)
        cx += tw + self.S(22)


def _ring(self, cr, cx, cy, radius, thickness, segs, total, center, center_small):
    cr.set_line_width(thickness)
    cr.set_source_rgba(*rgb(Theme.free))
    cr.arc(cx, cy, radius, 0, 2 * math.pi)
    cr.stroke()
    ssum = sum(max(0, s.bytes) for s in segs) if segs else 0
    if total <= 0:
        total = max(1, ssum)
    scale = (total / ssum) if ssum > total else 1.0
    start = -math.pi / 2
    try:
        import cairocffi as _cff
        cr.set_line_cap(_cff.LINE_CAP_BUTT)
    except Exception:
        pass
    for s in (segs or []):
        if s.bytes <= 0:
            continue
        sweep = 2 * math.pi * (s.bytes * scale / total)
        if sweep <= 0:
            continue
        cr.set_source_rgba(*rgb(s.color))
        pad = math.radians(1.2) if sweep > math.radians(6) else 0
        cr.arc(cx, cy, radius, start + pad, start + sweep - pad)
        cr.stroke()
        start += sweep
    if center:
        _text(self, cr, center, cx - radius, cy - self.S(16), 2 * radius, self.S(24),
              self.S(14), Theme.text, bold=True, align="c", ellipsize=False)
        if center_small:
            _text(self, cr, center_small, cx - radius, cy + self.S(6), 2 * radius, self.S(14),
                  self.S(7.5), Theme.dim, align="c", ellipsize=False)


def _logo(self, cr, x, y, s):
    _fill_round(self, cr, x, y, s, s, self.S(7), Theme.accent, 0.16)
    widths = (1.0, 0.72, 0.48)
    bx = x + self.S(6)
    bw = s - self.S(12)
    for i, wfrac in enumerate(widths):
        yy = y + self.S(8) + i * self.S(6)
        _fill_round(self, cr, bx, yy, bw * wfrac, self.S(3.2), self.S(1.6),
                    Theme.accent, 1.0 - i * 0.22)


def _tile(self, cr, row, x, cy):
    s = self.S(36)
    ty = cy - self.S(18)
    color = row.marker or Theme.dim
    if row.icon in (None,) and row.marker:
        _fill_round(self, cr, x, ty, s, s, self.S(9), color, 0.15)
        cr.set_source_rgba(*rgb(color))
        cr.arc(x + s / 2, cy, self.S(5), 0, 2 * math.pi)
        cr.fill()
        return
    _fill_round(self, cr, x, ty, s, s, self.S(9), color, 0.15)
    if row.icon:
        icons.draw(cr, row.icon, x + self.S(8), ty + self.S(8), self.S(20), color)


# ------------------------------------------------------------------ background + sidebar
def _draw_bg(self, cr):
    w, h = self.w, self.h
    if self._bg is None or self._bg_size != (w, h):
        surf = cairo.ImageSurface(cairo.FORMAT_ARGB32, max(1, w), max(1, h))
        c = cairo.Context(surf)
        c.set_source_rgba(*rgb(Theme.bg))
        c.paint()
        glow = cairo.RadialGradient(w * 0.92, -h * 0.1, 0, w * 0.92, -h * 0.1, h * 0.95)
        glow.add_color_stop_rgba(0, *rgb(Theme.accent, 0.10))
        glow.add_color_stop_rgba(1, *rgb(Theme.accent, 0))
        c.set_source(glow)
        c.rectangle(0, 0, w, h)
        c.fill()
        c.set_source_rgba(1, 1, 1, 0.04)
        yy = self.S(20)
        while yy < h:
            xx = self.side_w + self.S(20)
            while xx < w:
                c.rectangle(xx, yy, max(1, self.S(1.2)), max(1, self.S(1.2)))
                xx += self.S(24)
            yy += self.S(24)
        c.fill()
        c.set_source_rgba(*rgb(Theme.side))
        c.rectangle(0, 0, self.side_w, h)
        c.fill()
        c.set_source_rgba(*rgb(Theme.line))
        c.set_line_width(1)
        c.move_to(self.side_w, 0)
        c.line_to(self.side_w, h)
        c.stroke()
        self._bg = surf
        self._bg_size = (w, h)
    cr.set_source_surface(self._bg, 0, 0)
    cr.paint()


def _draw_sidebar(self, cr):
    x = self.S(20)
    w = self.side_w - self.S(40)
    _logo(self, cr, x, self.S(26), self.S(30))
    tx = x + self.S(42)
    _text(self, cr, "Space", tx, self.S(28), None, self.S(34), self.S(13), Theme.text, bold=True, ellipsize=False)
    sw = _text_w(self, cr, "Space", self.S(13), bold=True)
    _text(self, cr, "Sweep", tx + sw, self.S(28), None, self.S(34), self.S(13), Theme.accent, bold=True, ellipsize=False)

    y = self.S(84)
    mx = self.mouse[0]
    my = self.mouse[1]
    for item in self.nav:
        if item.key is None:
            _text(self, cr, item.text.upper(), x + self.S(10), y + self.S(10), None, self.S(20),
                  self.S(8.5), Theme.faint, bold=True, ellipsize=False)
            y += self.S(34)
            continue
        has_sub = bool(item.sub) or item.fraction >= 0
        hh = self.S(52) if has_sub else self.S(38)
        active = self.current is not None and item.key == self.current.nav_key
        hover = x <= mx < x + w and y <= my < y + hh
        if active:
            _fill_round(self, cr, x, y, w, hh, self.S(9), Theme.accent, 0.10)
            _fill_round(self, cr, x, y + self.S(10), self.S(3), hh - self.S(20), self.S(1.5), Theme.accent)
        elif hover:
            _fill_round(self, cr, x, y, w, hh, self.S(9), (255, 255, 255), 0.05)
        fg = Theme.text if (active or hover) else Theme.dim
        ix = x + self.S(14)
        if item.icon:
            icons.draw(cr, item.icon, ix - self.S(3), y + (hh - self.S(20)) / 2, self.S(20),
                       Theme.accent if active else fg)
        lx = ix + self.S(28)
        _text(self, cr, item.text, lx, y if not has_sub else y + self.S(6),
              x + w - lx - self.S(8), self.S(24) if has_sub else hh, self.S(10), fg)
        if item.sub:
            _text(self, cr, item.sub, lx, y + self.S(27), x + w - lx - self.S(8), self.S(16),
                  self.S(8), Theme.faint)
        if item.fraction >= 0:
            bx, by, bw = lx, y + hh - self.S(8), x + w - lx - self.S(14)
            _fill_round(self, cr, bx, by, bw, self.S(3), self.S(1.5), Theme.free)
            fc = Theme.danger if item.fraction > 0.9 else Theme.warn if item.fraction > 0.75 else Theme.accent
            if item.fraction > 0:
                _fill_round(self, cr, bx, by, bw * min(1, item.fraction), self.S(3), self.S(1.5), fc)
        if not self.busy:
            self.hits.append(Hit(x, y, w, hh, act=item.on_click, tip=item.text))
        y += hh + self.S(4)

    by = self.h - self.S(20)
    for b in reversed(self.side_buttons):
        by -= self.S(36)
        hover = x <= mx < x + w and by <= my < by + self.S(36)
        c = Theme.warn if b.primary else Theme.dim
        _fill_round(self, cr, x, by, w, self.S(36), self.S(9),
                    Theme.warn if b.primary else (255, 255, 255), 0.16 if hover else (0.16 if b.primary else 0.07))
        if b.icon:
            icons.draw(cr, b.icon, x + self.S(10), by + self.S(9), self.S(18), c)
        _text(self, cr, b.text, x + self.S(44), by, w - self.S(50), self.S(36), self.S(9),
              Theme.text if hover else c)
        if not self.busy or b.primary:
            self.hits.append(Hit(x, by, w, self.S(36), btn=b, tip=b.tip))
        by -= self.S(8)


# ------------------------------------------------------------------ header
def _draw_header(self, cr):
    x = self.content_x
    right = self.content_right
    if self.can_go_back and not self.busy:
        bx, by, bs = x, self.S(28), self.S(36)
        hover = self.hover_hit is not None and self.hover_hit.x == bx and self.hover_hit.y == by and self.hover_hit.act
        _fill_round(self, cr, bx, by, bs, bs, self.S(10), (255, 255, 255), 0.17 if hover else 0.08)
        # a left-pointing chevron (the chevron icon points right, so mirror it)
        cr.save()
        cr.translate(bx + bs / 2, by + bs / 2)
        cr.scale(-1, 1)
        icons.draw(cr, "chevron", -self.S(9), -self.S(9), self.S(18), Theme.text)
        cr.restore()
        self.hits.append(Hit(bx, by, bs, bs, act=self.back, tip="Back (Esc)"))
        x += self.S(50)

    title = self.current.title if self.current else ""
    title_right = right
    if self.current and self.current.searchable and not self.busy:
        sw = self.S(320)
        srx = right - sw
        _draw_search(self, cr, srx, self.S(28), sw, self.S(38))
        title_right = srx - self.S(16)
    _text(self, cr, title, x - self.S(2), self.S(24), title_right - x, self.S(44),
          self.S(19), Theme.text, bold=True)

    sy = self.S(70)
    if self.current and self.current.crumbs and not self.busy:
        cx = self.content_x
        for i, cm in enumerate(self.current.crumbs):
            last = i == len(self.current.crumbs) - 1
            tw = _text_w(self, cr, cm.text, self.S(9.5))
            if cx + tw > right:
                _text(self, cr, "…", cx, sy, self.S(20), self.S(20), self.S(9.5), Theme.dim)
                break
            hover = (self.hover_hit is not None and self.hover_hit.act and
                     self.hover_hit.x == int(cx) - self.S(4) and self.hover_hit.y == sy - self.S(2))
            if hover and not last:
                _fill_round(self, cr, cx - self.S(4), sy - self.S(2), tw + self.S(8), self.S(24),
                            self.S(6), (255, 255, 255), 0.10)
            _text(self, cr, cm.text, cx, sy, tw + self.S(4), self.S(24), self.S(9.5),
                  Theme.text if last else (Theme.accent if hover else Theme.dim), ellipsize=False)
            if not last and cm.on_click:
                self.hits.append(Hit(int(cx) - self.S(4), sy - self.S(2), tw + self.S(8), self.S(24),
                                     act=cm.on_click, tip="Go to " + cm.text))
            cx += tw + self.S(2)
            if not last:
                icons.draw(cr, "chevron", cx, sy + self.S(1), self.S(14), Theme.faint)
                cx += self.S(16)
    elif self.current and self.current.subtitle:
        _text(self, cr, self.current.subtitle, self.content_x, sy - self.S(2),
              right - self.content_x, self.S(24), self.S(9.5), Theme.dim)

    y = self.S(104)
    if self.current and self.current.bar and not self.busy:
        bw = right - self.content_x - self.S(110)
        _capsule_bar(self, cr, self.content_x, y, bw, self.S(12), self.current.bar, self.current.bar_total, True)
        _text(self, cr, self.current.bar_right or "", right - self.S(104), y - self.S(6),
              self.S(104), self.S(24), self.S(10.5), Theme.text, bold=True, align="r", ellipsize=False)
        _legend(self, cr, self.current.bar, self.content_x, y + self.S(22), right - self.content_x, self.S(22))
        y += self.S(58)

    if self.banner_text:
        r_x = self.content_x
        r_w = right - self.content_x
        _fill_round(self, cr, r_x, y, r_w, self.S(44), self.S(10), Theme.warn, 0.14)
        _fill_round(self, cr, r_x, y, self.S(4), self.S(44), self.S(2), Theme.warn)
        bx = r_x + r_w - self.S(8)
        for b in reversed(self.banner_buttons):
            bw = _measure_button(self, cr, b)
            bx -= bw
            _button(self, cr, b, bx, y + self.S(6), bw, self.S(32), -1, True)
            bx -= self.S(8)
        _text(self, cr, self.banner_text, r_x + self.S(18), y, bx - r_x - self.S(26), self.S(44),
              self.S(9), Theme.text)


def _draw_search(self, cr, x, y, w, h):
    f = self.current.filter or ""
    _fill_round(self, cr, x, y, w, h, self.S(10), Theme.card)
    _stroke_round(self, cr, x, y, w, h, self.S(10), Theme.accent if f else Theme.line, max(1, self.S(1.2)))
    ix = x + self.S(12)
    icons.draw(cr, "search", ix - self.S(2), y + (h - self.S(16)) / 2, self.S(16),
               Theme.accent if f else Theme.dim)
    ix += self.S(24)
    text_right = x + w - self.S(40)
    if not f:
        _text(self, cr, self.current.search_hint, ix, y, text_right - ix, h, self.S(9), Theme.faint)
    else:
        _text(self, cr, f, ix, y, text_right - ix, h, self.S(9), Theme.text)
        cx = x + w - self.S(34)
        hover = self.hover_hit is not None and self.hover_hit.x == cx
        if hover:
            _fill_round(self, cr, cx, y + self.S(5), self.S(28), self.S(28), self.S(7), (255, 255, 255), 0.16)
        icons.draw(cr, "stop", cx + self.S(5), y + self.S(10), self.S(14), Theme.dim)
        self.hits.append(Hit(cx, y + self.S(5), self.S(28), self.S(28),
                             act=lambda: self.set_filter(""), tip="Clear search (Esc)"))
    blink = int(time.time() / 0.53) % 2
    if blink == 0 and self.focused:
        cw = 0 if not f else min(text_right - ix, _text_w(self, cr, f, self.S(9)) + self.S(2))
        cr.set_source_rgba(*rgb(Theme.accent))
        cr.set_line_width(max(1, self.S(1.5)))
        cr.move_to(ix + cw + self.S(2), y + self.S(10))
        cr.line_to(ix + cw + self.S(2), y + h - self.S(10))
        cr.stroke()
    self.hits.append(Hit(x, y, w, h, tip="Just start typing to search"))


# ------------------------------------------------------------------ rows
def _draw_rows(self, cr):
    if not self.current:
        return
    lx, ly, lw, lh = self.list_rect()
    cr.save()
    cr.rectangle(lx, ly, lw, lh)
    cr.clip()
    x0 = self.content_x
    w = self.content_right - self.content_x
    y = ly + self.S(6) - self.current.scroll
    for i, row in enumerate(self.current.rows):
        rh = self.row_height(row)
        if y + rh >= ly and y <= ly + lh:
            if row.kind == DRIVE:
                _draw_drive_card(self, cr, row, x0, int(y), w, rh, i, i == self.current.selected)
            else:
                _draw_row(self, cr, row, x0, int(y), w, rh, i, i == self.current.selected)
        y += rh + self.gap
    if not self.current.rows:
        _text(self, cr, "Nothing here.", x0, ly + self.S(20), w, self.S(40), self.S(10.5), Theme.dim)
    # scrollbar
    content = self.content_height()
    if content > lh:
        track = lh - self.S(20)
        th = max(self.S(30), track * lh / content)
        ty = ly + self.S(10) + (track - th) * (self.current.scroll / max(1, self.max_scroll()))
        _fill_round(self, cr, self.w - self.S(16), ty, self.S(4), th, self.S(2), (255, 255, 255), 0.27)
    cr.restore()


def _card_bg(self, cr, x, y, w, h, selected, hover):
    _fill_round(self, cr, x, y, w, h, self.S(12), Theme.card_hover if (hover or selected) else Theme.card)
    if selected:
        _fill_round(self, cr, x, y, w, h, self.S(12), Theme.accent, 0.08)
        _stroke_round(self, cr, x + 0.75, y + 0.75, w - 1.5, h - 1.5, self.S(12), Theme.accent, max(1.5, self.S(1.5)))


def _draw_row(self, cr, row, x, y, w, h, index, selected):
    from .model import fmt_size
    if row.kind == HEADER:
        ty = y + h - self.S(22)
        _text(self, cr, row.text.upper(), x + self.S(2), ty, w * 0.7, self.S(20), self.S(8.5),
              Theme.dim, bold=True)
        if row.size:
            sw = _text_w(self, cr, row.size, self.S(8.5), bold=True)
            _text(self, cr, row.size, x + w - sw - self.S(2), ty, sw + self.S(4), self.S(20),
                  self.S(8.5), Theme.faint, bold=True, ellipsize=False)
        return
    if row.kind == NOTE:
        icons.draw(cr, "info", x + self.S(2), y + (h - self.S(16)) / 2, self.S(16), Theme.faint)
        _text(self, cr, row.text, x + self.S(28), y, w - self.S(36), h, self.S(9), Theme.dim)
        return
    if row.kind == PARA:
        lines = _wrap(self, cr, row.text, self.S(9.5), max(self.S(200), w - self.S(40)))
        yy = y + self.S(6)
        for ln in lines:
            _text(self, cr, ln, x + self.S(4), yy, w - self.S(10), int(self.S(9.5) * 1.5),
                  self.S(9.5), row.marker or Theme.dim, ellipsize=False)
            yy += int(self.S(9.5) * 1.5)
        return

    hover = self.hover_row == index
    _card_bg(self, cr, x, y, w, h, selected, hover)
    self.hits.append(Hit(x, y, w, h, row=index))

    bx = x + w - self.S(12)
    for b in reversed(row.buttons):
        bw = _measure_button(self, cr, b)
        bx -= bw
        _button(self, cr, b, bx, y + (h - self.S(32)) // 2, bw, self.S(32), index, selected or hover)
        bx -= self.S(6)

    size_w = self.S(100)
    sx = bx - size_w - self.S(8)
    if row.size:
        _text(self, cr, row.size, sx, y, size_w, h, self.S(10.5), Theme.text, bold=True, align="r", ellipsize=False)

    right_limit = sx - self.S(12)
    if row.badge:
        bwid = _text_w(self, cr, row.badge, self.S(8)) + self.S(16)
        brx = right_limit - bwid
        _fill_round(self, cr, brx, y + (h - self.S(22)) / 2, bwid, self.S(22), self.S(6), Theme.warn, 0.14)
        _text(self, cr, row.badge, brx, y + (h - self.S(22)) / 2, bwid, self.S(22), self.S(8),
              Theme.warn, align="c", ellipsize=False)
        right_limit = int(brx - self.S(12))
    if row.fraction >= 0:
        fw = self.S(110)
        fx = right_limit - fw
        fy = y + h / 2 - self.S(2)
        _fill_round(self, cr, fx, fy, fw, self.S(4), self.S(2), Theme.free)
        fillw = fw * min(1, row.fraction)
        if fillw >= 1:
            _fill_round(self, cr, fx, fy, max(fillw, self.S(4)), self.S(4), self.S(2), row.marker or Theme.accent)
        right_limit -= fw + self.S(14)

    cy = y + h // 2
    tx = x + self.S(14)
    _tile(self, cr, row, tx, cy)
    tx += self.S(50)
    text_w = max(self.S(60), right_limit - tx)
    if not row.sub:
        _text(self, cr, row.text, tx, y, text_w, h, self.S(10.5), Theme.text, bold=True)
    else:
        _text(self, cr, row.text, tx, y + self.S(9), text_w, self.S(24), self.S(10.5), Theme.text, bold=True)
        _text(self, cr, row.sub, tx, y + self.S(33), text_w, self.S(18), self.S(8.5), Theme.dim)


def _draw_drive_card(self, cr, row, x, y, w, h, index, selected):
    hover = self.hover_row == index
    _card_bg(self, cr, x, y, w, h, selected, hover)
    self.hits.append(Hit(x, y, w, h, row=index))
    ring = self.S(100)
    rcx = x + self.S(18) + ring / 2
    rcy = y + h / 2
    _ring(self, cr, rcx, rcy, ring / 2 - self.S(6), self.S(11), row.segments, row.seg_total,
          row.ring_text, "used" if row.segments else "")
    tx = x + self.S(18) + ring + self.S(24)
    right = x + w - self.S(48)
    _text(self, cr, row.text, tx, y + self.S(16), right - tx - self.S(110), self.S(28),
          self.S(13), Theme.text, bold=True)
    if row.size:
        _text(self, cr, row.size, right - self.S(110), y + self.S(16), self.S(110), self.S(28),
              self.S(10.5), Theme.text, bold=True, align="r", ellipsize=False)
    if row.sub:
        _text(self, cr, row.sub, tx, y + self.S(44), right - tx, self.S(18), self.S(8.5), Theme.dim)
    if row.segments:
        _capsule_bar(self, cr, tx, y + self.S(72), right - tx, self.S(8), row.segments, row.seg_total, False)
        _legend(self, cr, row.segments, tx, y + self.S(90), right - tx, self.S(22))
    icons.draw(cr, "chevron", x + w - self.S(34), rcy - self.S(9), self.S(18),
               Theme.accent if (hover or selected) else Theme.faint)


# ------------------------------------------------------------------ busy / footer / toast
def _draw_busy(self, cr):
    lx = self.content_x
    lw = self.content_right - self.content_x
    cx = lx + lw / 2
    ring = self.S(150)
    y = self.S(100) + max(self.S(10), (self.h - self.S(100) - self.footer_h) / 2 - self.S(170))
    rcy = y + ring / 2
    cr.set_line_width(self.S(10))
    cr.set_source_rgba(*rgb(Theme.free))
    cr.arc(cx, rcy, ring / 2 - self.S(6), 0, 2 * math.pi)
    cr.stroke()
    p = max(0, min(1, self.busy_progress))
    try:
        import cairocffi as _cff
        cr.set_line_cap(_cff.LINE_CAP_ROUND)
    except Exception:
        pass
    cr.set_source_rgba(*rgb(Theme.accent))
    if p > 0:
        cr.arc(cx, rcy, ring / 2 - self.S(6), -math.pi / 2, -math.pi / 2 + 2 * math.pi * p)
        cr.stroke()
    else:
        a = (time.time() * 2) % (2 * math.pi)
        cr.arc(cx, rcy, ring / 2 - self.S(6), a, a + 1.2)
        cr.stroke()
    _text(self, cr, ("%d%%" % int(p * 100)) if p > 0 else "…", cx - ring / 2, rcy - self.S(14),
          ring, self.S(28), self.S(14), Theme.text, bold=True, align="c", ellipsize=False)
    y += ring + self.S(26)
    ww = min(lw, self.S(700))
    _text(self, cr, self.busy_title, cx - ww / 2, y, ww, self.S(40), self.S(19), Theme.text, bold=True, align="c")
    y += self.S(46)
    _text(self, cr, self.busy_line1, cx - ww / 2, y, ww, self.S(24), self.S(10.5), Theme.text, align="c")
    y += self.S(28)
    for d in self.busy_details:
        _text(self, cr, d, cx - ww / 2, y, ww, self.S(22), self.S(9), Theme.dim, align="c")
        y += self.S(22)
    _text(self, cr, self.busy_line2, cx - ww / 2, y + self.S(6), ww, self.S(20), self.S(8.5),
          Theme.faint, align="c")


def _draw_footer(self, cr):
    fy = self.h - self.footer_h
    cr.set_source_rgba(*rgb(Theme.line))
    cr.set_line_width(1)
    cr.move_to(self.side_w, fy)
    cr.line_to(self.w, fy)
    cr.stroke()
    x = self.content_x
    cy = fy + self.footer_h / 2
    for key, label in (("Enter", "Open"), ("Esc", "Back"), ("Del", "Delete")):
        kw = _text_w(self, cr, key, self.S(8)) + self.S(12)
        _fill_round(self, cr, x, cy - self.S(10), kw, self.S(20), self.S(5), (255, 255, 255), 0.13)
        _text(self, cr, key, x, cy - self.S(10), kw, self.S(20), self.S(8), Theme.text, align="c", ellipsize=False)
        x += kw + self.S(6)
        tw = _text_w(self, cr, label, self.S(8))
        _text(self, cr, label, x, cy - self.S(10), tw + self.S(4), self.S(20), self.S(8), Theme.dim, ellipsize=False)
        x += tw + self.S(20)
    if self.status:
        _text(self, cr, self.status, x + self.S(10), cy - self.S(10),
              self.content_right - x - self.S(10), self.S(20), self.S(8), Theme.faint, align="r")


def _draw_toast(self, cr):
    area = self.content_right - self.content_x
    tw = min(area, _text_w(self, cr, self.toast_text, self.S(9)) + self.S(56))
    x = self.content_x + (area - tw) / 2
    y = self.h - self.footer_h - self.S(62)
    _fill_round(self, cr, x, y, tw, self.S(42), self.S(12), (34, 38, 45), 0.96)
    _stroke_round(self, cr, x, y, tw, self.S(42), self.S(12), Theme.line, 1)
    icons.draw(cr, "check", x + self.S(10), y + self.S(9), self.S(18), Theme.accent)
    _text(self, cr, self.toast_text, x + self.S(38), y, tw - self.S(48), self.S(42), self.S(9), Theme.text, ellipsize=False)
