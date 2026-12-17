using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace ArmaTakMap
{
    /// <summary>
    /// A small read-only reader for SQLite database files, enough for MBTiles: it walks table and index
    /// b-trees and decodes records (overflow pages included). Written in-house so the app stays one EXE
    /// with nothing to install. It never writes, and ignores the journal/WAL (open a closed, checkpointed file).
    /// </summary>
    public sealed class SqliteFile : IDisposable
    {
        readonly FileStream _fs;
        readonly object _lock = new object();
        public readonly int PageSize, Usable;
        readonly Dictionary<long, byte[]> _pageCache = new Dictionary<long, byte[]>();
        readonly Queue<long> _cacheOrder = new Queue<long>();
        public readonly List<SchemaEntry> Schema = new List<SchemaEntry>();

        public class SchemaEntry { public string Type, Name, Table, Sql; public long RootPage; }

        public SqliteFile(string path)
        {
            _fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 4096, FileOptions.RandomAccess);
            var h = new byte[100];
            if (_fs.Read(h, 0, 100) != 100 || Encoding.ASCII.GetString(h, 0, 15) != "SQLite format 3")
                throw new InvalidDataException("Not an SQLite database (MBTiles files are SQLite).");
            int ps = (h[16] << 8) | h[17];
            PageSize = ps == 1 ? 65536 : ps;
            Usable = PageSize - h[20];
            if (h[18] == 2 || h[19] == 2) { /* WAL mode: the main file is still readable if checkpointed */ }
            if (BE32(h, 56) is uint enc && enc > 1) throw new InvalidDataException("Only UTF-8 SQLite files are supported.");
            foreach (var (rowid, rec) in ScanTable(1))
                Schema.Add(new SchemaEntry
                {
                    Type = rec.Length > 0 ? rec[0] as string : null, Name = rec.Length > 1 ? rec[1] as string : null,
                    Table = rec.Length > 2 ? rec[2] as string : null, RootPage = rec.Length > 3 && rec[3] is long rp ? rp : 0,
                    Sql = rec.Length > 4 ? rec[4] as string : null,
                });
        }

        static uint BE32(byte[] b, int o) => (uint)((b[o] << 24) | (b[o + 1] << 16) | (b[o + 2] << 8) | b[o + 3]);
        static int BE16(byte[] b, int o) => (b[o] << 8) | b[o + 1];

        byte[] Page(long n)
        {
            lock (_lock)
            {
                if (_pageCache.TryGetValue(n, out var p)) return p;
                p = new byte[PageSize];
                _fs.Position = (n - 1) * PageSize;
                int read = 0;
                while (read < PageSize) { int r = _fs.Read(p, read, PageSize - read); if (r <= 0) break; read += r; }
                if (read < PageSize) throw new InvalidDataException("SQLite file is truncated.");
                _pageCache[n] = p; _cacheOrder.Enqueue(n);
                while (_cacheOrder.Count > 256) _pageCache.Remove(_cacheOrder.Dequeue());
                return p;
            }
        }

        static long Varint(byte[] b, ref int o)
        {
            long v = 0;
            for (int i = 0; i < 8; i++)
            {
                byte c = b[o++];
                v = (v << 7) | (long)(c & 0x7f);
                if ((c & 0x80) == 0) return v;
            }
            return (v << 8) | b[o++];
        }

        /// <summary>The whole payload of a cell, following overflow pages when it doesn't fit.</summary>
        byte[] Payload(byte[] page, int o, long size, bool table)
        {
            int u = Usable;
            long x = table ? u - 35 : ((u - 12) * 64 / 255) - 23;
            long local = size;
            if (size > x)
            {
                long m = ((u - 12) * 32 / 255) - 23;
                long k = m + ((size - m) % (u - 4));
                local = k <= x ? k : m;
            }
            if (size < 0 || size > (16 << 20)) throw new InvalidDataException("SQLite record too large");
            var data = new byte[size];
            Buffer.BlockCopy(page, o, data, 0, (int)local);
            if (local < size)
            {
                long next = BE32(page, o + (int)local);
                long done = local;
                while (done < size && next != 0)
                {
                    var ov = Page(next);
                    next = BE32(ov, 0);
                    int n = (int)Math.Min(u - 4, size - done);
                    Buffer.BlockCopy(ov, 4, data, (int)done, n);
                    done += n;
                }
            }
            return data;
        }

        public static object[] Record(byte[] d)
        {
            int o = 0;
            long hs = Varint(d, ref o);
            var types = new List<long>();
            while (o < hs) types.Add(Varint(d, ref o));
            int p = (int)hs;
            var vals = new object[types.Count];
            for (int i = 0; i < types.Count; i++)
            {
                long t = types[i];
                switch (t)
                {
                    case 0: vals[i] = null; break;
                    case 1: vals[i] = (long)(sbyte)d[p]; p += 1; break;
                    case 2: vals[i] = (long)(short)BE16(d, p); p += 2; break;
                    case 3: { long v = (d[p] << 16) | (d[p + 1] << 8) | d[p + 2]; if ((v & 0x800000) != 0) v -= 0x1000000; vals[i] = v; p += 3; break; }
                    case 4: vals[i] = (long)(int)BE32(d, p); p += 4; break;
                    case 5: { long v = ((long)BE16(d, p) << 32) | BE32(d, p + 2); if ((v & 0x800000000000L) != 0) v -= 0x1000000000000L; vals[i] = v; p += 6; break; }
                    case 6: vals[i] = ((long)BE32(d, p) << 32) | BE32(d, p + 4); p += 8; break;
                    case 7: { var bytes = new byte[8]; Buffer.BlockCopy(d, p, bytes, 0, 8); Array.Reverse(bytes); vals[i] = BitConverter.ToDouble(bytes, 0); p += 8; break; }
                    case 8: vals[i] = 0L; break;
                    case 9: vals[i] = 1L; break;
                    default:
                        if (t >= 12 && t % 2 == 0) { int n = (int)((t - 12) / 2); var bl = new byte[n]; Buffer.BlockCopy(d, p, bl, 0, n); vals[i] = bl; p += n; }
                        else if (t >= 13) { int n = (int)((t - 13) / 2); vals[i] = Encoding.UTF8.GetString(d, p, n); p += n; }
                        break;
                }
            }
            return vals;
        }

        /// <summary>Every row of a rowid table, in rowid order.</summary>
        public IEnumerable<(long rowid, object[] rec)> ScanTable(long root)
        {
            foreach (var row in Walk(root, true, 0, new HashSet<long>())) yield return row;
        }

        /// <summary>Deepest b-tree accepted. A real one is a few levels deep; a crafted file whose pages point back
        /// at themselves would otherwise loop forever (security review S8).</summary>
        const int MaxDepth = 40;

        IEnumerable<(long rowid, object[] rec)> Walk(long pageNo, bool table, int depth, HashSet<long> seen)
        {
            if (depth > MaxDepth || !seen.Add(pageNo)) throw new InvalidDataException("SQLite b-tree loops or is too deep (damaged file?)");
            var page = Page(pageNo);
            int hdr = pageNo == 1 ? 100 : 0;
            byte type = page[hdr];
            int cells = BE16(page, hdr + 3);
            bool interior = type == 2 || type == 5;
            int ptrs = hdr + (interior ? 12 : 8);
            for (int i = 0; i < cells; i++)
            {
                int o = BE16(page, ptrs + i * 2);
                if (type == 5) // interior table: left child, key
                {
                    long child = BE32(page, o);
                    foreach (var r in Walk(child, true, depth + 1, seen)) yield return r;
                }
                else if (type == 13) // leaf table
                {
                    long size = Varint(page, ref o);
                    long rowid = Varint(page, ref o);
                    yield return (rowid, Record(Payload(page, o, size, true)));
                }
                else if (type == 2) // interior index: left child, then its own key
                {
                    long child = BE32(page, o); o += 4;
                    foreach (var r in Walk(child, false, depth + 1, seen)) yield return r;
                    long size = Varint(page, ref o);
                    yield return (0, Record(Payload(page, o, size, false)));
                }
                else if (type == 10) // leaf index
                {
                    long size = Varint(page, ref o);
                    yield return (0, Record(Payload(page, o, size, false)));
                }
                else throw new InvalidDataException("Unexpected SQLite page type " + type);
            }
            if (interior)
                foreach (var r in Walk(BE32(page, hdr + 8), table, depth + 1, seen)) yield return r;
        }

        /// <summary>Every entry of an index b-tree (each record ends with the table rowid).</summary>
        public IEnumerable<object[]> ScanIndex(long root) => Walk(root, false, 0, new HashSet<long>()).Select(r => r.rec);

        /// <summary>Finds one row of a rowid table by binary search down the b-tree.</summary>
        public object[] Row(long root, long rowid)
        {
            long pageNo = root;
            for (int depth = 0; ; depth++)
            {
                if (depth > MaxDepth) throw new InvalidDataException("SQLite b-tree too deep (damaged file?)");
                var page = Page(pageNo);
                int hdr = pageNo == 1 ? 100 : 0;
                byte type = page[hdr];
                int cells = BE16(page, hdr + 3);
                if (type == 5)
                {
                    long next = BE32(page, hdr + 8);
                    // Cells are in key order; the first key >= rowid holds it on its left.
                    int lo = 0, hi = cells - 1;
                    while (lo <= hi)
                    {
                        int mid = (lo + hi) / 2;
                        int o = BE16(page, hdr + 12 + mid * 2);
                        long child = BE32(page, o); o += 4;
                        long key = Varint(page, ref o);
                        if (key >= rowid) { next = child; hi = mid - 1; } else lo = mid + 1;
                    }
                    pageNo = next;
                }
                else if (type == 13)
                {
                    int lo = 0, hi = cells - 1;
                    while (lo <= hi)
                    {
                        int mid = (lo + hi) / 2;
                        int o = BE16(page, hdr + 8 + mid * 2);
                        long size = Varint(page, ref o);
                        long key = Varint(page, ref o);
                        if (key == rowid) return Record(Payload(page, o, size, true));
                        if (key < rowid) lo = mid + 1; else hi = mid - 1;
                    }
                    return null;
                }
                else throw new InvalidDataException("Unexpected SQLite page type " + type);
            }
        }

        /// <summary>Column names of a table, from its CREATE TABLE statement.</summary>
        public static List<(string name, string decl)> Columns(string createSql)
        {
            int a = createSql.IndexOf('('), b = createSql.LastIndexOf(')');
            var list = new List<(string, string)>();
            if (a < 0 || b <= a) return list;
            string body = createSql.Substring(a + 1, b - a - 1);
            int depth = 0; var part = new StringBuilder(); var parts = new List<string>();
            foreach (char c in body)
            {
                if (c == '(') depth++; else if (c == ')') depth--;
                if (c == ',' && depth == 0) { parts.Add(part.ToString()); part.Clear(); } else part.Append(c);
            }
            parts.Add(part.ToString());
            foreach (var p in parts.Select(x => x.Trim()))
            {
                var up = p.ToUpperInvariant();
                if (up.StartsWith("PRIMARY KEY") || up.StartsWith("UNIQUE") || up.StartsWith("CONSTRAINT") || up.StartsWith("CHECK") || up.StartsWith("FOREIGN")) continue;
                var m = Regex.Match(p, "^[\"`\\[]?([^\"`\\]\\s]+)[\"`\\]]?\\s*(.*)$", RegexOptions.Singleline);
                if (m.Success) list.Add((m.Groups[1].Value.ToLowerInvariant(), m.Groups[2].Value.ToLowerInvariant()));
            }
            return list;
        }

        public void Dispose() { lock (_lock) _fs.Dispose(); }
    }

    /// <summary>
    /// An MBTiles file as a basemap. Handles the plain "tiles" table and the common deduplicated layout
    /// (a "tiles" view over "map" and "images"). MBTiles rows are TMS (y counted from the south).
    /// </summary>
    public class MbTilesLayer : TileLayerBase
    {
        readonly SqliteFile _db;
        readonly Dictionary<long, (long root, long rowid)> _index = new Dictionary<long, (long, long)>();
        readonly int _dataColumn;
        readonly TileCache _cache = new TileCache(400);
        double[] _bounds;
        public readonly Dictionary<string, string> Metadata = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        public int TileCount => _index.Count;

        static long Key(int z, int x, int y) => ((long)z << 58) | ((long)x << 29) | (long)y;

        public MbTilesLayer(string path)
        {
            _db = new SqliteFile(path);
            Name = Path.GetFileNameWithoutExtension(path);
            var schema = _db.Schema;
            SqliteFile.SchemaEntry Tbl(string n) => schema.FirstOrDefault(s => s.Type == "table" && string.Equals(s.Name, n, StringComparison.OrdinalIgnoreCase));

            var meta = Tbl("metadata");
            if (meta != null)
            {
                var cols = SqliteFile.Columns(meta.Sql ?? "");
                int ni = Math.Max(0, cols.FindIndex(c => c.name == "name")), vi = Math.Max(1, cols.FindIndex(c => c.name == "value"));
                foreach (var (_, r) in _db.ScanTable(meta.RootPage))
                    if (r.Length > Math.Max(ni, vi) && r[ni] != null) Metadata[r[ni].ToString()] = Convert.ToString(r[vi], CultureInfo.InvariantCulture);
            }
            if (Metadata.TryGetValue("format", out var fmt) && (fmt == "pbf" || fmt == "mvt"))
                throw new InvalidDataException("This MBTiles file holds vector tiles (" + fmt + "). Only image tiles (PNG or JPG) can be shown.");
            if (Metadata.TryGetValue("name", out var nm) && !string.IsNullOrWhiteSpace(nm)) Name = nm;

            var tiles = Tbl("tiles");
            int minZ = int.MaxValue, maxZ = int.MinValue;
            void Add(long z, long x, long y, long root, long rowid)
            {
                _index[Key((int)z, (int)x, (int)y)] = (root, rowid);
                if (z < minZ) minZ = (int)z; if (z > maxZ) maxZ = (int)z;
            }
            if (tiles != null)
            {
                var cols = SqliteFile.Columns(tiles.Sql ?? "");
                int zi = cols.FindIndex(c => c.name == "zoom_level"), xi = cols.FindIndex(c => c.name == "tile_column"), yi = cols.FindIndex(c => c.name == "tile_row");
                _dataColumn = cols.FindIndex(c => c.name == "tile_data");
                if (zi < 0 || xi < 0 || yi < 0 || _dataColumn < 0) throw new InvalidDataException("The tiles table has unexpected columns.");
                var idx = FindIndex(tiles.Name, new[] { "zoom_level", "tile_column", "tile_row" });
                if (idx != null)
                    foreach (var r in _db.ScanIndex(idx.RootPage)) Add((long)r[0], (long)r[1], (long)r[2], tiles.RootPage, (long)r[r.Length - 1]);
                else
                    foreach (var (rowid, r) in _db.ScanTable(tiles.RootPage)) Add((long)r[zi], (long)r[xi], (long)r[yi], tiles.RootPage, rowid);
            }
            else
            {
                // Deduplicated layout: map(zoom_level, tile_column, tile_row, tile_id) + images(tile_id, tile_data).
                var map = Tbl("map"); var images = Tbl("images");
                if (map == null || images == null) throw new InvalidDataException("No tiles table (or map and images tables) in this MBTiles file.");
                var mc = SqliteFile.Columns(map.Sql ?? ""); var ic = SqliteFile.Columns(images.Sql ?? "");
                int zi = mc.FindIndex(c => c.name == "zoom_level"), xi = mc.FindIndex(c => c.name == "tile_column"), yi = mc.FindIndex(c => c.name == "tile_row"), ti = mc.FindIndex(c => c.name == "tile_id");
                int iti = ic.FindIndex(c => c.name == "tile_id");
                _dataColumn = ic.FindIndex(c => c.name == "tile_data");
                if (zi < 0 || xi < 0 || yi < 0 || ti < 0 || iti < 0 || _dataColumn < 0) throw new InvalidDataException("The map/images tables have unexpected columns.");
                // tile_id -> images rowid, from an index on images(tile_id), or by reading the table.
                var byId = new Dictionary<string, long>();
                bool idIsRowid = ic[iti].decl.Contains("integer primary key");
                var iidx = idIsRowid ? null : FindIndex(images.Name, new[] { "tile_id" });
                if (!idIsRowid)
                {
                    if (iidx != null) foreach (var r in _db.ScanIndex(iidx.RootPage)) byId[Convert.ToString(r[0], CultureInfo.InvariantCulture)] = (long)r[r.Length - 1];
                    else foreach (var (rowid, r) in _db.ScanTable(images.RootPage)) byId[Convert.ToString(r[iti], CultureInfo.InvariantCulture)] = rowid;
                }
                foreach (var (rowid, r) in _db.ScanTable(map.RootPage))
                {
                    if (r.Length <= Math.Max(Math.Max(zi, xi), Math.Max(yi, ti)) || r[ti] == null) continue;
                    long irow;
                    if (idIsRowid) irow = Convert.ToInt64(r[ti], CultureInfo.InvariantCulture);
                    else if (!byId.TryGetValue(Convert.ToString(r[ti], CultureInfo.InvariantCulture), out irow)) continue;
                    Add((long)r[zi], (long)r[xi], (long)r[yi], images.RootPage, irow);
                }
            }
            if (_index.Count == 0) throw new InvalidDataException("This MBTiles file has no tiles.");
            MinZoom = minZ; MaxZoom = maxZ;
            if (Metadata.TryGetValue("minzoom", out var mz) && int.TryParse(mz, out int mzi) && mzi > MinZoom) MinZoom = mzi;
            if (Metadata.TryGetValue("maxzoom", out var xz) && int.TryParse(xz, out int xzi) && xzi < MaxZoom && xzi >= MinZoom) MaxZoom = xzi;
            ComputeBounds();
        }

        /// <summary>An index on the table whose leading columns are the given ones.</summary>
        SqliteFile.SchemaEntry FindIndex(string table, string[] cols)
        {
            foreach (var s in _db.Schema.Where(s => s.Type == "index" && string.Equals(s.Table, table, StringComparison.OrdinalIgnoreCase) && s.RootPage > 0))
            {
                List<string> ic;
                if (s.Sql != null)
                {
                    int a = s.Sql.IndexOf('('), b = s.Sql.LastIndexOf(')');
                    if (a < 0 || b <= a) continue;
                    ic = s.Sql.Substring(a + 1, b - a - 1).Split(',').Select(c => c.Trim().Split(' ')[0].Trim('"', '`', '[', ']').ToLowerInvariant()).ToList();
                }
                else
                {
                    // sqlite_autoindex_<table>_N: a PRIMARY KEY or UNIQUE constraint in the table's SQL.
                    var tsql = _db.Schema.FirstOrDefault(t => t.Type == "table" && t.Name == table)?.Sql ?? "";
                    var m = Regex.Match(tsql, @"(?:PRIMARY\s+KEY|UNIQUE)\s*\(([^)]*)\)", RegexOptions.IgnoreCase);
                    if (m.Success) ic = m.Groups[1].Value.Split(',').Select(c => c.Trim().Trim('"', '`', '[', ']').ToLowerInvariant()).ToList();
                    else
                    {
                        var col = SqliteFile.Columns(tsql).FirstOrDefault(c => c.decl.Contains("primary key") || c.decl.Contains("unique"));
                        ic = col.name == null ? new List<string>() : new List<string> { col.name };
                    }
                }
                if (ic.Count >= cols.Length && cols.Select((c, i) => ic[i] == c).All(x => x)) return s;
            }
            return null;
        }

        void ComputeBounds()
        {
            if (Metadata.TryGetValue("bounds", out var b))
            {
                var p = b.Split(',').Select(v => double.TryParse(v.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out double d) ? d : double.NaN).ToArray();
                if (p.Length == 4 && p.All(v => !double.IsNaN(v))) { _bounds = new[] { p[3], p[1], p[2], p[0] }; return; }
            }
            int z = MinZoom, n = 1 << z;
            var keys = _index.Keys.Where(k => (int)(k >> 58) == z).Select(k => ((int)((k >> 29) & 0x1FFFFFFF), (int)(k & 0x1FFFFFFF))).ToList();
            if (keys.Count == 0) return;
            int xMin = keys.Min(k => k.Item1), xMax = keys.Max(k => k.Item1);
            int yMin = n - 1 - keys.Max(k => k.Item2), yMax = n - 1 - keys.Min(k => k.Item2);
            WebMercator.FromPixel(xMin * 256.0, yMin * 256.0, z, out double north, out double west);
            WebMercator.FromPixel((xMax + 1) * 256.0, (yMax + 1) * 256.0, z, out double south, out double east);
            _bounds = new[] { north, south, east, west };
        }

        public override double[] Bounds => _bounds;

        /// <summary>The raw bytes of a tile in XYZ numbering, or null.</summary>
        public byte[] TileBytes(int z, int x, int y)
        {
            int row = (1 << z) - 1 - y; // MBTiles rows are TMS
            if (!_index.TryGetValue(Key(z, x, row), out var loc)) return null;
            var rec = _db.Row(loc.root, loc.rowid);
            return rec != null && rec.Length > _dataColumn ? rec[_dataColumn] as byte[] : null;
        }

        protected override Bitmap GetTile(int z, int x, int y)
        {
            string key = z + "/" + x + "/" + y;
            if (_cache.TryGet(key, out var bmp)) return bmp;
            byte[] data = null;
            try { data = TileBytes(z, x, y); } catch (Exception) { }
            bmp = data == null ? null : TileCache.Decode(data);
            _cache.Put(key, bmp);
            return bmp;
        }

        public override void Dispose() { _cache.Dispose(); _db.Dispose(); }
    }
}
