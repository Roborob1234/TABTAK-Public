using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;

namespace ArmaTakMap
{
    /// <summary>Where the map is looking, in Web Mercator.</summary>
    public class Viewport
    {
        public double CenterLat, CenterLon, Zoom = 3;
        public int Width, Height;

        public PointF ToScreen(double lat, double lon)
        {
            WebMercator.ToPixel(CenterLat, CenterLon, Zoom, out double cx, out double cy);
            WebMercator.ToPixel(lat, lon, Zoom, out double x, out double y);
            return new PointF((float)(x - cx + Width / 2.0), (float)(y - cy + Height / 2.0));
        }

        public void FromScreen(double sx, double sy, out double lat, out double lon)
        {
            WebMercator.ToPixel(CenterLat, CenterLon, Zoom, out double cx, out double cy);
            WebMercator.FromPixel(cx + sx - Width / 2.0, cy + sy - Height / 2.0, Zoom, out lat, out lon);
        }

        public double MetersPerPixel => WebMercator.MetersPerPixel(CenterLat, Zoom);
    }

    public interface IMapLayer : IDisposable
    {
        string Name { get; }
        bool Visible { get; set; }
        /// <summary>north, south, east, west in degrees, or null if unknown.</summary>
        double[] Bounds { get; }
        void Draw(Graphics g, Viewport vp);
    }

    /// <summary>Draws a north-up georeferenced bitmap, using a mip pyramid and strips for EPSG:4326 sources.</summary>
    public class GeoBitmapPainter : IDisposable
    {
        readonly List<Bitmap> _levels = new List<Bitmap>();
        readonly GeoRef _geo;
        readonly int _w, _h;

        public GeoBitmapPainter(Bitmap source, GeoRef geo)
        {
            _geo = geo; _w = source.Width; _h = source.Height;
            _levels.Add(source);
            var cur = source;
            while (cur.Width > 1024 || cur.Height > 1024)
            {
                var half = new Bitmap(Math.Max(1, cur.Width / 2), Math.Max(1, cur.Height / 2), PixelFormat.Format32bppPArgb);
                using (var g = Graphics.FromImage(half))
                {
                    g.InterpolationMode = InterpolationMode.HighQualityBilinear;
                    g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                    g.DrawImage(cur, new Rectangle(0, 0, half.Width, half.Height));
                }
                _levels.Add(half);
                cur = half;
            }
        }

        public double[] Bounds
        {
            get
            {
                _geo.PixelToLatLon(0, 0, out double n, out double w);
                _geo.PixelToLatLon(_w, _h, out double s, out double e);
                return new[] { n, s, e, w };
            }
        }

        public void Draw(Graphics g, Viewport vp, float opacity = 1f)
        {
            // How many screen pixels one source pixel covers, to choose a pyramid level.
            _geo.PixelToLatLon(_w / 2.0, _h / 2.0, out double la, out double lo);
            _geo.PixelToLatLon(_w / 2.0 + 1, _h / 2.0, out double la2, out double lo2);
            var p1 = vp.ToScreen(la, lo); var p2 = vp.ToScreen(la2, lo2);
            double scrPerSrc = Math.Max(1e-9, Math.Abs(p2.X - p1.X));
            int level = 0;
            while (level + 1 < _levels.Count && scrPerSrc * (1 << (level + 1)) <= 1.0) level++;
            var bmp = _levels[level];
            double k = (double)bmp.Width / _w;

            var screen = new RectangleF(0, 0, vp.Width, vp.Height);
            int strips = _geo.Crs == Crs.Wgs84 ? Math.Min(64, Math.Max(1, bmp.Height / 8)) : 1;
            ImageAttributes ia = null;
            if (opacity < 0.999f)
            {
                ia = new ImageAttributes();
                ia.SetColorMatrix(new ColorMatrix { Matrix33 = opacity });
            }
            g.InterpolationMode = scrPerSrc * (1 << level) > 1.5 ? InterpolationMode.NearestNeighbor : InterpolationMode.Bilinear;
            g.PixelOffsetMode = PixelOffsetMode.Half;
            for (int s = 0; s < strips; s++)
            {
                int r0 = bmp.Height * s / strips, r1 = bmp.Height * (s + 1) / strips;
                if (r1 <= r0) continue;
                _geo.PixelToLatLon(0, r0 / k, out double n, out double w);
                _geo.PixelToLatLon(_w, r1 / k, out double so, out double e);
                var a = vp.ToScreen(n, w); var b = vp.ToScreen(so, e);
                var dest = RectangleF.FromLTRB(a.X, a.Y, b.X, b.Y);
                if (!dest.IntersectsWith(screen)) continue;
                // Overlap strips by half a pixel so no seams show between them.
                var d = Rectangle.FromLTRB((int)Math.Floor(dest.Left), (int)Math.Floor(dest.Top), (int)Math.Ceiling(dest.Right), (int)Math.Ceiling(dest.Bottom) + 1);
                if (ia == null) g.DrawImage(bmp, d, 0, r0, bmp.Width, r1 - r0, GraphicsUnit.Pixel);
                else g.DrawImage(bmp, d, 0, r0, bmp.Width, r1 - r0, GraphicsUnit.Pixel, ia);
            }
            ia?.Dispose();
        }

