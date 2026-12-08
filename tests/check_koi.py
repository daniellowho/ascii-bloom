"""Koi must keep their length while they swim (a spine spaced by path parameter stretched them in fast parts of
the loop). Renders the koi scene at 300 moments for a few seeds in headless Chrome and checks every body length.
Run:  python tests/check_koi.py"""
import pathlib, re, subprocess, sys, tempfile
sys.path.insert(0, str(pathlib.Path(__file__).resolve().parent))
from verify_site import CHROME, ROOT

PROBE = """<script>
(()=>{ setMode('koi'); let lo=9,hi=0;
  for(let i=0;i<300;i++){ t+=0.73; oc.setTransform(off.width/W,0,0,off.height/H,0,0); drawScene(oc,40,1);
    for(const F of scene.fish){ if(!F.pts) continue; let L=0;
      for(let k=1;k<F.pts.length;k++) L+=Math.hypot(F.pts[k][0]-F.pts[k-1][0],F.pts[k][1]-F.pts[k-1][1]);
      lo=Math.min(lo,L/F.len); hi=Math.max(hi,L/F.len); } }
  document.body.setAttribute('data-len',lo+' '+hi); })();
</script>"""

src = (ROOT / "wallpaper" / "index.html").read_text(encoding="utf-8")
i = src.rindex("</body>")
page = pathlib.Path(tempfile.mkdtemp()) / "koi.html"
page.write_text(src[:i] + PROBE + src[i:], encoding="utf-8")
for seed in (1, 2, 7):
    out = subprocess.run([CHROME, "--headless=new", "--window-size=1920,1080", "--dump-dom", page.as_uri() + f"?seed={seed}&hud=0"],
                         capture_output=True, timeout=300).stdout
    lo, hi = map(float, re.search(rb'data-len="([^"]*)"', out).group(1).split())
    assert 0.85 < lo and hi < 1.15, f"seed {seed}: koi length varies {lo:.2f}..{hi:.2f} of intended"
    print(f"ok  seed {seed}: body length {lo:.2f}..{hi:.2f} of intended (swimming flex only)")
