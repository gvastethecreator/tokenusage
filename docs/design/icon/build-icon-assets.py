"""Regenerates every TokenUsage app-icon asset from the SVG masters in this folder.

Usage (from the repository root):
    python docs/design/icon/build-icon-assets.py [--out src/TokenUsage.App/Assets]

Needs Python with Pillow and Node.js. The resvg renderer (@resvg/resvg-js) is
installed on first use into the ignored .local/icon-tools folder.

Masters (each as -light for light surfaces and -dark with the cream rim for dark ones):
    glyph-16/20/24   small glyph, drawn on the pixel grid for that exact size
    mark-30/32       mascot, drawn on the pixel grid for that exact size
    mark             full mascot on a 256 grid, used for 36 px and up
A size is always rendered from its own master and never shrunk from a larger frame.

Outputs:
    AppIcon.ico (dark taskbar) and AppIconLight.ico (light taskbar): 16,20,24,32,40,48,64,256
    AppIconDark.png / AppIconLight.png: 512 px in-app logo
    Square44x44Logo.targetsize-N[_altform-unplated|_altform-lightunplated].png
    Square44x44Logo, Square150x150Logo, Wide310x150Logo, StoreLogo, LockScreenLogo,
    SplashScreen: .scale-100/125/150/200/400.png
Stale files with those tile names are removed, so the folder holds exactly this set.
"""
import argparse
import json
import os
import shutil
import subprocess
import tempfile

from PIL import Image

HERE = os.path.dirname(os.path.abspath(__file__))
ROOT = os.path.abspath(os.path.join(HERE, '..', '..', '..'))
TOOLS = os.path.join(ROOT, '.local', 'icon-tools')
RESVG = '@resvg/resvg-js@2.6.2'

ICO_SIZES = [16, 20, 24, 32, 40, 48, 64, 256]
TARGET_SIZES = [16, 20, 24, 30, 32, 36, 40, 48, 60, 64, 72, 80, 96, 256]
SCALES = [100, 125, 150, 200, 400]
# Tile name: (width, height at scale-100, mark size as a fraction of the height)
TILES = {
    'Square44x44Logo': (44, 44, 1.0),
    'Square150x150Logo': (150, 150, 0.66),
    'Wide310x150Logo': (310, 150, 0.66),
    'StoreLogo': (50, 50, 1.0),
    'LockScreenLogo': (24, 24, 1.0),
    'SplashScreen': (620, 300, 0.5),
}


def master(size, variant):
    if size in (16, 20, 24):
        name = f'glyph-{size}-{variant}.svg'
    elif size in (30, 32):
        name = f'mark-{size}-{variant}.svg'
    else:
        name = f'mark-{variant}.svg'
    return os.path.join(HERE, name)


def renderer_dir():
    modules = os.path.join(TOOLS, 'node_modules')
    if not os.path.isdir(os.path.join(modules, '@resvg', 'resvg-js')):
        npm = shutil.which('npm') or shutil.which('npm.cmd')
        subprocess.run([npm, 'install', '--prefix', TOOLS, '--no-save', '--no-audit', '--no-fund', RESVG], check=True)
    return modules


def render(needs):
    """needs: set of (size, variant) -> {(size, variant): RGBA image}"""
    work = tempfile.mkdtemp(prefix='tokenusage-icon-')
    try:
        jobs = [{'svg': master(s, v), 'out': os.path.join(work, f'{s}-{v}.png'), 'size': s} for s, v in sorted(needs)]
        jobs_path = os.path.join(work, 'jobs.json')
        with open(jobs_path, 'w', encoding='utf-8') as f:
            json.dump(jobs, f)
        subprocess.run(['node', os.path.join(HERE, 'render.cjs'), renderer_dir(), jobs_path], check=True)
        return {(s, v): Image.open(os.path.join(work, f'{s}-{v}.png')).convert('RGBA').copy() for s, v in needs}
    finally:
        shutil.rmtree(work, ignore_errors=True)


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument('--out', default=os.path.join(ROOT, 'src', 'TokenUsage.App', 'Assets'))
    out = os.path.abspath(parser.parse_args().out)

    plans = []  # (file name, canvas width, canvas height, mark size, variant)
    for s in TARGET_SIZES:
        plans += [(f'Square44x44Logo.targetsize-{s}.png', s, s, s, 'dark'),
                  (f'Square44x44Logo.targetsize-{s}_altform-unplated.png', s, s, s, 'dark'),
                  (f'Square44x44Logo.targetsize-{s}_altform-lightunplated.png', s, s, s, 'light')]
    for name, (w, h, fraction) in TILES.items():
        for scale in SCALES:
            width, height = round(w * scale / 100), round(h * scale / 100)
            plans.append((f'{name}.scale-{scale}.png', width, height, round(height * fraction), 'dark'))

    needs = {(m, v) for _, _, _, m, v in plans}
    needs |= {(s, v) for s in ICO_SIZES + [512] for v in ('light', 'dark')}
    images = render(needs)

    os.makedirs(out, exist_ok=True)
    written = set()
    for name, width, height, size, variant in plans:
        canvas = Image.new('RGBA', (width, height))
        canvas.alpha_composite(images[(size, variant)], ((width - size) // 2, (height - size) // 2))
        canvas.save(os.path.join(out, name), optimize=True)
        written.add(name)
    for variant in ('dark', 'light'):
        name = f'AppIcon{variant.capitalize()}.png'
        images[(512, variant)].save(os.path.join(out, name), optimize=True)
    for name, variant in (('AppIcon.ico', 'dark'), ('AppIconLight.ico', 'light')):
        frames = [images[(s, variant)] for s in ICO_SIZES]
        # Each ICO frame is taken from its own render; Pillow does not resample a matching frame.
        frames[-1].save(os.path.join(out, name), format='ICO',
                        sizes=[(s, s) for s in ICO_SIZES], append_images=frames[:-1])

    for existing in os.listdir(out):
        if existing.split('.')[0] in TILES and existing.endswith('.png') and existing not in written:
            os.remove(os.path.join(out, existing))
            print(f'removed stale {existing}')
    print(f'{len(written) + 4} icon assets written to {out}')


if __name__ == '__main__':
    main()