        public void Dispose() { foreach (var b in _levels) b.Dispose(); _levels.Clear(); }
    }

    /// <summary>A single georeferenced image: GeoTIFF, or PNG/JPG/TIF with a world file or .bounds file.</summary>
    public class GeoImageLayer : IMapLayer
    {
        readonly GeoBitmapPainter _painter;
        public string Name { get; }
        public bool Visible { get; set; } = true;
        public string Note = "";

        public GeoImageLayer(string path)
        {
            Name = Path.GetFileName(path);
            Bitmap bmp;
            try { bmp = LoadBitmap(path); }
            catch (OutOfMemoryException) { throw new InvalidDataException("The image is too large to open in one piece. Cut it into a tile folder (for example with gdal2tiles.py --xyz) and open the folder instead."); }
            GeoRef geo = null;
            string ext = Path.GetExtension(path).ToLowerInvariant();
            if (ext == ".tif" || ext == ".tiff")
            {
                var t = GeoTiff.Open(path, readPixels: false);
                geo = t.GeoRef; Note = t.CrsNote;
            }
            geo = geo ?? GeoRef.FindSidecar(path, bmp.Width, bmp.Height);
            if (geo == null)
            {
                bmp.Dispose();
                throw new InvalidDataException("No georeferencing found. Put a world file (e.g. " + Path.GetFileNameWithoutExtension(path) +
                    ".pgw / .jgw / .tfw) or a " + Path.GetFileName(path) + ".bounds file (north=, south=, east=, west= in degrees) beside the image.");
            }
            _painter = new GeoBitmapPainter(bmp, geo);
        }

        static Bitmap LoadBitmap(string path)
        {
            using (var fs = File.OpenRead(path))
            using (var img = Image.FromStream(fs, false, false))
            {
                var b = new Bitmap(img.Width, img.Height, PixelFormat.Format32bppPArgb);
                using (var g = Graphics.FromImage(b)) g.DrawImage(img, new Rectangle(0, 0, img.Width, img.Height));
                return b;
            }
        }

        public double[] Bounds => _painter.Bounds;
        public void Draw(Graphics g, Viewport vp) { if (Visible) _painter.Draw(g, vp); }
        public void Dispose() => _painter.Dispose();
    }

    /// <summary>Common drawing for XYZ tile pyramids: picks a zoom level, draws tiles, falls back to parents.</summary>
    public abstract class TileLayerBase : IMapLayer
    {
        public string Name { get; protected set; }
        public bool Visible { get; set; } = true;
        public int MinZoom { get; protected set; }
        public int MaxZoom { get; protected set; }
        public Color? Background;
        /// <summary>Fill the view with Background first. Off while the world basemap is drawn underneath.</summary>
        public bool FillBackground = true;
        public abstract double[] Bounds { get; }

