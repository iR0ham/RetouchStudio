#!/usr/bin/env python3
"""Deterministic `inpaint.spot` fixture for the opt-in [J] group.

Dependency-free on purpose: raw zlib + struct, no Pillow or numpy, so the same
bytes can be reproduced on any machine that has CPython. Everything is synthetic
— there is no photograph, product image or user content anywhere in here.

Outputs, into the directory given as argv[1]:
  image.png  512x512 RGB8, a smooth deterministic gradient plus two sinusoidal
             bands, so the inpainted patch has structure to reconstruct against.
  mask.png   512x512 RGB8 (grey), a filled white disc of radius 44 centred on
             (256, 200): 6077 pixels = 0.0232 of the frame, inside the 0.25 hole
             gate, and the same support the original Phase-4 fixture had.

Prints size, SHA-256 and mask fraction for the evidence record.
"""
import hashlib
import math
import struct
import sys
import zlib

W = H = 512
CX, CY, R = 256, 200, 44


def png_rgb(path, pixels):
    raw = bytearray()
    for row in pixels:
        raw.append(0)                      # filter type 0 (None)
        raw.extend(row)
    data = zlib.compress(bytes(raw), 9)
    chunks = [
        b"IHDR" + struct.pack(">IIBBBBB", W, H, 8, 2, 0, 0, 0),
        b"IDAT" + data,
        b"IEND" + b"",
    ]
    out = b"\x89PNG\r\n\x1a\n"
    for chunk in chunks:
        out += struct.pack(">I", len(chunk) - 4) + chunk
        out += struct.pack(">I", zlib.crc32(chunk) & 0xFFFFFFFF)
    with open(path, "wb") as handle:
        handle.write(out)
    return path


def main():
    out_dir = sys.argv[1]
    image = []
    for y in range(H):
        row = bytearray()
        for x in range(W):
            base = (x * 255) // (W - 1)
            band = int(40 * math.sin((x + y) / 23.0)) & 0xFF
            row.append(min(255, base))
            row.append(min(255, (base + band) % 256))
            row.append(min(255, 255 - base))
        image.append(row)
    mask = []
    for y in range(H):
        row = bytearray()
        for x in range(W):
            inside = (x - CX) ** 2 + (y - CY) ** 2 <= R * R
            value = 255 if inside else 0
            row += bytes((value, value, value))
        mask.append(row)

    holes = sum(1 for y in range(H) for x in range(W)
                if (x - CX) ** 2 + (y - CY) ** 2 <= R * R)
    for name, pixels in (("image.png", image), ("mask.png", mask)):
        path = png_rgb(f"{out_dir}/{name}", pixels)
        with open(path, "rb") as handle:
            digest = hashlib.sha256(handle.read()).hexdigest()
        import os
        print(f"{name}\tsize={os.path.getsize(path)}\tsha256={digest}")
    print(f"mask_pixels={holes}\tfraction={holes / (W * H):.6f}\tdisc=({CX},{CY}) r={R}")


if __name__ == "__main__":
    main()
