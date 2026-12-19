"""Writes a small PGS (Blu-ray image subtitle, .sup) file: ffmpeg can copy PGS but cannot encode it.

    make_pgs.py OUT.sup WIDTH HEIGHT START_S END_S [START_S END_S ...]

Each cue is a white bar at the bottom of the picture, shown from START_S to END_S seconds.
"""
import struct, sys

def segment(kind, pts, payload):
    # "PG", PTS and DTS in 90 kHz ticks, segment type, payload size.
    return b"PG" + struct.pack(">IIBH", pts, 0, kind, len(payload)) + payload

def rle_bar(width, height, color=1):
    line = bytes([0x00, 0xC0 | (width >> 8), width & 0xFF, color, 0x00, 0x00])  # width pixels of color, end of line
    return line * height

def display_set(n, pts, width, height, bar_w, bar_h, show):
    x, y = (width - bar_w) // 2, height - bar_h - 20
    objects = struct.pack(">HBBHH", 0, 0, 0, x, y) if show else b""
    pcs = struct.pack(">HHBHBBBB", width, height, 0x10, n, 0x80 if show else 0x00, 0, 0, 1 if show else 0) + objects
    wds = struct.pack(">BBHHHH", 1, 0, x, y, bar_w, bar_h)
    out = segment(0x16, pts, pcs) + segment(0x17, pts, wds)
    if show:
        # Palette: entry 0 transparent, entry 1 opaque white (Y, Cr, Cb, alpha).
        pds = struct.pack(">BB", 0, 0) + bytes([0, 16, 128, 128, 0, 1, 235, 128, 128, 255])
        data = rle_bar(bar_w, bar_h)
        ods = struct.pack(">HBB", 0, 0, 0xC0) + (len(data) + 4).to_bytes(3, "big") + struct.pack(">HH", bar_w, bar_h) + data
        out += segment(0x14, pts, pds) + segment(0x15, pts, ods)
    return out + segment(0x80, pts, b"")

def main():
    path, width, height, *times = sys.argv[1:]
    width, height = int(width), int(height)
    cues = [(float(times[i]), float(times[i + 1])) for i in range(0, len(times), 2)]
    with open(path, "wb") as f:
        for n, (start, end) in enumerate(cues):
            f.write(display_set(2 * n, int(start * 90000), width, height, width // 2, 40, True))
            f.write(display_set(2 * n + 1, int(end * 90000), width, height, width // 2, 40, False))

main()
