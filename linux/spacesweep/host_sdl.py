"""Live window host built on SDL2. The whole UI is one Cairo surface uploaded to an
SDL texture each frame; SDL only provides the window and input events."""
import ctypes
import time

import sdl2

try:
    import cairocffi as cairo
except Exception:  # pragma: no cover
    import cairo

from .ui import Screen
from .controller import Controller

KEYMAP = {
    sdl2.SDLK_DOWN: "Down", sdl2.SDLK_UP: "Up", sdl2.SDLK_LEFT: "Left", sdl2.SDLK_RIGHT: "Right",
    sdl2.SDLK_RETURN: "Return", sdl2.SDLK_RETURN2: "Return", sdl2.SDLK_KP_ENTER: "Return",
    sdl2.SDLK_ESCAPE: "Escape", sdl2.SDLK_BACKSPACE: "Backspace", sdl2.SDLK_DELETE: "Delete",
    sdl2.SDLK_PAGEUP: "Page_Up", sdl2.SDLK_PAGEDOWN: "Page_Down",
    sdl2.SDLK_HOME: "Home", sdl2.SDLK_END: "End",
}


class _Surface:
    def __init__(self, w, h):
        self.w, self.h = w, h
        self.stride = cairo.ImageSurface.format_stride_for_width(cairo.FORMAT_ARGB32, w)
        self.buf = (ctypes.c_ubyte * (self.stride * h))()
        self.surface = cairo.ImageSurface.create_for_data(self.buf, cairo.FORMAT_ARGB32, w, h, self.stride)
        self.cr = cairo.Context(self.surface)
        self.ptr = ctypes.cast(self.buf, ctypes.c_void_p)


def run():
    if sdl2.SDL_Init(sdl2.SDL_INIT_VIDEO) != 0:
        print("SDL init failed:", sdl2.SDL_GetError().decode(errors="ignore"))
        return 1
    W, H = 1280, 840
    win = sdl2.SDL_CreateWindow(b"SpaceSweep",
                                sdl2.SDL_WINDOWPOS_CENTERED, sdl2.SDL_WINDOWPOS_CENTERED,
                                W, H, sdl2.SDL_WINDOW_RESIZABLE | sdl2.SDL_WINDOW_ALLOW_HIGHDPI)
    sdl2.SDL_SetWindowMinimumSize(win, 940, 580)
    ren = sdl2.SDL_CreateRenderer(win, -1, sdl2.SDL_RENDERER_ACCELERATED | sdl2.SDL_RENDERER_PRESENTVSYNC)
    if not ren:
        ren = sdl2.SDL_CreateRenderer(win, -1, 0)

    screen = Screen(scale=1.0)
    ctl = Controller(screen)
    ctl.start()

    surf = _Surface(W, H)
    tex = sdl2.SDL_CreateTexture(ren, sdl2.SDL_PIXELFORMAT_ARGB8888,
                                 sdl2.SDL_TEXTUREACCESS_STREAMING, W, H)
    sdl2.SDL_StartTextInput()

    last_click = (0.0, -1, -1)
    event = sdl2.SDL_Event()
    running = True
    while running:
        while sdl2.SDL_PollEvent(ctypes.byref(event)) != 0:
            t = event.type
            if t == sdl2.SDL_QUIT:
                running = False
            elif t == sdl2.SDL_WINDOWEVENT and event.window.event == sdl2.SDL_WINDOWEVENT_SIZE_CHANGED:
                W, H = event.window.data1, event.window.data2
                surf = _Surface(max(1, W), max(1, H))
                sdl2.SDL_DestroyTexture(tex)
                tex = sdl2.SDL_CreateTexture(ren, sdl2.SDL_PIXELFORMAT_ARGB8888,
                                             sdl2.SDL_TEXTUREACCESS_STREAMING, max(1, W), max(1, H))
                screen.needs_redraw = True
            elif t == sdl2.SDL_MOUSEMOTION:
                screen.mouse_move(event.motion.x, event.motion.y)
            elif t == sdl2.SDL_MOUSEBUTTONDOWN:
                b = event.button.button
                x, y = event.button.x, event.button.y
                if b == sdl2.SDL_BUTTON_X1:
                    if not screen.busy:
                        screen.back()
                elif b == sdl2.SDL_BUTTON_LEFT:
                    now = time.time()
                    if now - last_click[0] < 0.4 and abs(x - last_click[1]) < 5 and abs(y - last_click[2]) < 5:
                        screen.double_click(x, y)
                    else:
                        screen.mouse_down(x, y, 1)
                    last_click = (now, x, y)
            elif t == sdl2.SDL_MOUSEWHEEL:
                screen.wheel(event.wheel.y)
            elif t == sdl2.SDL_KEYDOWN:
                name = KEYMAP.get(event.key.keysym.sym)
                if name:
                    screen.key(name)
            elif t == sdl2.SDL_TEXTINPUT:
                try:
                    ch = bytes(event.text.text).split(b"\x00")[0].decode("utf-8")
                except Exception:
                    ch = ""
                if ch:
                    screen.key("", char=ch)
            elif t == sdl2.SDL_WINDOWEVENT and event.window.event in (
                    sdl2.SDL_WINDOWEVENT_FOCUS_GAINED, sdl2.SDL_WINDOWEVENT_FOCUS_LOST):
                screen.focused = event.window.event == sdl2.SDL_WINDOWEVENT_FOCUS_GAINED
                screen.needs_redraw = True

        screen.animate()
        if screen.needs_redraw:
            screen.draw(surf.cr, surf.w, surf.h)
            surf.surface.flush()
            sdl2.SDL_UpdateTexture(tex, None, surf.ptr, surf.stride)
            sdl2.SDL_RenderClear(ren)
            sdl2.SDL_RenderCopy(ren, tex, None, None)
            sdl2.SDL_RenderPresent(ren)
        else:
            sdl2.SDL_Delay(16)

    sdl2.SDL_DestroyTexture(tex)
    sdl2.SDL_DestroyRenderer(ren)
    sdl2.SDL_DestroyWindow(win)
    sdl2.SDL_Quit()
    return 0
