"""Entry point. `--shot DIR` runs the headless self-test (renders every screen to PNG);
otherwise the SDL window opens."""
import os
import sys

sys.setrecursionlimit(20000)


def main(argv=None):
    argv = list(sys.argv[1:] if argv is None else argv)

    if "--version" in argv:
        from .updater import APP_VERSION
        print("SpaceSweep for Linux", APP_VERSION)
        return 0

    shot_dir = None
    if "--shot" in argv:
        i = argv.index("--shot")
        if i + 1 < len(argv):
            shot_dir = argv[i + 1]

    if shot_dir:
        from .ui import Screen
        from .controller import Controller
        os.makedirs(shot_dir, exist_ok=True)
        screen = Screen(scale=1.0)
        ctl = Controller(screen, shot_dir=shot_dir)
        try:
            ctl.run_selftest()
            return 0
        except Exception:
            import traceback
            ctl.log("FATAL:\n" + traceback.format_exc())
            ctl.finish(False)
            return 3

    from .host_sdl import run
    return run()


if __name__ == "__main__":
    sys.exit(main())