        /// <summary>The tile if it is available now, otherwise null (an online layer may fetch it meanwhile).</summary>
        protected abstract Bitmap GetTile(int z, int x, int y);

        /// <summary>Called once per draw with the tiles wanted, best first, so an online layer can order its downloads.</summary>
        protected virtual void BeginFrame() { }
        protected virtual void EndFrame() { }

        public virtual void Draw(Graphics g, Viewport vp)
        {
            if (!Visible) return;
            int tz = (int)Math.Round(vp.Zoom);
            if (tz < MinZoom && vp.Zoom < MinZoom - 3) return; // far out of range: too many tiles
            tz = Math.Max(MinZoom, Math.Min(MaxZoom, tz));
            double scale = Math.Pow(2, vp.Zoom - tz);
            WebMercator.ToPixel(vp.CenterLat, vp.CenterLon, tz, out double cx, out double cy);
            double left = cx - vp.Width / 2.0 / scale, top = cy - vp.Height / 2.0 / scale;
            int x0 = (int)Math.Floor(left / 256), y0 = (int)Math.Floor(top / 256);
            int x1 = (int)Math.Floor((left + vp.Width / scale) / 256), y1 = (int)Math.Floor((top + vp.Height / scale) / 256);
            if ((long)(x1 - x0 + 1) * (y1 - y0 + 1) > 600) return;
            if (Background.HasValue && FillBackground) using (var b = new SolidBrush(Background.Value)) g.FillRectangle(b, 0, 0, vp.Width, vp.Height);
            g.InterpolationMode = scale > 1.01 ? InterpolationMode.Bilinear : InterpolationMode.HighQualityBilinear;
            g.PixelOffsetMode = PixelOffsetMode.Half;
            float ts = (float)(256 * scale);
            int n = 1 << tz;
            // Centre tiles first, so downloads start where the user is looking.
            double mx = (x0 + x1) / 2.0, my = (y0 + y1) / 2.0;
            var order = new List<(int x, int y)>();
            for (int ty = y0; ty <= y1; ty++) for (int tx = x0; tx <= x1; tx++) order.Add((tx, ty));
            order.Sort((a, b) => ((a.x - mx) * (a.x - mx) + (a.y - my) * (a.y - my)).CompareTo((b.x - mx) * (b.x - mx) + (b.y - my) * (b.y - my)));
            BeginFrame();
            foreach (var (tx, ty) in order)
            {
                if (ty < 0 || ty >= n) continue;
                int wx = ((tx % n) + n) % n; // wrap the antimeridian
                var dest = new RectangleF((float)((tx * 256 - left) * scale), (float)((ty * 256 - top) * scale), ts + 0.5f, ts + 0.5f);
                var bmp = GetTile(tz, wx, ty);
                if (bmp != null) { g.DrawImage(bmp, dest); continue; }
                for (int up = 1; up <= 6 && tz - up >= MinZoom; up++)
                {
                    var parent = GetTile(tz - up, wx >> up, ty >> up);
                    if (parent == null) continue;
                    int span = 1 << up;
                    float sub = parent.Width / (float)span;
                    var src = new RectangleF((wx % span) * sub, (ty % span) * sub, sub, sub);
                    g.DrawImage(parent, dest, src, GraphicsUnit.Pixel);
                    break;
                }
            }
            EndFrame();
        }

        public abstract void Dispose();
    }

    /// <summary>A small LRU of decoded tiles. Null entries remember "not there".</summary>
    public class TileCache : IDisposable
    {
        readonly Dictionary<string, Bitmap> _map = new Dictionary<string, Bitmap>();
        readonly LinkedList<string> _lru = new LinkedList<string>();
        readonly int _size;
        readonly bool _disposeEvicted;
        readonly object _lock = new object();
        /// <param name="disposeEvicted">False when another thread fills the cache while the UI draws from it:
        /// an evicted tile may still be on screen, so the garbage collector frees it instead.</param>
        public TileCache(int size, bool disposeEvicted = true) { _size = size; _disposeEvicted = disposeEvicted; }

