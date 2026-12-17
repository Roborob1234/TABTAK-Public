"""Packs render.js output into src/Resources/symbols.bin, the 2525C symbol set TABTAK embeds.

    python3 pack.py <symbols.json> <out.bin>

Format (little-endian): "T2525" magic, int32 count, then per symbol:
  key (int32 length + UTF-8, e.g. "f|S-G-UCI---"), float32 anchor x, float32 anchor y,
  int32 PNG length + PNG bytes (16-colour palette PNG with alpha).
Symbols are drawn by milsymbol (MIT licence, see milsymbol-LICENSE.txt).
"""
import base64, io, json, struct, sys
from PIL import Image

src, out = sys.argv[1], sys.argv[2]
r = json.load(open(src))
buf = io.BytesIO()
buf.write(b"T2525"); buf.write(struct.pack("<i", len(r)))
for key in sorted(r):
    png, ax, ay, w, h = r[key]
    im = Image.open(io.BytesIO(base64.b64decode(png))).convert("RGBA")
    q = im.quantize(colors=16, method=Image.FASTOCTREE)
    b = io.BytesIO(); q.save(b, "PNG", optimize=True); data = b.getvalue()
    k = key.encode()
    buf.write(struct.pack("<i", len(k))); buf.write(k)
    buf.write(struct.pack("<ff", ax, ay))
    buf.write(struct.pack("<i", len(data))); buf.write(data)
open(out, "wb").write(buf.getvalue())
print(len(r), "symbols,", len(buf.getvalue()), "bytes ->", out)
