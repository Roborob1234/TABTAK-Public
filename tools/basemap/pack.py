#!/usr/bin/env python3
"""Packs Natural Earth (public domain) vector data into src/Resources/world.bin for TABTAK's world basemap.

    python3 -I tools/basemap/pack.py <dir with the Natural Earth GeoJSON files> src/Resources/world.bin

Inputs (github.com/nvkelso/natural-earth-vector, geojson/): ne_50m_land, ne_50m_lakes,
ne_50m_admin_0_boundary_lines_land, ne_110m_admin_0_countries (label points),
ne_50m_populated_places_simple. Coordinates are stored in 1e-4 degree units, delta + zigzag varint,
then raw-deflated. Layout: "TWLD1", then sections land, lakes, borders (each: ring count, then per ring
point count and points), then labels (count; per label kind 0=country 1=place, min zoom, lat, lon, name).
"""
import json, struct, sys, zlib, os

src, out = sys.argv[1], sys.argv[2]
Q = 10000

def load(name):
    with open(os.path.join(src, name + '.geojson'), encoding='utf-8') as f:
        return json.load(f)['features']

def rings(features):
    for ft in features:
        g = ft['geometry']
        if g is None: continue
        t, c = g['type'], g['coordinates']
        if t == 'Polygon': polys = [c]
        elif t == 'MultiPolygon': polys = c
        elif t == 'LineString': yield c; continue
        elif t == 'MultiLineString':
            for l in c: yield l
            continue
        else: continue
        for p in polys:
            for r in p: yield r

def varint(buf, v):
    v = (v << 1) ^ (v >> 63)  # zigzag
    while True:
        b = v & 0x7f; v >>= 7
        if v: buf.append(b | 0x80)
        else: buf.append(b); return

def uvar(buf, v):
    while True:
        b = v & 0x7f; v >>= 7
        if v: buf.append(b | 0x80)
        else: buf.append(b); return

def section(buf, rs):
    rs = [r for r in rs if len(r) >= 2]
    packed = []
    for r in rs:
        pts, last = [], None
        for lon, lat in ((p[0], p[1]) for p in r):
            q = (round(lat * Q), round(lon * Q))
            if q != last: pts.append(q); last = q
        if len(pts) >= 2: packed.append(pts)
    uvar(buf, len(packed))
    for pts in packed:
        uvar(buf, len(pts))
        plat = plon = 0
        for lat, lon in pts:
            varint(buf, lat - plat); varint(buf, lon - plon); plat, plon = lat, lon
    return len(packed)

buf = bytearray()
n1 = section(buf, rings(load('ne_50m_land')))
n2 = section(buf, rings(load('ne_50m_lakes')))
n3 = section(buf, rings(load('ne_50m_admin_0_boundary_lines_land')))
labels = []
for ft in load('ne_110m_admin_0_countries'):
    p = ft['properties']
    if p.get('LABEL_X') is None: continue
    labels.append((0, max(1, int(round(float(p.get('MIN_LABEL') or 2)))), p['LABEL_Y'], p['LABEL_X'], p['NAME']))
for ft in load('ne_50m_populated_places_simple'):
    p = ft['properties']
    mz = float(p.get('min_zoom') or 6)
    labels.append((1, max(3, int(round(mz))), p['latitude'], p['longitude'], p['name']))
uvar(buf, len(labels))
for kind, mz, lat, lon, name in labels:
    buf.append(kind); buf.append(min(mz, 20))
    varint(buf, round(lat * Q)); varint(buf, round(lon * Q))
    nb = name.encode('utf-8'); uvar(buf, len(nb)); buf += nb
co = zlib.compressobj(9, zlib.DEFLATED, -15)
data = b'TWLD1' + co.compress(bytes(buf)) + co.flush()
with open(out, 'wb') as f: f.write(data)
print(f'land {n1} rings, lakes {n2}, borders {n3}, labels {len(labels)}: {len(buf)} bytes raw, {len(data)} packed -> {out}')
