#!/usr/bin/env python3
"""Generate src/TaskPlanner.App/Assets/TaskPlanner.ico (development-time tool, not shipped).

Draws the mockup's logo (calendar with a check mark, design/mockup) in white on a rounded
square in the Light theme accent colour (#005FB8). Standard library only. BMP frames for small
sizes (readable by System.Drawing on .NET Framework), PNG frame for 256 px.
Run: python3 tools/make-icon.py
"""
import math, struct, zlib, os, sys

ACCENT = (0x00, 0x5F, 0xB8)
SS = 4  # supersampling per axis

def seg_dist(px, py, ax, ay, bx, by):
    vx, vy, wx, wy = bx - ax, by - ay, px - ax, py - ay
    t = max(0.0, min(1.0, (wx * vx + wy * vy) / (vx * vx + vy * vy)))
    dx, dy = wx - t * vx, wy - t * vy
    return math.hypot(dx, dy)

def rbox_sd(px, py, cx, cy, hw, hh, r):
    qx, qy = abs(px - cx) - hw + r, abs(py - cy) - hh + r
    return math.hypot(max(qx, 0), max(qy, 0)) + min(max(qx, qy), 0) - r

def render(size):
    # Glyph coordinates in the mockup's 24-unit viewBox, scaled into the inner 72 % of the icon.
    scale = size * 0.72 / 24.0
    off = size * 0.14
    tx = lambda v: off + v * scale
    stroke = max(1.0, 1.9 * scale) / 2.0 if size >= 32 else max(0.9, 2.2 * scale) / 2.0
    segs = [(3, 10, 21, 10), (8, 3, 8, 7), (16, 3, 16, 7), (9, 15, 11, 17), (11, 17, 15, 13)]
    segs = [(tx(a), tx(b), tx(c), tx(d)) for a, b, c, d in segs]
    rect = (tx(12), tx(13), 9 * scale, 8 * scale, 3 * scale)
    bg_r = size * 0.22
    px = []
    for y in range(size):
        row = []
        for x in range(size):
            cov_bg = cov_fg = 0
            for sy in range(SS):
                for sx in range(SS):
                    fx, fy = x + (sx + 0.5) / SS, y + (sy + 0.5) / SS
                    if rbox_sd(fx, fy, size / 2, size / 2, size / 2, size / 2, bg_r) <= 0:
                        cov_bg += 1
                        d = abs(rbox_sd(fx, fy, *rect))
                        for s in segs:
                            d = min(d, seg_dist(fx, fy, *s))
                        if d <= stroke:
                            cov_fg += 1
            n = SS * SS
            a = cov_bg / n
            if cov_bg == 0:
                row.append((0, 0, 0, 0))
                continue
            f = cov_fg / cov_bg
            r, g, b = (round(ACCENT[i] * (1 - f) + 255 * f) for i in range(3))
            row.append((r, g, b, round(255 * a)))
        px.append(row)
    return px

def bmp_frame(size, px):
    hdr = struct.pack('<IiiHHIIiiII', 40, size, size * 2, 1, 32, 0, 0, 0, 0, 0, 0)
    data = bytearray()
    for y in range(size - 1, -1, -1):
        for (r, g, b, a) in px[y]:
            data += bytes((b, g, r, a))
    mask_row = ((size + 31) // 32) * 4
    data += bytes(mask_row * size)  # AND mask unused with 32-bit alpha
    return hdr + bytes(data)

def png_frame(size, px):
    raw = b''.join(b'\x00' + bytes(c for p in row for c in p) for row in px)
    chunk = lambda t, d: struct.pack('>I', len(d)) + t + d + struct.pack('>I', zlib.crc32(t + d) & 0xffffffff)
    return (b'\x89PNG\r\n\x1a\n' + chunk(b'IHDR', struct.pack('>IIBBBBB', size, size, 8, 6, 0, 0, 0))
            + chunk(b'IDAT', zlib.compress(raw, 9)) + chunk(b'IEND', b''))

def main():
    sizes = [16, 20, 24, 32, 40, 48, 64, 256]
    frames = []
    for s in sizes:
        px = render(s)
        frames.append((s, png_frame(s, px) if s >= 256 else bmp_frame(s, px)))
    out = struct.pack('<HHH', 0, 1, len(frames))
    offset = 6 + 16 * len(frames)
    body = b''
    for s, data in frames:
        out += struct.pack('<BBBBHHII', s % 256, s % 256, 0, 0, 1, 32, len(data), offset + len(body))
        body += data
    path = os.path.join(os.path.dirname(os.path.abspath(__file__)), '..', 'src', 'TaskPlanner.App', 'Assets', 'TaskPlanner.ico')
    with open(path, 'wb') as fh:
        fh.write(out + body)
    print('wrote', os.path.normpath(path), len(out + body), 'bytes')

if __name__ == '__main__':
    main()
