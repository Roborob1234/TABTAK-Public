using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;

namespace ArmaTakMap
{
    public enum Crs { Wgs84 = 4326, WebMercator = 3857 }

    /// <summary>Affine, north-up georeference: pixel (col,row) corner -> CRS coordinates.</summary>
    public class GeoRef
    {
        public double OriginX, OriginY;   // CRS coords of the top-left corner of pixel (0,0)
        public double PixelW, PixelH;     // CRS units per pixel; PixelH is negative for north-up
        public Crs Crs = Crs.Wgs84;

        public void PixelToLatLon(double col, double row, out double lat, out double lon)
        {
            double x = OriginX + col * PixelW, y = OriginY + row * PixelH;
            if (Crs == Crs.WebMercator) WebMercator.MetersToLatLon(x, y, out lat, out lon);
            else { lat = y; lon = x; }
        }

        public void LatLonToPixel(double lat, double lon, out double col, out double row)
        {
            double x = lon, y = lat;
            if (Crs == Crs.WebMercator) WebMercator.LatLonToMeters(lat, lon, out x, out y);
            col = (x - OriginX) / PixelW;
            row = (y - OriginY) / PixelH;
        }

        /// <summary>Guesses the CRS from the size of the numbers: degrees fit in +-180.</summary>
        public static Crs GuessCrs(double x, double y)
            => Math.Abs(x) <= 180 && Math.Abs(y) <= 90 ? Crs.Wgs84 : Crs.WebMercator;

        /// <summary>Reads an ESRI world file (.tfw/.jgw/.pgw/.wld ...). Rotation terms must be zero.</summary>
        public static GeoRef FromWorldFile(string path)
        {
            var v = File.ReadAllLines(path).Where(l => l.Trim().Length > 0)
                .Select(l => double.Parse(l.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture)).ToArray();
            if (v.Length < 6) throw new InvalidDataException("World file needs 6 numbers: " + path);
            if (Math.Abs(v[1]) > 1e-12 || Math.Abs(v[2]) > 1e-12)
                throw new InvalidDataException("Rotated world files are not supported: " + path);
            // World files give the centre of the top-left pixel.
            var g = new GeoRef { PixelW = v[0], PixelH = v[3], OriginX = v[4] - v[0] / 2, OriginY = v[5] - v[3] / 2 };
            g.Crs = GuessCrs(v[4], v[5]);
            return g;
        }

        /// <summary>Reads a simple "north=.. south=.. east=.. west=.." bounds file (degrees).</summary>
        public static GeoRef FromBoundsFile(string path, int width, int height)
        {
            var d = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
            foreach (var line in File.ReadAllLines(path))
            {
                var parts = line.Split(new[] { '=', ':' }, 2);
                if (parts.Length == 2 && double.TryParse(parts[1].Trim().TrimEnd(','), NumberStyles.Float, CultureInfo.InvariantCulture, out double val))
                    d[parts[0].Trim().Trim('"')] = val;
            }
            if (!d.TryGetValue("north", out double n) || !d.TryGetValue("south", out double s) ||
                !d.TryGetValue("east", out double e) || !d.TryGetValue("west", out double w))
                throw new InvalidDataException("Bounds file needs north, south, east and west: " + path);
            return new GeoRef { OriginX = w, OriginY = n, PixelW = (e - w) / width, PixelH = (s - n) / height, Crs = Crs.Wgs84 };
        }

        /// <summary>Finds a world file or bounds file next to an image. Returns null when there is none.</summary>
        public static GeoRef FindSidecar(string imagePath, int width, int height)
        {
            string dir = Path.GetDirectoryName(imagePath), stem = Path.GetFileNameWithoutExtension(imagePath);
            string ext = Path.GetExtension(imagePath).TrimStart('.').ToLowerInvariant();
            var worldExts = new List<string> { "wld" };
            if (ext.Length >= 2) worldExts.Insert(0, $"{ext[0]}{ext[ext.Length - 1]}w");
            worldExts.Insert(0, ext + "w");
            foreach (var we in worldExts.Distinct())
            {
                string p = Path.Combine(dir, stem + "." + we);
                if (File.Exists(p)) return FromWorldFile(p);
            }
            foreach (var b in new[] { imagePath + ".bounds", Path.Combine(dir, stem + ".bounds"), Path.Combine(dir, stem + ".bounds.txt") })
                if (File.Exists(b)) return FromBoundsFile(b, width, height);
            return null;
        }
    }

