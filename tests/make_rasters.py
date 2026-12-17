# Writes small test GeoTIFFs (uncompressed, deflate, LZW+predictor) and an ASC grid.
import struct, zlib, sys, os
out = sys.argv[1]
W, H = 40, 30
west, north, px = 25.0, 40.0, 0.01  # EPSG:4326
def val(x, y): return 100 + x * 10 + y  # int16 elevation
def lzw(data):
    table = {bytes([i]): i for i in range(256)}; nxt = 258; bits = 9
    out_bits = []; 
    def emit(code, n): out_bits.append((code, n))
    emit(256, bits); w = b''
    for c in data:
        wc = w + bytes([c])
        if wc in table: w = wc; continue
        emit(table[w], bits); table[wc] = nxt; nxt += 1
        if nxt + 1 >= (1 << bits) and bits < 12: bits += 1
        w = bytes([c])
        if nxt >= 4093:
            emit(256, bits); table = {bytes([i]): i for i in range(256)}; nxt = 258; bits = 9
    if w: emit(table[w], bits)
    # decoder grows when table.Count+1 >= 1<<bits after adding; encoder must match: emit EOI with current bits
    emit(257, bits)
    acc = 0; n = 0; res = bytearray()
    for code, nb in out_bits:
        acc = (acc << nb) | code; n += nb
        while n >= 8: n -= 8; res.append((acc >> n) & 0xFF)
    if n: res.append((acc << (8 - n)) & 0xFF)
    return bytes(res)
def write(name, comp, predictor=1):
    rows = []
    for y in range(H):
        vals = [val(x, y) for x in range(W)]
        if predictor == 2: vals = [vals[0]] + [(vals[i] - vals[i-1]) & 0xFFFF for i in range(1, W)]
        rows.append(struct.pack('<%dH' % W, *[v & 0xFFFF for v in vals]))
    raw = b''.join(rows)
    data = raw if comp == 1 else zlib.compress(raw) if comp == 8 else lzw(raw)
    entries = []
    ofs_data = 8
    extra = bytearray(data); base = 8 + len(data)
    def put(b):
        nonlocal extra
        o = 8 + len(extra); extra += b
        if len(extra) % 2: extra += b'\0'
        return o
    scale = put(struct.pack('<3d', px, px, 0))
    tie = put(struct.pack('<6d', 0, 0, 0, west, north, 0))
    keys = [1, 1, 0, 3, 1024, 0, 1, 2, 1025, 0, 1, 1, 2048, 0, 1, 4326]
    gk = put(struct.pack('<%dH' % len(keys), *keys))
    nodata = put(b'-9999\0')
    E = lambda tag, typ, cnt, v: (tag, typ, cnt, v)
    entries = [E(256,3,1,W), E(257,3,1,H), E(258,3,1,16), E(259,3,1,comp), E(273,4,1,ofs_data), E(277,3,1,1),
               E(278,3,1,H), E(279,4,1,len(data)), E(317,3,1,predictor), E(339,3,1,2),
               E(33550,12,3,scale), E(33922,12,6,tie), E(34735,3,len(keys),gk), E(42113,2,6,nodata)]
    ifd_off = 8 + len(extra)
    ifd = struct.pack('<H', len(entries))
    for tag, typ, cnt, v in entries:
        if typ == 3 and cnt == 1: ifd += struct.pack('<HHIHH', tag, typ, cnt, v, 0)
        else: ifd += struct.pack('<HHII', tag, typ, cnt, v)
    ifd += struct.pack('<I', 0)
    with open(os.path.join(out, name), 'wb') as f:
        f.write(b'II' + struct.pack('<HI', 42, ifd_off) + bytes(extra) + ifd)
write('dem_none.tif', 1); write('dem_deflate.tif', 8); write('dem_lzw_pred.tif', 5, 2)
with open(os.path.join(out, 'dem.asc'), 'w') as f:
    f.write(f"ncols {W}\nnrows {H}\nxllcorner {west}\nyllcorner {north - H*px}\ncellsize {px}\nNODATA_value -9999\n")
    for y in range(H): f.write(' '.join(str(val(x, y)) for x in range(W)) + '\n')
