"""Check that bougainvillea/ (the website) renders the same as the main wallpaper with the same settings.

Run:  python tests/verify_site.py   (after python tests/build_site.py)
Needs Google Chrome and Pillow (pip install pillow). It takes about two minutes: each case is two headless screenshots.

For each scene (garden, bouquet, single) and each theme the site allows (night by default, love), it compares
  main:  wallpaper/index.html?flower=bougainvillea&...   vs   site:  bougainvillea/index.html?...
Stars and the 3% glyph flicker are random, so two runs of the same page differ a little. The noise floor is measured
first (main vs main), and the site must stay within it. It also checks that the site ignores ?flower= and other
themes (the lock), that no frame is blank, and that no page logged a JavaScript error.
"""
import pathlib, shutil, subprocess, sys, tempfile
from PIL import Image, ImageChops, ImageStat

ROOT = pathlib.Path(__file__).resolve().parent.parent
CHROME = next((p for p in [r"C:\Program Files\Google\Chrome\Application\chrome.exe",
                           r"C:\Program Files (x86)\Google\Chrome\Application\chrome.exe",
                           "/usr/bin/google-chrome", "/Applications/Google Chrome.app/Contents/MacOS/Google Chrome"]
              if pathlib.Path(p).exists()), None)
TMP = pathlib.Path(tempfile.mkdtemp())
COMMON = "seed=7&at=16&sparkles=0&hud=0&freeze=1"   # fixed scene 16 s in, frozen clock (hearts, clouds), no sparkles


def shot(rel, query, name):
    out = TMP / f"{name}.png"
    url = pathlib.Path(ROOT / rel).as_uri() + "?" + query   # rel may be absolute (ROOT / abs = abs)
    r = subprocess.run([CHROME, "--headless=new", "--use-angle=swiftshader", "--enable-unsafe-swiftshader",
                        "--hide-scrollbars", "--window-size=1280,720", "--virtual-time-budget=3000",
                        "--enable-logging=stderr", "--v=0", f"--screenshot={out}", url],
                       capture_output=True, text=True, timeout=120)
    errors = [l for l in r.stderr.splitlines() if "CONSOLE" in l and ("Uncaught" in l or "Error" in l)]
    return Image.open(out).convert("RGB"), errors


def diff(a, b):   # mean absolute difference per channel, 0-255
    return sum(ImageStat.Stat(ImageChops.difference(a, b)).mean) / 3


def main():
    if not CHROME:
        sys.exit("Chrome not found")
    fails, errors = [], []
    sys.path.insert(0, str(ROOT / "tests")); import build_site
    if (ROOT / "bougainvillea" / "index.html").read_text(encoding="utf-8") != build_site.build():
        sys.exit("FAILED: bougainvillea/index.html is out of date; run python tests/build_site.py")
    print("ok   bougainvillea/index.html is up to date with the wallpaper")
    cases = [(m, th) for m in ("garden", "bouquet", "lily") for th in ("night", "love")]
    for mode, th in cases:
        main_q = f"{COMMON}&mode={mode}&flower=bougainvillea&time=night&theme={'love' if th == 'love' else 'color'}"
        site_q = f"{COMMON}&mode={mode}" + ("&theme=love" if th == "love" else "")
        a, e1 = shot("wallpaper/index.html", main_q, f"{mode}-{th}-main1")
        b, e2 = shot("wallpaper/index.html", main_q, f"{mode}-{th}-main2")
        s, e3 = shot("bougainvillea/index.html", site_q, f"{mode}-{th}-site")
        errors += e1 + e2 + e3
        noise, d = diff(a, b), diff(a, s)
        blank = ImageStat.Stat(s.convert("L")).stddev[0] < 8
        ok = d <= noise * 1.5 + 0.5 and not blank
        print(f"{'ok  ' if ok else 'FAIL'} {mode:8} {th:5}  site vs main {d:5.2f}   noise {noise:5.2f}{'   BLANK' if blank else ''}")
        if not ok:
            fails.append(f"{mode}/{th}")
    # the lock: asking the site for a rose in the matrix theme must still give night bougainvillea
    ref, _ = shot("wallpaper/index.html", f"{COMMON}&mode=garden&flower=bougainvillea&time=night&theme=color", "lock-main")
    lk, e4 = shot("bougainvillea/index.html", f"{COMMON}&mode=garden&flower=rose&theme=matrix", "lock-site")
    errors += e4
    ref2, _ = shot("wallpaper/index.html", f"{COMMON}&mode=garden&flower=bougainvillea&time=night&theme=color", "lock-main2")
    d, noise = diff(ref, lk), diff(ref, ref2)
    ok = d <= noise * 1.5 + 0.5
    print(f"{'ok  ' if ok else 'FAIL'} lock: ?flower=rose&theme=matrix ignored   site vs main {d:5.2f}   noise {noise:5.2f}")
    if not ok:
        fails.append("lock")
    # standalone: the file alone in an empty folder (as when it's sent to someone) must render the same
    lone = TMP / "lone" / "bougainvillea.html"; lone.parent.mkdir(); shutil.copy(ROOT / "bougainvillea" / "index.html", lone)
    sa, e5 = shot(lone, f"{COMMON}&mode=garden", "standalone")
    errors += e5
    d = diff(ref, sa)
    ok = d <= noise * 1.5 + 0.5
    print(f"{'ok  ' if ok else 'FAIL'} standalone copy (no other files)   vs main {d:5.2f}   noise {noise:5.2f}")
    if not ok:
        fails.append("standalone")
    for e in errors:
        print("JS error:", e)
    print(f"\nscreenshots: {TMP}")
    if fails or errors:
        sys.exit(f"FAILED: {', '.join(fails) or 'JS errors'}")
    print("PASS: the website matches the main wallpaper")


if __name__ == "__main__":
    main()
