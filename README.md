# ASCII Bloom ðŸŒ¸

Two tools in this folder:

| Folder | What it does |
|---|---|
| `wallpaper/` | A **live wallpaper**: bougainvillea, roses, lilies, tulips, sunflowers and daisies grow, bloom and dissolve as animated ASCII art. Scenes: garden (default: a meadow with hills, sun and clouds), a single plant, or a bouquet. |
| `bougainvillea/` | A **website**: just bougainvillea, at night by default; press `L` for the love theme (blush pink, heart sun, falling hearts). Options like `?mode=bouquet` work in its address. It runs the same code as the wallpaper. It's one self-contained file, so you can send `bougainvillea/index.html` to anyone, open it by double-click, or upload it to any static host such as GitHub Pages or Netlify. It's generated from the wallpaper: after changing the wallpaper, run `python tests/build_site.py`. |
| `video_to_ascii/` | Turns **any video or GIF** (like that lily reel) into coloured ASCII: play it in a terminal, or export a looping html wallpaper. |

---

## 1. Live wallpaper on Windows

The wallpaper is a web page (`wallpaper/index.html`). Windows can't use a web page as a wallpaper by itself, so you need a free app for that.

**Lively Wallpaper (free, open source)**
1. Install **Lively Wallpaper** from the Microsoft Store.
2. Open Lively â†’ **+ Add Wallpaper** â†’ choose `wallpaper/index.html` (or drag the whole `wallpaper` folder in).
3. Click the new wallpaper to apply it.
4. Right-click it â†’ **Customise** to change scene, colours, characters, size, speed and FPS (it reads `LivelyProperties.json`).

Lively pauses the wallpaper when a fullscreen app or game is running, so it won't slow those down.

**Wallpaper Engine (paid, Steam)** also works: Create Wallpaper â†’ choose `index.html`.

## 2. Just open it

Double-click `wallpaper/index.html` to open it in any browser. Press **F11** for fullscreen.

| Key | Action |
|---|---|
| `1` `2` `3` | single plant / bouquet / garden |
| `D` | switch day / night (the sun sets or rises over 9 s); also leaves a picked theme like love, so the look follows the light again |
| `F` | next flower: bougainvillea â†’ rose â†’ lily â†’ tulip â†’ sunflower â†’ daisy â†’ mixed |
| `V` | next variety of that flower (e.g. lily: stargazer, casa blanca, tiger, â€¦) |
| `M` | settings panel (it also appears when the mouse goes to the top-right corner) |
| `T` | colour theme (night colour, day linen, love) |
| `L` | love theme: light blush-pink paper with rose-toned flowers, a beating heart for the sun and falling hearts (press again for auto) |
| `E` | line glyphs ( / \| \ - ) on outlines on/off |
| `+` `-` | character size |
| `R` | grow a new random scene |
| drag / `â†` `â†’` | spin the bouquet |
| `K` | "bloom.compile()" caption |
| `Space` | pause Â· `H` hide help |

You can also set options in the URL:
`index.html?mode=garden&theme=love&font=10&cycle=0`

The sky follows your clock: a sun crosses by day and sets in the evening; at night a crescent moon rises, stars blink and shooting stars streak past. Force it with `?time=day` / `?time=night`, or **Time of day** in Lively's Customise panel.
By default the flowers bloom once and stay. A new scene grows when you reload, press `R`, or day turns to night (or back). `cycle=40` regrows every 40 s instead.

### How it works
1. Each frame, flowers are drawn as normal vector shapes (stems, each flower's own leaves, petals with shading) onto a tiny hidden canvas, **one pixel per character cell** (2Ã—2 supersampled).
2. That canvas goes to the GPU (WebGL2). A shader turns each cell into a character from the ramp ` .:;+*ox%#@`, coloured from the pixel, and adds a soft bloom glow. Without WebGL2 the same steps run in JavaScript, at a larger font.
3. Optionally (`E`), cells on an outline get a line glyph (`/ | \ -`) that follows the direction of the edge.
4. Growth uses easing curves. Petals unfold from a bud through a "wireframe" stage (a nod to the reel), then fill in. Sparkles are simple particles.

Most of the code lives in `drawScene()`, `drawFlower()` and `render()`. Add your own flower by writing another draw function.

---

## 3. Video / GIF â†’ ASCII

```bash
pip install opencv-python numpy

# play in the terminal (Windows Terminal, VS Code terminal, etc.)
python video_to_ascii/video_to_ascii.py lily.mp4

# export a looping wallpaper page from a video
python video_to_ascii/video_to_ascii.py lily.mp4 --html lily_ascii.html --cols 140 --boomerang
```

Example for that reel (it keeps only the flower and skips the laptop intro):
```bash
python video_to_ascii.py reel.mp4 --html lily_ascii.html --crop 0.22,0.36,0.56,0.48 --start 5.5 --cols 110 --boomerang
```

| Option | Meaning |
|---|---|
| `--cols` | width in characters |
| `--crop x,y,w,h` | keep part of the frame (fractions 0â€“1) |
| `--start` / `--end` | seconds to keep |
| `--fps` | output frame rate (default 15) |
| `--black` | darkness counted as empty background (default 0.08) |
| `--chars` | classic, blocks, binary, code, dense |
| `--mono "#00ff88"` | one colour |
| `--boomerang` | play forward then back, for a smooth loop |

You can use the exported html as a Lively wallpaper the same way as above.

## Checking the website
`python tests/build_site.py` rebuilds it, then `python tests/verify_site.py` (needs Chrome and `pip install pillow`) screenshots the website and the main wallpaper with the same settings and checks they match.