        public bool TryGet(string key, out Bitmap bmp)
        {
            lock (_lock)
            {
                if (!_map.TryGetValue(key, out bmp)) return false;
                _lru.Remove(key); _lru.AddFirst(key);
                return true;
            }
        }

        public void Put(string key, Bitmap bmp)
        {
            lock (_lock)
            {
                if (_map.TryGetValue(key, out var old)) { if (_disposeEvicted) old?.Dispose(); _lru.Remove(key); }
                _map[key] = bmp; _lru.AddFirst(key);
                while (_lru.Count > _size)
                {
                    var last = _lru.Last.Value; _lru.RemoveLast();
                    if (_disposeEvicted) _map[last]?.Dispose();
                    _map.Remove(last);
                }
            }
        }

        public void Dispose()
        {
            lock (_lock) { foreach (var b in _map.Values) b?.Dispose(); _map.Clear(); _lru.Clear(); }
        }

        /// <summary>
        /// Keeps the on-disk tile cache under maxBytes (security/performance review: it was never trimmed): deletes the
        /// least recently written tiles until it is at 80% of the limit. Run in the background at start.
        /// </summary>
        public static int TrimDisk(string root, long maxBytes)
        {
            int deleted = 0;
            try
            {
                if (!Directory.Exists(root) || maxBytes <= 0) return 0;
                var files = new DirectoryInfo(root).EnumerateFiles("*", SearchOption.AllDirectories).ToList();
                long total = files.Sum(f => f.Length);
                if (total <= maxBytes) return 0;
                long target = maxBytes * 8 / 10;
                foreach (var f in files.OrderBy(f => f.LastWriteTimeUtc))
                {
                    if (total <= target) break;
                    try { long len = f.Length; f.Delete(); total -= len; deleted++; } catch { }
                }
            }
            catch { }
            return deleted;
        }

        public static Bitmap Decode(byte[] data)
        {
            try
            {
                using (var ms = new MemoryStream(data))
                using (var img = Image.FromStream(ms, false, false))
                {
                    // Map tiles are 256 or 512 px (1024 for @2x): anything bigger is refused (security review S7).
                    if (img.Width > 1024 || img.Height > 1024) return null;
                    // Premultiplied ARGB is GDI+'s native format: tiles in it draw several times faster.
                    var b = new Bitmap(img.Width, img.Height, PixelFormat.Format32bppPArgb);
                    using (var g = Graphics.FromImage(b)) g.DrawImage(img, new Rectangle(0, 0, img.Width, img.Height));
                    return b;
                }
            }
            catch { return null; }
        }
    }

    /// <summary>A folder of slippy-map tiles: {z}/{x}/{y}.png|jpg (XYZ) or TMS (y flipped, e.g. older gdal2tiles).</summary>
    public class TileFolderLayer : TileLayerBase
    {
        readonly string _root;
        readonly string _ext;
        public readonly bool Tms;
        readonly TileCache _cache = new TileCache(400);
        double[] _bounds;

        public TileFolderLayer(string root, bool? tms)
        {
            _root = root;
            Name = Path.GetFileName(root.TrimEnd('\\', '/'));
            var zooms = Directory.GetDirectories(root).Select(Path.GetFileName)
                .Where(n => int.TryParse(n, out _)).Select(int.Parse).OrderBy(z => z).ToList();
            if (zooms.Count == 0) throw new InvalidDataException("No zoom-level folders (0, 1, 2 ...) in " + root);
            MinZoom = zooms.First(); MaxZoom = zooms.Last();
            var sample = Directory.EnumerateFiles(Path.Combine(root, MinZoom.ToString()), "*.*", SearchOption.AllDirectories)
                .FirstOrDefault(f => new[] { ".png", ".jpg", ".jpeg", ".bmp", ".gif" }.Contains(Path.GetExtension(f).ToLowerInvariant()))
                ?? throw new InvalidDataException("No PNG or JPG tiles found under " + root);
            _ext = Path.GetExtension(sample);
            Tms = tms ?? File.Exists(Path.Combine(root, "tilemapresource.xml"));
            ComputeBounds();
        }

