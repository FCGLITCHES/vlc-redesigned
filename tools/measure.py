"""Plays a file in the Windows player and says what someone in front of it would get.

  python tools/measure.py VlcRedesign.exe film.mkv [--card none] [--threads 2] [--seconds 10] [--script "setvideo sharpen=1"]

Prints how many different pictures a second were in the window (read from the window itself, not from the player's own
counters), the longest gaps between them, and how many processor cores the player used. It is muted and keeps its
settings in a temporary folder, so your own are left alone. When the graphics card draws, Windows doesn't let another
program read the window, and only the processor cores are measured. Use a film in which every picture differs everywhere:

  ffmpeg -f lavfi -i testsrc2=s=1920x1080:r=60,hue=h=n*7 -t 30 -c:v libx264 -pix_fmt yuv420p film.mkv
"""
import argparse, ctypes as c, json, os, subprocess, tempfile, time, winreg
from ctypes import wintypes as w

a = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
a.add_argument("player"); a.add_argument("film")
a.add_argument("--card", choices=["card", "none"], help="behave as with or without a graphics card, whatever the computer has")
a.add_argument("--threads", type=int, help="only let it use this many processor threads")
a.add_argument("--seconds", type=float, default=10)
a.add_argument("--settle", type=float, default=7, help="seconds of playing before measuring: the decoder first fills its buffer")
a.add_argument("--script", default="", help="script commands once it plays, with ; between them (see MainWindow.Test.cs)")
o = a.parse_args()

user, gdi, kernel = c.WinDLL("user32"), c.WinDLL("gdi32"), c.WinDLL("kernel32")
user.SetProcessDpiAwarenessContext(c.c_void_p(-4)); c.windll.winmm.timeBeginPeriod(1)
user.GetDC.restype = gdi.CreateCompatibleDC.restype = w.HDC; gdi.CreateDIBSection.restype = w.HBITMAP
user.GetDC.argtypes = [w.HWND]; gdi.CreateCompatibleDC.argtypes = [w.HDC]; gdi.SelectObject.argtypes = [w.HDC, w.HGDIOBJ]
gdi.CreateDIBSection.argtypes = [w.HDC, c.c_void_p, w.UINT, c.c_void_p, w.HANDLE, w.DWORD]
gdi.BitBlt.argtypes = [w.HDC] + [c.c_int] * 4 + [w.HDC, c.c_int, c.c_int, w.DWORD]
CALLBACK = c.WINFUNCTYPE(c.c_int, w.HWND, w.LPARAM)

def size(h):
    r = w.RECT(); user.GetClientRect(h, c.byref(r)); return r.right, r.bottom

def video_window(pid):
    """The window libVLC draws into if there is one, otherwise the player's own, and which of the two it is."""
    tops, videos = [], []
    def top(h, _):
        owner = w.DWORD(); user.GetWindowThreadProcessId(h, c.byref(owner))
        if owner.value == pid and user.IsWindowVisible(h) and not user.GetWindowLongW(h, -20) & 0x80000: tops.append(h)
        return 1
    def child(h, _):
        name = c.create_unicode_buffer(64); user.GetClassNameW(h, name, 64)
        if name.value == "VlcRedesignNativeVideo" and user.IsWindowVisible(h): videos.append(h)
        return 1
    user.EnumWindows(CALLBACK(top), 0)
    if not tops: raise SystemExit("The player has no window.")
    main = max(tops, key=lambda h: size(h)[0] * size(h)[1]); user.EnumChildWindows(main, CALLBACK(child), 0)
    return (videos[0], "libVLC's window") if videos else (main, "the player's window")

def cycles(process):
    n = c.c_uint64(); kernel.QueryProcessCycleTime(c.c_void_p(int(process._handle)), c.byref(n)); return n.value

with tempfile.TemporaryDirectory(ignore_cleanup_errors=True) as folder:
    settings = os.path.join(folder, "settings"); os.mkdir(settings)
    with open(os.path.join(settings, "settings.json"), "w") as f:
        json.dump({"FirstRun": False, "Muted": True, "Volume": 0, "Loop": True, "TelemetryShown": True, "Telemetry": False}, f)
    lines = ["open " + os.path.abspath(o.film), "waitplaying 30000", *filter(None, map(str.strip, o.script.split(";"))),
             "mark it plays", f"wait {int((o.settle + o.seconds + 1.5) * 1000)}", "quit"]
    with open(os.path.join(folder, "script.txt"), "w", encoding="utf-8") as f: f.write("\n".join(lines))
    env = dict(os.environ, VLC_REDESIGN_SETTINGS_DIR=settings, VLC_REDESIGN_INSTANCE="measure", VLC_REDESIGN_TRACE=folder,
               VLC_REDESIGN_SCRIPT=os.path.join(folder, "script.txt"))
    if o.card: env["VLC_REDESIGN_GPU"] = o.card
    player = subprocess.Popen([os.path.abspath(o.player)], env=env, cwd=folder)
    try:
        if o.threads: kernel.SetProcessAffinityMask(c.c_void_p(int(player._handle)), c.c_size_t((1 << o.threads) - 1))
        def plays():
            notes = [os.path.join(folder, n) for n in os.listdir(folder) if n.endswith(".log")]
            return any("it plays" in open(n, encoding="utf-8", errors="replace").read() for n in notes)
        limit = time.time() + 45
        while not plays():
            if player.poll() is not None: raise SystemExit("The player closed by itself.")
            if time.time() > limit: raise SystemExit("The film did not start.")
            time.sleep(0.1)
        time.sleep(o.settle)
        window, kind = video_window(player.pid); width, height = size(window)
        source, memory, pixels, rows = user.GetDC(window), gdi.CreateCompatibleDC(None), c.c_void_p(), 8
        header = (c.c_uint32 * 11)(40, width, -rows & 0xFFFFFFFF, 1 | 32 << 16)
        gdi.SelectObject(memory, gdi.CreateDIBSection(memory, header, 0, c.byref(pixels), None, 0))
        seen, last, looks, start, before = [], None, 0, time.perf_counter(), cycles(player)
        while (now := time.perf_counter()) < start + o.seconds:
            gdi.BitBlt(memory, 0, 0, width, rows, source, 0, height * 3 // 5, 0xCC0020)
            picture = c.string_at(pixels, width * rows * 4); looks += 1
            if picture != last: seen.append(now); last = picture
            time.sleep(0.002)
        took = time.perf_counter() - start; used = cycles(player) - before
        with winreg.OpenKey(winreg.HKEY_LOCAL_MACHINE, r"HARDWARE\DESCRIPTION\System\CentralProcessor\0") as key:
            hertz = winreg.QueryValueEx(key, "~MHz")[0] * 1e6
        if len(seen) > 2:
            gaps = sorted(y - x for x, y in zip(seen, seen[1:]))
            print(f"{len(gaps) / (seen[-1] - seen[0]):.1f} pictures a second in {kind} ({width} x {height}, looked {looks / took:.0f} times a second)")
            print(f"gaps: {gaps[len(gaps) // 2] * 1000:.0f} ms usually, {gaps[int(len(gaps) * .99)] * 1000:.0f} ms at the 99th percentile, {gaps[-1] * 1000:.0f} ms at most")
        else: print(f"{kind} can't be read: the graphics card draws it, or the film stands still")
        print(f"{used / hertz / took:.2f} processor cores")
        player.wait(20)
    finally:
        if player.poll() is None: player.kill(); player.wait()
