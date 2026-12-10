"""Builds the Microsoft Store package: bin/store/AsciiBloom/ (loose files, for a local test install) and bin/AsciiBloom.msix (to upload).
Run after `dotnet publish -c Release -o bin\\out`:  python store/make_store.py   (from desktop/; needs Pillow and the Windows SDK)
Unsigned on purpose: the Store signs it. Local test: Developer Mode on, then
  Add-AppxPackage -Register bin\\store\\AsciiBloom\\AppxManifest.xml"""
import glob, os, shutil, subprocess, sys

HERE = os.path.dirname(os.path.abspath(__file__))
DESK = os.path.dirname(HERE)
sys.path.insert(0, DESK)
from make_icon import ascii_icon, solid_icon  # same artwork as icon.ico

stage = os.path.join(DESK, 'bin', 'store', 'AsciiBloom')
shutil.rmtree(stage, ignore_errors=True)
os.makedirs(os.path.join(stage, 'Assets'))
shutil.copy(os.path.join(DESK, 'bin', 'out', 'AsciiBloom.exe'), stage)
shutil.copy(os.path.join(HERE, 'AppxManifest.xml'), stage)
for name, img in (('Square150x150Logo', ascii_icon(150, 18)), ('Square44x44Logo', solid_icon(44)), ('StoreLogo', solid_icon(50))):
    img.save(os.path.join(stage, 'Assets', name + '.png'))

makeappx = sorted(glob.glob(r'C:\Program Files (x86)\Windows Kits\10\bin\10.*\x64\makeappx.exe'))[-1]
out = os.path.join(DESK, 'bin', 'AsciiBloom.msix')
subprocess.run([makeappx, 'pack', '/o', '/d', stage, '/p', out], check=True, stdout=subprocess.DEVNULL)
print('wrote', out, f'{os.path.getsize(out) / 1e6:.0f} MB')