    /// <summary>
    /// Minimal GeoTIFF reader: strips or tiles, uncompressed / LZW / Deflate, horizontal predictor,
    /// 8/16/32-bit integer or 32/64-bit float samples. Georeferencing from ModelTiepoint + ModelPixelScale
    /// (or ModelTransformation without rotation) in EPSG:4326 or EPSG:3857.
    /// </summary>
    public class GeoTiff
    {
        public int Width, Height, SamplesPerPixel = 1, BitsPerSample = 8, SampleFormat = 1, Compression = 1, Predictor = 1;
        public int TileWidth, TileHeight, RowsPerStrip;
        public long[] Offsets, ByteCounts;
        public GeoRef GeoRef;
        public double? NoData;
        public string CrsNote = "";
        bool _le;
        byte[] _b;

        public static GeoTiff Open(string path, bool readPixels = true)
        {
            var t = new GeoTiff();
            t._b = File.ReadAllBytes(path);
            t.ParseHeader();
            if (!readPixels) t._b = null;
            return t;
        }

        ushort U16(long o) => _le ? (ushort)(_b[o] | _b[o + 1] << 8) : (ushort)(_b[o] << 8 | _b[o + 1]);
        uint U32(long o) => _le ? (uint)(_b[o] | _b[o + 1] << 8 | _b[o + 2] << 16 | _b[o + 3] << 24)
                                : (uint)(_b[o] << 24 | _b[o + 1] << 16 | _b[o + 2] << 8 | _b[o + 3]);
        ulong U64(long o) => _le ? (ulong)U32(o) | (ulong)U32(o + 4) << 32 : (ulong)U32(o) << 32 | U32(o + 4);
        double F64(long o) => BitConverter.Int64BitsToDouble((long)U64(o));

        void ParseHeader()
        {
            if (_b.Length < 8) throw new InvalidDataException("Not a TIFF file");
            if (_b[0] == 'I' && _b[1] == 'I') _le = true;
            else if (_b[0] == 'M' && _b[1] == 'M') _le = false;
            else throw new InvalidDataException("Not a TIFF file");
            int magic = U16(2);
            bool big = magic == 43;
            if (magic != 42 && !big) throw new InvalidDataException("Not a TIFF file");
            long ifd = big ? (long)U64(8) : U32(4);
            long count = big ? (long)U64(ifd) : U16(ifd);
            long p = ifd + (big ? 8 : 2);
            int entrySize = big ? 20 : 12;
            double[] scale = null, tie = null, xform = null;
            ushort[] geoKeys = null;
            for (long i = 0; i < count; i++, p += entrySize)
            {
                int tag = U16(p), type = U16(p + 2);
                long n = big ? (long)U64(p + 4) : U32(p + 4);
                int ts = TypeSize(type);
                long dataOff = n * ts <= (big ? 8 : 4) ? p + (big ? 12 : 8) : (big ? (long)U64(p + 12) : U32(p + 8));
                long[] Ints() { var a = new long[n]; for (long k = 0; k < n; k++) a[k] = ReadInt(type, dataOff + k * ts); return a; }
                double[] Doubles() { var a = new double[n]; for (long k = 0; k < n; k++) a[k] = type == 12 ? F64(dataOff + k * 8) : ReadInt(type, dataOff + k * ts); return a; }
                switch (tag)
                {
                    case 256: Width = (int)Ints()[0]; break;
                    case 257: Height = (int)Ints()[0]; break;
                    case 258: BitsPerSample = (int)Ints()[0]; break;
                    case 259: Compression = (int)Ints()[0]; break;
                    case 273: case 324: Offsets = Ints(); break;
                    case 277: SamplesPerPixel = (int)Ints()[0]; break;
                    case 278: RowsPerStrip = (int)Ints()[0]; break;
                    case 279: case 325: ByteCounts = Ints(); break;
                    case 317: Predictor = (int)Ints()[0]; break;
                    case 322: TileWidth = (int)Ints()[0]; break;
                    case 323: TileHeight = (int)Ints()[0]; break;
                    case 339: SampleFormat = (int)Ints()[0]; break;
                    case 33550: scale = Doubles(); break;
                    case 33922: tie = Doubles(); break;
                    case 34264: xform = Doubles(); break;
                    case 34735: geoKeys = Ints().Select(x => (ushort)x).ToArray(); break;
                    case 42113:
                        var s = System.Text.Encoding.ASCII.GetString(_b, (int)dataOff, (int)n).Trim('\0', ' ');
                        if (double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out double nd)) NoData = nd;
                        break;
                }
            }
            if (RowsPerStrip == 0) RowsPerStrip = Height;

