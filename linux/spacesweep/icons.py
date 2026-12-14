"""Minimal vector icons drawn with Cairo, so the app needs no icon font and stays
self-contained. draw(cr, name, x, y, size, color) renders inside an x,y,size,size box."""
import math


def _c(cr, color, a=1.0):
    cr.set_source_rgba(color[0] / 255.0, color[1] / 255.0, color[2] / 255.0, a)


def draw(cr, name, x, y, s, color):
    cr.save()
    cr.translate(x, y)
    cr.scale(s / 24.0, s / 24.0)   # all icons are authored in a 24x24 box
    cr.set_line_width(1.8)
    try:
        import cairocffi as _cff
        cr.set_line_cap(_cff.LINE_CAP_ROUND)
        cr.set_line_join(_cff.LINE_JOIN_ROUND)
    except Exception:
        pass
    _c(cr, color)
    fn = _ICONS.get(name, _dot)
    fn(cr, color)
    cr.restore()


def _stroke(cr):
    cr.stroke()


def _dot(cr, color):
    cr.arc(12, 12, 3, 0, 2 * math.pi)
    cr.fill()


def _home(cr, color):
    cr.move_to(4, 12)
    cr.line_to(12, 4)
    cr.line_to(20, 12)
    cr.stroke()
    cr.move_to(6, 11)
    cr.line_to(6, 20)
    cr.line_to(18, 20)
    cr.line_to(18, 11)
    cr.stroke()


def _drive(cr, color):
    _rrect(cr, 3.5, 7, 17, 10, 2)
    cr.stroke()
    cr.arc(8, 12, 1.2, 0, 2 * math.pi)
    cr.fill()
    cr.move_to(12, 12)
    cr.line_to(17, 12)
    cr.stroke()


def _apps(cr, color):
    for gx in (0, 1):
        for gy in (0, 1):
            _rrect(cr, 4 + gx * 9, 4 + gy * 9, 7, 7, 1.6)
    cr.stroke()


def _broom(cr, color):
    cr.move_to(15, 5)
    cr.line_to(9, 13)
    cr.stroke()
    cr.move_to(6, 12)
    cr.line_to(13, 17)
    cr.stroke()
    cr.move_to(6, 12)
    cr.line_to(4, 20)
    cr.line_to(12, 19)
    cr.line_to(13, 17)
    cr.stroke()


def _file(cr, color):
    cr.move_to(7, 3.5)
    cr.line_to(14, 3.5)
    cr.line_to(18, 7.5)
    cr.line_to(18, 20.5)
    cr.line_to(7, 20.5)
    cr.close_path()
    cr.stroke()
    cr.move_to(14, 3.5)
    cr.line_to(14, 8)
    cr.line_to(18, 8)
    cr.stroke()


def _folder(cr, color):
    _rrect(cr, 3.5, 6.5, 17, 12, 2)
    cr.stroke()
    cr.move_to(3.8, 8)
    cr.line_to(9, 8)
    cr.line_to(11, 6)
    cr.stroke()


def _folder_open(cr, color):
    cr.move_to(3.5, 8)
    cr.line_to(9, 8)
    cr.line_to(11, 6)
    cr.line_to(19, 6)
    cr.line_to(19, 9)
    cr.stroke()
    cr.move_to(3.5, 8.5)
    cr.line_to(3.5, 18.5)
    cr.line_to(18, 18.5)
    cr.line_to(21, 10)
    cr.line_to(6.5, 10)
    cr.close_path()
    cr.stroke()


def _trash(cr, color):
    cr.move_to(5, 7)
    cr.line_to(19, 7)
    cr.stroke()
    cr.move_to(9, 7)
    cr.line_to(9.5, 5)
    cr.line_to(14.5, 5)
    cr.line_to(15, 7)
    cr.stroke()
    cr.move_to(6.5, 7)
    cr.line_to(7.5, 20)
    cr.line_to(16.5, 20)
    cr.line_to(17.5, 7)
    cr.stroke()
    for xx in (10, 12, 14):
        cr.move_to(xx, 10)
        cr.line_to(xx, 17)
    cr.stroke()


def _refresh(cr, color):
    cr.arc(12, 12, 7, math.radians(60), math.radians(330))
    cr.stroke()
    cr.move_to(18.5, 7.5)
    cr.line_to(18.5, 11)
    cr.line_to(15, 10.5)
    cr.stroke()


