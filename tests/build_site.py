"""Build bougainvillea/index.html: a single self-contained copy of wallpaper/index.html, locked to the site mode.

Run after changing the wallpaper:  python tests/build_site.py
The result needs no other files, so it can be sent to someone or opened by double-click anywhere.
tests/verify_site.py fails if the built file is out of date.
"""
import pathlib

ROOT = pathlib.Path(__file__).resolve().parent.parent
SRC, OUT = ROOT / "wallpaper" / "index.html", ROOT / "bougainvillea" / "index.html"


def build():
    s = SRC.read_text(encoding="utf-8")
    for a, b in [("const SITE=Q.get('site')==='1';", "const SITE=true;   // built by tests/build_site.py: always the site"),
                 ("<title>ASCII Bloom</title>", "<title>Bougainvillea · ASCII Bloom</title>")]:
        assert s.count(a) == 1, f"build_site.py: can't find {a!r} in wallpaper/index.html"
        s = s.replace(a, b)
    s = s.replace("<html", "<!-- GENERATED from wallpaper/index.html by tests/build_site.py: don't edit; change the wallpaper and rebuild -->\n<html", 1)
    return s


if __name__ == "__main__":
    OUT.write_text(build(), encoding="utf-8")
    print(f"wrote {OUT} ({OUT.stat().st_size // 1024} KB)")