            // Georeferencing.
            GeoRef g = null;
            if (scale != null && tie != null && tie.Length >= 6)
                g = new GeoRef { PixelW = scale[0], PixelH = -scale[1], OriginX = tie[3] - tie[0] * scale[0], OriginY = tie[4] + tie[1] * scale[1] };
            else if (xform != null && xform.Length >= 16 && Math.Abs(xform[1]) < 1e-12 && Math.Abs(xform[4]) < 1e-12)
                g = new GeoRef { PixelW = xform[0], PixelH = xform[5], OriginX = xform[3], OriginY = xform[7] };
            if (g != null)
            {
                int modelType = 0, rasterType = 1, epsg = 0;
                if (geoKeys != null && geoKeys.Length >= 4)
                {
                    for (int k = 4; k + 3 < geoKeys.Length; k += 4)
                    {
                        int id = geoKeys[k], loc = geoKeys[k + 1], val = geoKeys[k + 3];
                        if (loc != 0) continue;
                        if (id == 1024) modelType = val;
                        else if (id == 1025) rasterType = val;
                        else if (id == 3072) epsg = val;
                        else if (id == 2048 && epsg == 0) epsg = val;
                    }
                }
                if (rasterType == 2) { g.OriginX -= g.PixelW / 2; g.OriginY -= g.PixelH / 2; } // PixelIsPoint
                if (modelType == 2 || epsg == 4326 || epsg == 4258) g.Crs = Crs.Wgs84;
                else if (epsg == 3857 || epsg == 900913 || epsg == 3785 || epsg == 102100) g.Crs = Crs.WebMercator;
                else
                {
                    g.Crs = GeoRef.GuessCrs(g.OriginX, g.OriginY);
                    if (epsg != 0 && epsg != 32767)
                        CrsNote = $"EPSG:{epsg} is not supported; treated as {(g.Crs == Crs.Wgs84 ? "EPSG:4326" : "EPSG:3857")}. Reproject with gdalwarp -t_srs EPSG:4326 if it lands in the wrong place.";
                }
                GeoRef = g;
            }
        }

        static int TypeSize(int type)
        {
            switch (type) { case 3: case 8: return 2; case 4: case 9: case 11: return 4; case 5: case 10: case 12: case 16: case 17: case 18: return 8; default: return 1; }
        }

        long ReadInt(int type, long o)
        {
            switch (type)
            {
                case 3: case 8: return U16(o);
                case 4: case 9: case 13: return U32(o);
                case 16: case 17: case 18: return (long)U64(o);
                default: return _b[o];
            }
        }

