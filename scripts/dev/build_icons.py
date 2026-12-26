#!/usr/bin/env python3
"""Build crisp multi-size Windows .ico files from icons/mini_program_icon.png.

Run with:
    uv run --with pillow python3 v2Flux/scripts/dev/build_icons.py
"""
from __future__ import annotations

import io
import struct
from pathlib import Path
from PIL import Image, ImageEnhance, ImageFilter

REPO_ROOT = Path(__file__).resolve().parents[3]
SRC_PNG = REPO_ROOT / "icons" / "mini_program_icon.png"
ASSETS_DIR = REPO_ROOT / "v2Flux" / "v2rayN" / "v2rayN.Desktop" / "Assets"

APP_SIZES = [16, 20, 24, 32, 40, 48, 64, 96, 128, 256]
TRAY_SIZES = [16, 20, 24, 32, 40, 48, 64]
BMP_MAX_SIZE = 64


def trim_and_pad(img: Image.Image, alpha_threshold: int = 12, pad_ratio: float = 0.02) -> Image.Image:
    rgba = img.convert("RGBA")
    alpha = rgba.split()[3]
    mask = alpha.point(lambda a: 255 if a > alpha_threshold else 0)
    bbox = mask.getbbox()
    if bbox is None:
        return rgba
    cropped = rgba.crop(bbox)
    w, h = cropped.size
    side = max(w, h)
    pad = max(1, int(round(side * pad_ratio)))
    canvas_side = side + pad * 2
    canvas = Image.new("RGBA", (canvas_side, canvas_side), (0, 0, 0, 0))
    canvas.paste(cropped, ((canvas_side - w) // 2, (canvas_side - h) // 2))
    return canvas


def render_size(base: Image.Image, size: int) -> Image.Image:
    resized = base.resize((size, size), Image.Resampling.LANCZOS)
    if size <= 32:
        r, g, b, a = resized.split()
        rgb = Image.merge("RGB", (r, g, b))
        rgb = ImageEnhance.Contrast(rgb).enhance(1.18)
        rgb = ImageEnhance.Sharpness(rgb).enhance(1.35)
        rgb = rgb.filter(ImageFilter.UnsharpMask(radius=0.8, percent=115, threshold=2))
        r2, g2, b2 = rgb.split()
        resized = Image.merge("RGBA", (r2, g2, b2, a))
    elif size <= 64:
        r, g, b, a = resized.split()
        rgb = Image.merge("RGB", (r, g, b))
        rgb = ImageEnhance.Contrast(rgb).enhance(1.08)
        rgb = ImageEnhance.Sharpness(rgb).enhance(1.15)
        r2, g2, b2 = rgb.split()
        resized = Image.merge("RGBA", (r2, g2, b2, a))
    return resized


def encode_dib_bgra(img: Image.Image) -> bytes:
    """Encode RGBA image as 32-bit bottom-up DIB (BITMAPINFOHEADER + BGRA + 1bpp AND mask)."""
    w, h = img.size
    raw = img.tobytes("raw", "BGRA")
    # Flip vertically for BMP bottom-up row order
    stride = w * 4
    rows = [raw[y * stride : (y + 1) * stride] for y in range(h - 1, -1, -1)]
    pixel_data = b"".join(rows)

    # 1bpp AND mask padded to 4-byte boundary per row
    and_row_bytes = ((w + 31) // 32) * 4
    and_mask = b"\x00" * (and_row_bytes * h)

    header = struct.pack(
        "<IIIHHIIIIII",
        40,  # biSize
        w,  # biWidth
        h * 2,  # biHeight (color + mask)
        1,  # biPlanes
        32,  # biBitCount
        0,  # biCompression (BI_RGB)
        len(pixel_data) + len(and_mask),  # biSizeImage
        0,
        0,
        0,
        0,
    )
    return header + pixel_data + and_mask


def encode_png(img: Image.Image) -> bytes:
    buf = io.BytesIO()
    img.save(buf, format="PNG", optimize=True)
    return buf.getvalue()


def write_ico(out_path: Path, base: Image.Image, sizes: list[int]) -> None:
    frames: list[tuple[int, bytes]] = []
    for sz in sizes:
        im = render_size(base, sz)
        payload = encode_dib_bgra(im) if sz <= BMP_MAX_SIZE else encode_png(im)
        frames.append((sz, payload))

    header = struct.pack("<HHH", 0, 1, len(frames))
    offset = 6 + 16 * len(frames)
    entries = []
    blobs = []
    for sz, payload in frames:
        dim = 0 if sz >= 256 else sz
        entries.append(struct.pack("<BBBBHHII", dim, dim, 0, 0, 1, 32, len(payload), offset))
        blobs.append(payload)
        offset += len(payload)

    out_path.write_bytes(header + b"".join(entries) + b"".join(blobs))
    print(f"Wrote {out_path.relative_to(REPO_ROOT)}: {len(frames)} frames, {offset} bytes")


def main() -> None:
    if not SRC_PNG.is_file():
        raise FileNotFoundError(f"Source icon not found: {SRC_PNG}")
    base = trim_and_pad(Image.open(SRC_PNG))

    write_ico(ASSETS_DIR / "v2rayN.ico", base, APP_SIZES)
    for idx in range(1, 5):
        write_ico(ASSETS_DIR / f"NotifyIcon{idx}.ico", base, TRAY_SIZES)


if __name__ == "__main__":
    main()