def _gear(cr, color):
    cr.arc(12, 12, 3, 0, 2 * math.pi)
    cr.stroke()
    for i in range(8):
        a = i * math.pi / 4
        cr.move_to(12 + 5 * math.cos(a), 12 + 5 * math.sin(a))
        cr.line_to(12 + 8 * math.cos(a), 12 + 8 * math.sin(a))
    cr.stroke()


def _task(cr, color):
    _rrect(cr, 4, 5, 16, 14, 2)
    cr.stroke()
    cr.move_to(4, 9)
    cr.line_to(20, 9)
    cr.stroke()
    cr.move_to(7, 13)
    cr.line_to(11, 13)
    cr.move_to(7, 16)
    cr.line_to(13, 16)
    cr.stroke()


def _stop(cr, color):
    cr.move_to(7, 7)
    cr.line_to(17, 17)
    cr.move_to(17, 7)
    cr.line_to(7, 17)
    cr.stroke()


def _check(cr, color):
    cr.move_to(5, 12.5)
    cr.line_to(10, 17)
    cr.line_to(19, 6.5)
    cr.stroke()


def _info(cr, color):
    cr.arc(12, 12, 8, 0, 2 * math.pi)
    cr.stroke()
    cr.move_to(12, 11)
    cr.line_to(12, 16.5)
    cr.stroke()
    cr.arc(12, 7.8, 0.4, 0, 2 * math.pi)
    cr.set_line_width(2.2)
    cr.stroke()


def _download(cr, color):
    cr.move_to(12, 4)
    cr.line_to(12, 15)
    cr.stroke()
    cr.move_to(7.5, 10.5)
    cr.line_to(12, 15.5)
    cr.line_to(16.5, 10.5)
    cr.stroke()
    cr.move_to(5, 19)
    cr.line_to(19, 19)
    cr.stroke()


def _clock(cr, color):
    cr.arc(12, 12, 8, 0, 2 * math.pi)
    cr.stroke()
    cr.move_to(12, 7.5)
    cr.line_to(12, 12)
    cr.line_to(15.5, 14)
    cr.stroke()


def _user(cr, color):
    cr.arc(12, 8.5, 3.5, 0, 2 * math.pi)
    cr.stroke()
    cr.move_to(5.5, 19)
    cr.curve_to(6, 14, 18, 14, 18.5, 19)
    cr.stroke()


def _chevron(cr, color):
    cr.move_to(10, 7)
    cr.line_to(15, 12)
    cr.line_to(10, 17)
    cr.stroke()


def _search(cr, color):
    cr.arc(10.5, 10.5, 5.5, 0, 2 * math.pi)
    cr.stroke()
    cr.move_to(14.5, 14.5)
    cr.line_to(19, 19)
    cr.stroke()


def _warn(cr, color):
    cr.move_to(12, 4)
    cr.line_to(21, 19.5)
    cr.line_to(3, 19.5)
    cr.close_path()
    cr.stroke()
    cr.move_to(12, 10)
    cr.line_to(12, 14.5)
    cr.stroke()
    cr.arc(12, 17, 0.4, 0, 2 * math.pi)
    cr.set_line_width(2.2)
    cr.stroke()


def _system(cr, color):
    _rrect(cr, 4, 6, 16, 10, 1.6)
    cr.stroke()
    cr.move_to(8, 20)
    cr.line_to(16, 20)
    cr.move_to(12, 16)
    cr.line_to(12, 20)
    cr.stroke()


def _rrect(cr, x, y, w, h, r):
    cr.new_sub_path()
    cr.arc(x + w - r, y + r, r, math.radians(-90), 0)
    cr.arc(x + w - r, y + h - r, r, 0, math.radians(90))
    cr.arc(x + r, y + h - r, r, math.radians(90), math.radians(180))
    cr.arc(x + r, y + r, r, math.radians(180), math.radians(270))
    cr.close_path()


_ICONS = {
    "home": _home, "drive": _drive, "apps": _apps, "broom": _broom, "file": _file,
    "folder": _folder, "folder_open": _folder_open, "trash": _trash, "refresh": _refresh,
    "gear": _gear, "task": _task, "stop": _stop, "check": _check, "info": _info,
    "download": _download, "clock": _clock, "user": _user, "chevron": _chevron,
    "search": _search, "warn": _warn, "system": _system,
}