        /// <summary>Reads band 0 as floats (row-major). Intended for elevation rasters.</summary>
        public float[] ReadBand0()
        {
            if (_b == null) throw new InvalidOperationException("Opened without pixels");
            if (Offsets == null || ByteCounts == null) throw new InvalidDataException("TIFF has no image data");
            if (Predictor == 3) throw new InvalidDataException("Floating-point predictor is not supported. Re-save with: gdal_translate -co COMPRESS=DEFLATE -co PREDICTOR=1 in.tif out.tif");
            int bps = BitsPerSample / 8, spp = SamplesPerPixel;
            var outp = new float[(long)Width * Height];
            bool tiled = TileWidth > 0 && TileHeight > 0;
            int cw = tiled ? TileWidth : Width, ch = tiled ? TileHeight : RowsPerStrip;
            int across = tiled ? (Width + cw - 1) / cw : 1;
            for (int ci = 0; ci < Offsets.Length; ci++)
            {
                byte[] raw = Decompress(ci, cw * ch * bps * spp);
                if (Predictor == 2) UndoHorizontalPredictor(raw, cw, ch, bps, spp);
                int x0 = tiled ? (ci % across) * cw : 0, y0 = tiled ? (ci / across) * ch : ci * ch;
                for (int r = 0; r < ch; r++)
                {
                    int y = y0 + r; if (y >= Height) break;
                    for (int c = 0; c < cw; c++)
                    {
                        int x = x0 + c; if (x >= Width) break;
                        long o = ((long)r * cw + c) * bps * spp;
                        if (o + bps > raw.Length) break;
                        outp[(long)y * Width + x] = Sample(raw, o);
                    }
                }
            }
            return outp;
        }

        float Sample(byte[] a, long o)
        {
            uint u = 0;
            int bps = BitsPerSample / 8;
            if (_le) for (int i = bps - 1; i >= 0; i--) u = u << 8 | a[o + i];
            else for (int i = 0; i < bps; i++) u = u << 8 | a[o + i];
            if (SampleFormat == 3)
            {
                if (bps == 4) return BitConverter.ToSingle(BitConverter.GetBytes(u), 0);
                ulong v = 0;
                if (_le) for (int i = 7; i >= 0; i--) v = v << 8 | a[o + i]; else for (int i = 0; i < 8; i++) v = v << 8 | a[o + i];
                return (float)BitConverter.Int64BitsToDouble((long)v);
            }
            if (SampleFormat == 2)
            {
                if (bps == 1) return (sbyte)u;
                if (bps == 2) return (short)u;
                return (int)u;
            }
            return u;
        }

        static void UndoHorizontalPredictor(byte[] raw, int w, int h, int bps, int spp)
        {
            // Integer horizontal differencing (little or big endian handled for 8/16-bit, the common DEM cases).
            int stride = w * bps * spp;
            for (int r = 0; r < h; r++)
            {
                int rowStart = r * stride;
                if (rowStart + stride > raw.Length) break;
                if (bps == 1)
                    for (int i = spp; i < w * spp; i++) raw[rowStart + i] = (byte)(raw[rowStart + i] + raw[rowStart + i - spp]);
                else if (bps == 2)
                    for (int i = spp; i < w * spp; i++)
                    {
                        int o = rowStart + i * 2, p = o - spp * 2;
                        int v = (raw[o] | raw[o + 1] << 8) + (raw[p] | raw[p + 1] << 8);
                        raw[o] = (byte)v; raw[o + 1] = (byte)(v >> 8);
                    }
                else if (bps == 4)
                    for (int i = spp; i < w * spp; i++)
                    {
                        int o = rowStart + i * 4, p = o - spp * 4;
                        uint v = BitConverter.ToUInt32(raw, o) + BitConverter.ToUInt32(raw, p);
                        var bytes = BitConverter.GetBytes(v); Buffer.BlockCopy(bytes, 0, raw, o, 4);
                    }
            }
        }

