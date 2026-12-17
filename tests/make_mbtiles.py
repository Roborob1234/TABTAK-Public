"""Builds MBTiles test files from data/tiles (XYZ PNGs) for the release check.
   plain.mbtiles : tiles table + unique index, 1 KiB pages (forces overflow pages and deep b-trees),
                   plus 3000 filler tiles at zoom 16 so the index spans many pages.
   dedup.mbtiles : map + images tables with a tiles view (the layout mbutil/TileMill write).
   Rows are TMS: tile_row = 2^z - 1 - y."""
import os, sqlite3, sys, hashlib
src = os.path.join(os.path.dirname(os.path.abspath(__file__)), "data", "tiles")
out = sys.argv[1] if len(sys.argv) > 1 else os.path.join(os.path.dirname(os.path.abspath(__file__)), "data")
tiles = []
for z in sorted(os.listdir(src)):
    for x in os.listdir(os.path.join(src, z)):
        for f in os.listdir(os.path.join(src, z, x)):
            y = int(f.split(".")[0])
            with open(os.path.join(src, z, x, f), "rb") as fh:
                tiles.append((int(z), int(x), (1 << int(z)) - 1 - y, fh.read()))
meta = [("name", "Gate MBTiles"), ("format", "png"), ("minzoom", "12"), ("maxzoom", "16"), ("type", "baselayer")]

p = os.path.join(out, "plain.mbtiles")
if os.path.exists(p): os.remove(p)
db = sqlite3.connect(p); db.execute("PRAGMA page_size=1024")
db.execute("CREATE TABLE metadata (name text, value text)")
db.execute("CREATE TABLE tiles (zoom_level integer, tile_column integer, tile_row integer, tile_data blob)")
db.execute("CREATE UNIQUE INDEX tile_index on tiles (zoom_level, tile_column, tile_row)")
db.executemany("INSERT INTO metadata VALUES (?,?)", meta)
db.executemany("INSERT INTO tiles VALUES (?,?,?,?)", tiles)
filler = [(16, 37000 + i % 60, 20000 + i // 60, bytes([i % 251]) * (50 + i % 300)) for i in range(3000)]
db.executemany("INSERT INTO tiles VALUES (?,?,?,?)", filler)
db.commit(); db.close()

p = os.path.join(out, "dedup.mbtiles")
if os.path.exists(p): os.remove(p)
db = sqlite3.connect(p)
db.execute("CREATE TABLE metadata (name text, value text)")
db.execute("CREATE TABLE map (zoom_level INTEGER, tile_column INTEGER, tile_row INTEGER, tile_id TEXT)")
db.execute("CREATE TABLE images (tile_data blob, tile_id text)")
db.execute("CREATE UNIQUE INDEX map_index ON map (zoom_level, tile_column, tile_row)")
db.execute("CREATE UNIQUE INDEX images_id ON images (tile_id)")
db.execute("CREATE VIEW tiles AS SELECT map.zoom_level AS zoom_level, map.tile_column AS tile_column, map.tile_row AS tile_row, images.tile_data AS tile_data FROM map JOIN images ON images.tile_id = map.tile_id")
db.executemany("INSERT INTO metadata VALUES (?,?)", meta + [("bounds", "25.15,39.80,25.30,39.90")])
seen = set()
for z, x, r, d in tiles:
    h = hashlib.md5(d).hexdigest()
    if h not in seen: db.execute("INSERT INTO images VALUES (?,?)", (d, h)); seen.add(h)
    db.execute("INSERT INTO map VALUES (?,?,?,?)", (z, x, r, h))
db.commit(); db.close()
print("wrote", len(tiles), "tiles")
