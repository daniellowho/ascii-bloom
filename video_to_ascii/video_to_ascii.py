#!/usr/bin/env python3
"""
video_to_ascii.py — turn any video or GIF into coloured ASCII art.

  Play it in your terminal:
      python video_to_ascii.py flower.mp4

  Export a looping ASCII wallpaper (open in a browser / Lively Wallpaper):
      python video_to_ascii.py flower.mp4 --html flower_ascii.html

Useful options:
  --cols 160            width in characters (default: fits the terminal / 160 for html)
  --crop 0.2,0.3,0.6,0.5  keep only part of the frame (x,y,w,h as fractions 0-1)
  --start 5 --end 14    seconds to keep
  --fps 15              output frame rate
  --black 0.12          treat pixels darker than this as empty background (0-1)
  --chars classic|blocks|binary|dense|code
  --mono "#00ff88"      one colour instead of the video's colours
  --boomerang           play forward then backward (smooth loop)
Needs:  pip install opencv-python numpy
"""
import argparse
import json
import os
import shutil
import sys
import time

try:
    import cv2
    import numpy as np
except ImportError:
    sys.exit("Missing packages. Run:  pip install opencv-python numpy")

CHARSETS = {
    "classic": " .:-=+*o#%@",
    "blocks":  " .░▒▓█",
    "binary":  " .01",
    "code":    " .:;=+*/{}<>#@",
    "dense":   " .'`^\",:;Il!i><~+_-?][}{1)(|\\/tfjrxnuvczXYUJCLQ0OZmwqpdbkhao*#MW&8%B@$",
}
# 64 symbols to store a colour index per character in the html export
ALPHABET = "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789+/"
CHAR_ASPECT = 0.5   # a terminal character is about twice as tall as wide


def parse_args():
    ap = argparse.ArgumentParser(description="Video / GIF -> coloured ASCII animation")
    ap.add_argument("input")
    ap.add_argument("--html", metavar="OUT.html", help="export a self-contained looping html page")
    ap.add_argument("--cols", type=int, default=0)
    ap.add_argument("--fps", type=float, default=15)
    ap.add_argument("--start", type=float, default=0)
    ap.add_argument("--end", type=float, default=0)
    ap.add_argument("--crop", default="")
    ap.add_argument("--black", type=float, default=0.08)
    ap.add_argument("--gamma", type=float, default=0.85)
    ap.add_argument("--chars", default="classic", choices=CHARSETS)
    ap.add_argument("--mono", default="", help='single colour, e.g. "#00ff88"')
    ap.add_argument("--boomerang", action="store_true")
    ap.add_argument("--once", action="store_true", help="terminal: play once instead of looping")
    return ap.parse_args()


def read_frames(path, fps, start, end, crop):
    cap = cv2.VideoCapture(path)
    if not cap.isOpened():
        sys.exit(f"Could not open {path}")
    src_fps = cap.get(cv2.CAP_PROP_FPS) or 30
    i, next_t = 0, start
    while True:
        ok, frame = cap.read()
        if not ok:
            break
        t = i / src_fps
        i += 1
        if t + 1e-6 < next_t:
            continue
        if end and t > end:
            break
        next_t += 1 / fps
        if crop:
            h, w = frame.shape[:2]
            x, y, cw, ch = crop
            frame = frame[int(y * h):int((y + ch) * h), int(x * w):int((x + cw) * w)]
        yield frame
    cap.release()


def to_ascii(frame, cols, black, gamma, nramp):
    """Return (ramp index grid, rgb grid) for one frame."""
    h, w = frame.shape[:2]
    rows = max(1, int(round(cols * h / w * CHAR_ASPECT)))
    small = cv2.resize(frame, (cols, rows), interpolation=cv2.INTER_AREA)
    rgb = small[..., ::-1].astype(np.float32)
    mx = rgb.max(axis=2)
    lum = rgb @ np.array([0.299, 0.587, 0.114], dtype=np.float32)
    l = (0.55 * mx + 0.45 * lum) / 255.0
    l = np.clip((l - black) / max(1e-3, 1 - black), 0, 1) ** gamma
    idx = np.rint(l * (nramp - 1)).astype(np.int32)
    idx[(l > 0) & (idx == 0)] = 1
    return idx, rgb


def shade(rgb, idx, nramp, mono):
    """Colour for each character: hue from the video, brightness from the glyph."""
    l = idx / max(1, nramp - 1)
    v = 60 + 195 * l
    if mono:
        base = np.array(mono, dtype=np.float32) / 255.0
        out = base[None, None, :] * v[..., None]
    else:
        m = np.maximum(rgb.max(axis=2), 1)[..., None]
        out = rgb / m * v[..., None]
    return np.clip(out, 0, 255).astype(np.uint8)


def hex_to_rgb(s):
    s = s.lstrip("#")
    return tuple(int(s[i:i + 2], 16) for i in (0, 2, 4))


# ------------------------------------------------------------------ terminal
def play_terminal(frames, fps, once):
    if os.name == "nt":
        os.system("")  # turns on ANSI colours in the Windows console
    out = sys.stdout
    out.write("\x1b[?25l\x1b[2J")
    try:
        while True:
            for text in frames:
                t0 = time.perf_counter()
                out.write("\x1b[H" + text)
                out.flush()
                time.sleep(max(0, 1 / fps - (time.perf_counter() - t0)))
            if once:
                break
    except KeyboardInterrupt:
        pass
    finally:
        out.write("\x1b[0m\x1b[?25h\n")


