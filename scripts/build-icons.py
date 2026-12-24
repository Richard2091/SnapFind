"""Rebuild SnapFind's .ico files from the SVG sources in assets/brand.

    py scripts/build-icons.py

Renders each SVG with headless Chrome/Edge at 1024px, downsamples with Pillow
(premultiplied alpha), and packs multi-size ICOs: <=24px frames use the heavier
"small" artwork, 256px is stored as PNG and every smaller frame as a 32-bit DIB
(the format every Windows loader, the C# compiler and Inno Setup accept).

Outputs (src/SnapFind.App/Assets):
    SnapFind.ico        dark artwork - tray in dark theme
    SnapFind.Light.ico  light artwork - exe / installer / taskbar, tray in light theme
"""

from __future__ import annotations

import io
import os
import shutil
import struct
import subprocess
import sys
import tempfile
from pathlib import Path

from PIL import Image

ROOT = Path(__file__).resolve().parent.parent
BRAND = ROOT / "assets" / "brand"
OUT = ROOT / "src" / "SnapFind.App" / "Assets"
SIZES = [16, 20, 24, 32, 40, 48, 64, 256]
SMALL_MAX = 24
RENDER = 1024

BROWSERS = [
    r"C:\Program Files\Google\Chrome\Application\chrome.exe",
    r"C:\Program Files (x86)\Google\Chrome\Application\chrome.exe",
    r"C:\Program Files (x86)\Microsoft\Edge\Application\msedge.exe",
    r"C:\Program Files\Microsoft\Edge\Application\msedge.exe",
]


def find_browser() -> str:
    for candidate in BROWSERS:
        if os.path.exists(candidate):
            return candidate
    for name in ("chrome", "msedge", "chromium"):
        found = shutil.which(name)
        if found:
            return found
    sys.exit("build-icons: need Chrome or Edge to rasterize the SVG sources")


def render(browser: str, svg: Path, workdir: Path) -> Image.Image:
    png = workdir / (svg.stem + ".png")
    subprocess.run(
        [
            browser,
            "--headless=new",
            "--disable-gpu",
            "--hide-scrollbars",
            "--default-background-color=00000000",
            f"--window-size={RENDER},{RENDER}",
            f"--screenshot={png}",
            svg.as_uri(),
        ],
        check=True,
        capture_output=True,
    )
    image = Image.open(png).convert("RGBA")
    if image.size != (RENDER, RENDER):
        sys.exit(f"build-icons: {svg.name} rendered at {image.size}, expected {RENDER}px")
    return image


def downsample(image: Image.Image, size: int) -> Image.Image:
    return image.convert("RGBa").resize((size, size), Image.Resampling.LANCZOS).convert("RGBA")


def dib(image: Image.Image) -> bytes:
    w, h = image.size
    header = struct.pack("<IiiHHIIiiII", 40, w, h * 2, 1, 32, 0, 0, 0, 0, 0, 0)
    rows = image.tobytes("raw", "BGRA")
    stride = w * 4
    xor = b"".join(rows[y * stride:(y + 1) * stride] for y in range(h - 1, -1, -1))
    and_mask = bytes(((w + 31) // 32) * 4 * h)  # alpha carries transparency
    return header + xor + and_mask


def png_bytes(image: Image.Image) -> bytes:
    buf = io.BytesIO()
    image.save(buf, format="PNG", optimize=True)
    return buf.getvalue()


def write_ico(path: Path, frames: list[Image.Image]) -> None:
    blobs = [png_bytes(f) if f.width >= 256 else dib(f) for f in frames]
    offset = 6 + 16 * len(frames)
    out = bytearray(struct.pack("<HHH", 0, 1, len(frames)))
    for frame, blob in zip(frames, blobs):
        dim = 0 if frame.width >= 256 else frame.width
        out += struct.pack("<BBBBHHII", dim, dim, 0, 0, 1, 32, len(blob), offset)
        offset += len(blob)
    for blob in blobs:
        out += blob
    path.write_bytes(out)


def main() -> None:
    browser = find_browser()
    with tempfile.TemporaryDirectory() as tmp:
        work = Path(tmp)
        for mode, target in (("dark", "SnapFind.ico"), ("light", "SnapFind.Light.ico")):
            large = render(browser, BRAND / f"snapfind-{mode}.svg", work)
            small = render(browser, BRAND / f"snapfind-small-{mode}.svg", work)
            frames = [downsample(small if s <= SMALL_MAX else large, s) for s in SIZES]
            write_ico(OUT / target, frames)
            print(f"wrote {OUT / target} ({', '.join(map(str, SIZES))})")


if __name__ == "__main__":
    main()