        void ComputeBounds()
        {
            int z = MinZoom;
            var xs = Directory.GetDirectories(Path.Combine(_root, z.ToString())).Select(Path.GetFileName)
                .Where(n => int.TryParse(n, out _)).Select(int.Parse).ToList();
            if (xs.Count == 0) return;
            var ys = new List<int>();
            foreach (var x in xs)
                ys.AddRange(Directory.GetFiles(Path.Combine(_root, z.ToString(), x.ToString()))
                    .Select(Path.GetFileNameWithoutExtension).Where(n => int.TryParse(n, out _)).Select(int.Parse));
            if (ys.Count == 0) return;
            int n2 = 1 << z;
            int yMin = ys.Min(), yMax = ys.Max();
            if (Tms) { int a = n2 - 1 - yMax, b = n2 - 1 - yMin; yMin = a; yMax = b; }
            WebMercator.FromPixel(xs.Min() * 256.0, yMin * 256.0, z, out double north, out double west);
            WebMercator.FromPixel((xs.Max() + 1) * 256.0, (yMax + 1) * 256.0, z, out double south, out double east);
            _bounds = new[] { north, south, east, west };
        }

        public override double[] Bounds => _bounds;

        protected override Bitmap GetTile(int z, int x, int y)
        {
            int n = 1 << z;
            int fy = Tms ? n - 1 - y : y;
            string key = z + "/" + x + "/" + fy;
            if (_cache.TryGet(key, out var bmp)) return bmp;
            string path = Path.Combine(_root, z.ToString(), x.ToString(), fy + _ext);
            bmp = File.Exists(path) ? TileCache.Decode(File.ReadAllBytes(path)) : null;
            _cache.Put(key, bmp);
            return bmp;
        }

        public override void Dispose() => _cache.Dispose();
    }

    /// <summary>Elevation as shaded relief: tinted when there is no imagery, a shadow overlay when there is.</summary>
    public class ReliefLayer : IMapLayer
    {
        public readonly ElevationGrid Grid;
        GeoBitmapPainter _tinted, _shade;
        public string Name { get; }
        public bool Visible { get; set; } = true;
        public bool OverImagery = false;

        public ReliefLayer(string path) : this(ElevationGrid.Load(path), path == ElevationGrid.BuiltIn ? ElevationGrid.BuiltInName : Path.GetFileName(path)) { }

        public ReliefLayer(ElevationGrid grid, string name)
        {
            Name = name;
            Grid = grid;
            _tinted = Make(true);
            _shade = Make(false);
        }

        GeoBitmapPainter Make(bool tint)
        {
            var px = Grid.RenderRelief(4096, tint, out int w, out int h, out int step);
            var bmp = new Bitmap(w, h, PixelFormat.Format32bppArgb);
            var data = bmp.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
            for (int y = 0; y < h; y++) Marshal.Copy(px, y * w, data.Scan0 + y * data.Stride, w);
            bmp.UnlockBits(data);
            var geo = new GeoRef
            {
                OriginX = Grid.GeoRef.OriginX, OriginY = Grid.GeoRef.OriginY, Crs = Grid.GeoRef.Crs,
                PixelW = Grid.GeoRef.PixelW * Grid.Width / w, PixelH = Grid.GeoRef.PixelH * Grid.Height / h,
            };
            return new GeoBitmapPainter(bmp, geo);
        }

        public double[] Bounds => _tinted.Bounds;

        public void Draw(Graphics g, Viewport vp)
        {
            if (!Visible) return;
            if (OverImagery) _shade.Draw(g, vp);
            else _tinted.Draw(g, vp);
        }

        public void Dispose() { _tinted?.Dispose(); _shade?.Dispose(); }
    }
}