        byte[] Decompress(int chunk, int expected)
        {
            int off = (int)Offsets[chunk], len = (int)ByteCounts[chunk];
            if (len == 0) return new byte[expected];
            switch (Compression)
            {
                case 1:
                    var a = new byte[Math.Max(expected, len)];
                    Buffer.BlockCopy(_b, off, a, 0, Math.Min(len, _b.Length - off));
                    return a;
                case 8: case 32946:
                    using (var ms = new MemoryStream(_b, off + 2, len - 2)) // skip zlib header
                    using (var ds = new DeflateStream(ms, CompressionMode.Decompress))
                    {
                        var res = new byte[expected];
                        int read = 0, n;
                        while (read < expected && (n = ds.Read(res, read, expected - read)) > 0) read += n;
                        return res;
                    }
                case 5:
                    return Lzw(off, len, expected);
                default:
                    throw new InvalidDataException($"TIFF compression {Compression} is not supported. Re-save with: gdal_translate -co COMPRESS=DEFLATE in.tif out.tif");
            }
        }

        byte[] Lzw(int off, int len, int expected)
        {
            var output = new List<byte>(expected);
            var table = new List<byte[]>(4096);
            void Reset() { table.Clear(); for (int i = 0; i < 256; i++) table.Add(new[] { (byte)i }); table.Add(null); table.Add(null); }
            Reset();
            int bitPos = 0, codeLen = 9; long totalBits = (long)len * 8;
            byte[] prev = null;
            while (bitPos + codeLen <= totalBits)
            {
                int code = 0;
                for (int i = 0; i < codeLen; i++)
                {
                    int bit = (_b[off + ((bitPos + i) >> 3)] >> (7 - ((bitPos + i) & 7))) & 1;
                    code = code << 1 | bit;
                }
                bitPos += codeLen;
                if (code == 257) break;
                if (code == 256) { Reset(); codeLen = 9; prev = null; continue; }
                byte[] entry;
                if (code < table.Count && table[code] != null) entry = table[code];
                else if (prev != null) { entry = new byte[prev.Length + 1]; Buffer.BlockCopy(prev, 0, entry, 0, prev.Length); entry[prev.Length] = prev[0]; }
                else break;
                output.AddRange(entry);
                if (prev != null)
                {
                    var ne = new byte[prev.Length + 1]; Buffer.BlockCopy(prev, 0, ne, 0, prev.Length); ne[prev.Length] = entry[0];
                    table.Add(ne);
                }
                prev = entry;
                if (table.Count + 1 >= (1 << codeLen) && codeLen < 12) codeLen++;
            }
            var res = output.ToArray();
            if (res.Length < expected) Array.Resize(ref res, expected);
            return res;
        }
    }

    /// <summary>An elevation grid in metres with its georeference.</summary>
    public class ElevationGrid
    {
        public int Width, Height;
        public float[] Data;
        public GeoRef GeoRef;
        public float NoData = float.NaN;
        public float Min, Max;
        public string Note = "";

        public static ElevationGrid Load(string path)
        {
            string ext = Path.GetExtension(path).ToLowerInvariant();
            if (path == BuiltIn) return LoadBuiltIn() ?? throw new InvalidDataException("This build has no built-in elevation.");
            ElevationGrid g = ext == ".asc" || ext == ".txt" ? LoadAsc(path)
                : ext == ".dt0" || ext == ".dt1" || ext == ".dt2" ? LoadDted(File.ReadAllBytes(path))
                : LoadTiff(path);
            g.ComputeRange();
            return g;
        }

        /// <summary>The Elevation= value for the Salkhad DTED built into TABTAK (Rob, v0.8.8).</summary>
        public const string BuiltIn = "builtin";
        public const string BuiltInName = "Salkhad DTED (built in)";

        /// <summary>False in a public build (PublicRelease), which carries no built-in DTED.</summary>
        public static bool HasBuiltIn => typeof(ElevationGrid).Assembly.GetManifestResourceInfo("ArmaTakMap.salkhad-n32.dt2.gz") != null;

        /// <summary>Salkhad DTED level 2 (tile e036/n32), gzipped in the EXE. Null if this build has none.</summary>
        public static ElevationGrid LoadBuiltIn()
        {
            using (var s = typeof(ElevationGrid).Assembly.GetManifestResourceStream("ArmaTakMap.salkhad-n32.dt2.gz"))
            {
                if (s == null) return null;
                using (var z = new System.IO.Compression.GZipStream(s, System.IO.Compression.CompressionMode.Decompress))
                using (var ms = new MemoryStream())
                {
                    z.CopyTo(ms);
                    var g = LoadDted(ms.ToArray());
                    g.ComputeRange();
                    return g;
                }
            }
        }

        /// <summary>
        /// DTED level 0/1/2 (MIL-PRF-89020): heights in metres above mean sea level on a regular lat/lon grid.
        /// Records are longitude columns from west to east, each listing posts from south to north, as signed
        /// magnitude 16-bit values (-32767 = void). The grid is cropped to the area that has data.
        /// </summary>
        public static ElevationGrid LoadDted(byte[] d)
        {
            if (d.Length < 3428 || Encoding.ASCII.GetString(d, 0, 3) != "UHL")
                throw new InvalidDataException("Not a DTED file (no UHL header).");
            string uhl = Encoding.ASCII.GetString(d, 0, 80);
            double Dms(string s)
            {
                // DDDMMSSH: degrees, minutes, seconds, hemisphere
                double v = int.Parse(s.Substring(0, 3)) + int.Parse(s.Substring(3, 2)) / 60.0 + int.Parse(s.Substring(5, 2)) / 3600.0;
                return s[7] == 'W' || s[7] == 'S' ? -v : v;
            }
            double lon0 = Dms(uhl.Substring(4, 8)), lat0 = Dms(uhl.Substring(12, 8));
            double dLon = int.Parse(uhl.Substring(20, 4)) / 36000.0, dLat = int.Parse(uhl.Substring(24, 4)) / 36000.0;
            int nLon = int.Parse(uhl.Substring(47, 4)), nLat = int.Parse(uhl.Substring(51, 4));
            int off = 80 + 648 + 2700, rec = 8 + nLat * 2 + 4;
            if (d.Length < off + (long)nLon * rec) throw new InvalidDataException("The DTED file is shorter than its header says.");
            short V(int c, int r)
            {
                int i = off + c * rec + 8 + r * 2;
                int x = (d[i] << 8) | d[i + 1];
                return (short)((x & 0x8000) != 0 ? -(x & 0x7FFF) : x);
            }
            // Bounding box of real data, so a tile that is mostly void stays small.
            int c0 = nLon, c1 = -1, r0 = nLat, r1 = -1;
            for (int c = 0; c < nLon; c++)
                for (int r = 0; r < nLat; r++)
                    if (V(c, r) != -32767) { if (c < c0) c0 = c; if (c > c1) c1 = c; if (r < r0) r0 = r; if (r > r1) r1 = r; }
            if (c1 < 0) throw new InvalidDataException("The DTED file has no heights (all void).");
            int w = c1 - c0 + 1, h = r1 - r0 + 1;
            var data = new float[(long)w * h];
            for (int c = c0; c <= c1; c++)
                for (int r = r0; r <= r1; r++)
                {
                    short v = V(c, r);
                    data[(long)(r1 - r) * w + (c - c0)] = v == -32767 ? float.NaN : v;   // row 0 is the north edge
                }
            return new ElevationGrid
            {
                Width = w, Height = h, Data = data,
                // Posts sit on whole arc-second positions: the pixel centred on post (c, r) spans half a spacing each way.
                GeoRef = new GeoRef { OriginX = lon0 + (c0 - 0.5) * dLon, OriginY = lat0 + (r1 + 0.5) * dLat, PixelW = dLon, PixelH = -dLat, Crs = Crs.Wgs84 },
                Note = "DTED heights are above mean sea level.",
            };
        }

        static ElevationGrid LoadTiff(string path)
        {
            var t = GeoTiff.Open(path);
            var geo = t.GeoRef ?? GeoRef.FindSidecar(path, t.Width, t.Height)
                ?? throw new InvalidDataException("The elevation file has no georeferencing (GeoTIFF tags or a .tfw world file).");
            return new ElevationGrid
            {
                Width = t.Width, Height = t.Height, Data = t.ReadBand0(), GeoRef = geo,
                NoData = t.NoData.HasValue ? (float)t.NoData.Value : float.NaN, Note = t.CrsNote,
            };
        }

        /// <summary>ESRI ASCII grid, coordinates in degrees (or EPSG:3857 metres).</summary>
        static ElevationGrid LoadAsc(string path)
        {
            var header = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
            var values = new List<float>();
            foreach (var line in File.ReadLines(path))
            {
                var parts = line.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length == 0) continue;
                if (parts.Length == 2 && char.IsLetter(parts[0][0]))
                {
                    header[parts[0]] = double.Parse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture);
                    continue;
                }
                foreach (var p in parts) values.Add(float.Parse(p, NumberStyles.Float, CultureInfo.InvariantCulture));
            }
            int w = (int)header["ncols"], h = (int)header["nrows"];
            double cell = header.TryGetValue("cellsize", out var cs) ? cs : header["dx"];
            double cellY = header.TryGetValue("dy", out var dy) ? dy : cell;
            double x0 = header.TryGetValue("xllcorner", out var xc) ? xc : header["xllcenter"] - cell / 2;
            double y0 = header.TryGetValue("yllcorner", out var yc) ? yc : header["yllcenter"] - cellY / 2;
            var geo = new GeoRef { OriginX = x0, OriginY = y0 + h * cellY, PixelW = cell, PixelH = -cellY };
            geo.Crs = GeoRef.GuessCrs(x0, y0);
            if (values.Count < w * h) throw new InvalidDataException($"ASCII grid has {values.Count} values, expected {w * h}");
            return new ElevationGrid
            {
                Width = w, Height = h, Data = values.Take(w * h).ToArray(), GeoRef = geo,
                NoData = header.TryGetValue("nodata_value", out var nd) ? (float)nd : float.NaN,
            };
        }

        public bool IsValid(float v) => !float.IsNaN(v) && v != NoData && v > -1e6f && v < 1e6f;

        internal void ComputeRange()
        {
            Min = float.MaxValue; Max = float.MinValue;
            foreach (var v in Data) if (IsValid(v)) { if (v < Min) Min = v; if (v > Max) Max = v; }
            if (Min > Max) { Min = 0; Max = 0; }
        }

        public float At(int c, int r)
        {
            if (c < 0) c = 0; if (r < 0) r = 0; if (c >= Width) c = Width - 1; if (r >= Height) r = Height - 1;
            return Data[(long)r * Width + c];
        }

        /// <summary>Bilinear sample in metres, NaN outside the grid or on no-data.</summary>
        public double Sample(double lat, double lon)
        {
            GeoRef.LatLonToPixel(lat, lon, out double col, out double row);
            col -= 0.5; row -= 0.5; // pixel centres
            if (col < -0.5 || row < -0.5 || col > Width - 0.5 || row > Height - 0.5) return double.NaN;
            int c0 = (int)Math.Floor(col), r0 = (int)Math.Floor(row);
            double fx = col - c0, fy = row - r0;
            float a = At(c0, r0), b = At(c0 + 1, r0), c = At(c0, r0 + 1), d = At(c0 + 1, r0 + 1);
            if (!IsValid(a) || !IsValid(b) || !IsValid(c) || !IsValid(d))
            {
                float n = At((int)Math.Round(col), (int)Math.Round(row));
                return IsValid(n) ? n : double.NaN;
            }
            return (a * (1 - fx) + b * fx) * (1 - fy) + (c * (1 - fx) + d * fx) * fy;
        }

        public void Bounds(out double north, out double south, out double east, out double west)
        {
            GeoRef.PixelToLatLon(0, 0, out north, out west);
            GeoRef.PixelToLatLon(Width, Height, out south, out east);
        }

        /// <summary>
        /// Builds an ARGB relief image (hillshade, optionally tinted by height) at most maxSize pixels on a side.
        /// Returned row-major, same georeference scaled by the returned step.
        /// </summary>
        public int[] RenderRelief(int maxSize, bool tint, out int outW, out int outH, out int step)
        {
            step = Math.Max(1, (int)Math.Ceiling(Math.Max(Width, Height) / (double)maxSize));
            outW = (Width + step - 1) / step; outH = (Height + step - 1) / step;
            var px = new int[outW * outH];
            // Cell size in metres at the grid centre.
            GeoRef.PixelToLatLon(Width / 2.0, Height / 2.0, out double clat, out _);
            double cosLat = Math.Cos(clat * Math.PI / 180);
            double mx, my;
            if (GeoRef.Crs == Crs.Wgs84) { mx = Math.Abs(GeoRef.PixelW) * 111320 * cosLat; my = Math.Abs(GeoRef.PixelH) * 110574; }
            else { mx = Math.Abs(GeoRef.PixelW) * cosLat; my = Math.Abs(GeoRef.PixelH) * cosLat; }
            mx *= step; my *= step;
            double az = 315 * Math.PI / 180, alt = 45 * Math.PI / 180;
            double range = Math.Max(1, Max - Min);
            for (int y = 0; y < outH; y++)
                for (int x = 0; x < outW; x++)
                {
                    int c = x * step, r = y * step;
                    float z = At(c, r);
                    if (!IsValid(z)) { px[y * outW + x] = 0; continue; }
                    float zl = At(c - step, r), zr = At(c + step, r), zu = At(c, r - step), zd = At(c, r + step);
                    if (!IsValid(zl)) zl = z; if (!IsValid(zr)) zr = z; if (!IsValid(zu)) zu = z; if (!IsValid(zd)) zd = z;
                    double dzdx = (zr - zl) / (2 * mx), dzdy = (zd - zu) / (2 * my);
                    double slope = Math.Atan(Math.Sqrt(dzdx * dzdx + dzdy * dzdy));
                    double aspect = Math.Atan2(dzdy, -dzdx);
                    double shade = Math.Cos(alt) * Math.Cos(slope) + Math.Sin(alt) * Math.Sin(slope) * Math.Cos(az - Math.PI / 2 - aspect);
                    shade = Math.Max(0, Math.Min(1, shade));
                    if (tint)
                    {
                        double t = (z - Min) / range;
                        HeightColor(t, z <= 0, out double R, out double G, out double B);
                        double k = 0.45 + 0.75 * shade;
                        px[y * outW + x] = Argb(255, R * k, G * k, B * k);
                    }
                    else
                    {
                        // Shade-only overlay: dark where shadowed, transparent on lit slopes.
                        double dark = Math.Max(0, 0.75 - shade);
                        px[y * outW + x] = Argb((int)(dark * 220), 0, 0, 0);
                    }
                }
            return px;
        }

        static void HeightColor(double t, bool sea, out double r, out double g, out double b)
        {
            if (sea) { r = 120; g = 160; b = 200; return; }
            // green -> tan -> brown -> white
            var stops = new[] { (0.0, 110.0, 150.0, 90.0), (0.35, 190.0, 185.0, 120.0), (0.7, 160.0, 120.0, 85.0), (1.0, 245.0, 245.0, 240.0) };
            for (int i = 1; i < stops.Length; i++)
            {
                if (t <= stops[i].Item1 || i == stops.Length - 1)
                {
                    var a = stops[i - 1]; var bb = stops[i];
                    double f = Math.Max(0, Math.Min(1, (t - a.Item1) / (bb.Item1 - a.Item1)));
                    r = a.Item2 + (bb.Item2 - a.Item2) * f; g = a.Item3 + (bb.Item3 - a.Item3) * f; b = a.Item4 + (bb.Item4 - a.Item4) * f;
                    return;
                }
            }
            r = g = b = 200;
        }

        static int Argb(int a, double r, double g, double b)
        {
            int C(double v) => (int)Math.Max(0, Math.Min(255, v));
            return (C(a) << 24) | (C(r) << 16) | (C(g) << 8) | C(b);
        }
    }
}