def render_ansi(idx, col, ramp):
    lines = []
    for y in range(idx.shape[0]):
        parts, last = [], None
        for x in range(idx.shape[1]):
            k = idx[y, x]
            if k == 0:
                parts.append(" ")
                continue
            c = tuple(col[y, x])
            if c != last:
                parts.append(f"\x1b[38;2;{c[0]};{c[1]};{c[2]}m")
                last = c
            parts.append(ramp[k])
        lines.append("".join(parts) + "\x1b[0m")
    return "\n".join(lines)


# ---------------------------------------------------------------------- html
PLAYER = r"""<!DOCTYPE html>
<html lang="en"><head><meta charset="utf-8">
<meta name="viewport" content="width=device-width,initial-scale=1">
<title>ASCII animation</title>
<style>html,body{margin:0;height:100%;background:#000;overflow:hidden}canvas{display:block;width:100vw;height:100vh}</style>
</head><body><canvas id="c"></canvas>
<script>
const DATA=__DATA__;
const A="ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789+/";
const cv=document.getElementById('c'),ctx=cv.getContext('2d',{alpha:false});
const ramp=DATA.ramp, rl=ramp.length-1, mono=DATA.mono;
let fs,cw,ch,ox,oy;
function fit(){
  const d=Math.min(2,devicePixelRatio||1);
  cv.width=innerWidth*d; cv.height=innerHeight*d;
  // biggest font that fits the whole grid on screen
  fs=Math.floor(Math.min(cv.width/(DATA.cols*0.6),cv.height/(DATA.rows*1.1)));
  ctx.font=fs+'px Consolas,Menlo,"DejaVu Sans Mono",monospace'; ctx.textBaseline='top';
  cw=ctx.measureText('M').width; ch=fs*1.1;
  ox=(cv.width-cw*DATA.cols)/2; oy=(cv.height-ch*DATA.rows)/2;
}
const cache={};
function style(ci,k){
  const key=ci*64+k; if(cache[key]) return cache[key];
  const v=60+195*k/rl; let r,g,b;
  if(mono){[r,g,b]=mono.map(x=>x/255*v);}
  else{ r=Math.floor(ci/16)/3*v; g=(Math.floor(ci/4)%4)/3*v; b=(ci%4)/3*v; }
  return cache[key]=`rgb(${r|0},${g|0},${b|0})`;
}
let f=0,last=0;
function draw(now){
  requestAnimationFrame(draw);
  if(now-last<1000/DATA.fps) return; last=now;
  const [chars,cols]=DATA.frames[f]; f=(f+1)%DATA.frames.length;
  ctx.fillStyle='#000'; ctx.fillRect(0,0,cv.width,cv.height);
  let prev='';
  for(let y=0,i=0;y<DATA.rows;y++) for(let x=0;x<DATA.cols;x++,i++){
    const k=ramp.indexOf(chars[i]); if(k<=0) continue;
    const s=style(A.indexOf(cols[i]),k); if(s!==prev){ctx.fillStyle=s;prev=s;}
    ctx.fillText(chars[i],ox+x*cw,oy+y*ch);
  }
}
addEventListener('resize',fit); fit(); requestAnimationFrame(draw);
</script></body></html>
"""


def colour_index(rgb):
    """Quantise the colour's hue (not brightness) to 4x4x4 = 64 levels."""
    m = np.maximum(rgb.max(axis=2), 1)[..., None]
    q = np.clip(np.rint(rgb / m * 3), 0, 3).astype(np.int32)
    return q[..., 0] * 16 + q[..., 1] * 4 + q[..., 2]


def main():
    a = parse_args()
    ramp = CHARSETS[a.chars]
    crop = tuple(float(v) for v in a.crop.split(",")) if a.crop else None
    mono = hex_to_rgb(a.mono) if a.mono else None

    cols = a.cols
    if not cols:
        if a.html:
            cols = 160
        else:
            ts = shutil.get_terminal_size((120, 40))
            cols = ts.columns - 1

    raw = list(read_frames(a.input, a.fps, a.start, a.end, crop))
    if not raw:
        sys.exit("No frames read — check --start/--end/--crop.")

    if not a.html and not a.cols:          # make sure it also fits the terminal height
        ts = shutil.get_terminal_size((120, 40))
        h, w = raw[0].shape[:2]
        max_cols = int((ts.lines - 1) / (h / w * CHAR_ASPECT))
        cols = max(10, min(cols, max_cols))

    print(f"Converting {len(raw)} frames at {cols} columns…", file=sys.stderr)
    grids = [to_ascii(fr, cols, a.black, a.gamma, len(ramp)) for fr in raw]
    if a.boomerang:
        grids = grids + grids[-2:0:-1]

    if a.html:
        frames = []
        for idx, rgb in grids:
            chars = "".join(ramp[k] for k in idx.ravel())
            cidx = colour_index(rgb).ravel()
            frames.append([chars, "".join(ALPHABET[c] for c in cidx)])
        data = {"cols": int(grids[0][0].shape[1]), "rows": int(grids[0][0].shape[0]),
                "fps": a.fps, "ramp": ramp, "mono": list(mono) if mono else None, "frames": frames}
        html = PLAYER.replace("__DATA__", json.dumps(data, ensure_ascii=False, separators=(",", ":")))
        with open(a.html, "w", encoding="utf-8") as fh:
            fh.write(html)
        mb = os.path.getsize(a.html) / 1e6
        print(f"Saved {a.html}  ({len(frames)} frames, {mb:.1f} MB)", file=sys.stderr)
        return

    texts = [render_ansi(idx, shade(rgb, idx, len(ramp), mono), ramp) for idx, rgb in grids]
    play_terminal(texts, a.fps, a.once)


if __name__ == "__main__":
    main()
