# Packs tools/icon/png/tabtak-<size>.png into a classic ICO: every size as a 32-bit BMP with its
# 1-bit AND mask. Pillow's ICO writer leaves the mask out (Mono's Icon reader rejects that) and PNG
# entries break Mono too; this form opens everywhere (Explorer, WinForms, Mono, the Field Tablet).
# usage: python3 pack_ico.py <png dir> <out.ico>
import struct, sys
from PIL import Image

out, ico = sys.argv[1], sys.argv[2]
sizes = [16, 20, 24, 32, 40, 48, 64, 128, 256]
blobs = []
for s in sizes:
    im = Image.open(f"{out}/tabtak-{s}.png").convert("RGBA")
    px = im.load()
    xor = bytearray(); mask = bytearray(); mrow = ((s + 31) // 32) * 4
    for y in range(s - 1, -1, -1):  # bottom-up rows
        bits = bytearray(mrow)
        for x in range(s):
            r, g, b, a = px[x, y]
            xor += bytes((b, g, r, a))
            if a == 0:
                bits[x // 8] |= 0x80 >> (x % 8)
        mask += bits
    hdr = struct.pack("<IiiHHIIiiII", 40, s, s * 2, 1, 32, 0, len(xor) + len(mask), 0, 0, 0, 0)
    blobs.append(hdr + bytes(xor) + bytes(mask))
data = struct.pack("<HHH", 0, 1, len(sizes))
off = 6 + 16 * len(sizes)
for s, bl in zip(sizes, blobs):
    data += struct.pack("<BBBBHHII", s % 256, s % 256, 0, 0, 1, 32, len(bl), off)
    off += len(bl)
data += b"".join(blobs)
with open(ico, "wb") as f:
    f.write(data)
print("ico sizes:", sorted(Image.open(ico).info["sizes"]), len(data), "bytes")
