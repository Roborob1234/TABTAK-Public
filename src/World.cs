using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.IO.Compression;
using System.Text;

namespace ArmaTakMap
{
    /// <summary>
    /// The world basemap drawn behind the imagery at every zoom, offline: land, lakes, country borders and
    /// country/place names from Natural Earth (public domain), packed by tools/basemap/pack.py.
    /// </summary>
    public class WorldLayer
    {
        public static readonly Color Water = Color.FromArgb(22, 38, 54);
        public static readonly Color Land = Color.FromArgb(50, 56, 50);
        public static readonly Color Coast = Color.FromArgb(88, 104, 112);
        public static readonly Color BorderColor = Color.FromArgb(150, 140, 150);

        // Rings in Web Mercator pixels at zoom 0 (0..256), with their boxes for culling.
        class Ring { public float[] X, Y; public RectangleF Box; }
        public class Label { public int Kind, MinZoom; public double Lat, Lon; public string Name; }

        readonly List<Ring> _land = new List<Ring>(), _lakes = new List<Ring>(), _borders = new List<Ring>();
        public readonly List<Label> Labels = new List<Label>();
        public int LandRings => _land.Count;
        public int BorderLines => _borders.Count;

        static WorldLayer _shared;
        static readonly object _lock = new object();
        public static WorldLayer Shared { get { lock (_lock) return _shared ?? (_shared = Load()); } }

        static WorldLayer Load()
        {
            var w = new WorldLayer();
            using (var s = typeof(WorldLayer).Assembly.GetManifestResourceStream("ArmaTakMap.world.bin"))
            {
                if (s == null) return w;
                var magic = new byte[5]; s.Read(magic, 0, 5);
                if (Encoding.ASCII.GetString(magic) != "TWLD1") return w;
                using (var d = new DeflateStream(s, CompressionMode.Decompress))
                using (var ms = new MemoryStream())
                {
                    d.CopyTo(ms);
                    var b = ms.ToArray(); int p = 0;
                    ReadRings(b, ref p, w._land); ReadRings(b, ref p, w._lakes); ReadRings(b, ref p, w._borders);
                    int n = (int)UVar(b, ref p);
                    for (int i = 0; i < n; i++)
                    {
                        var l = new Label { Kind = b[p++], MinZoom = b[p++] };
                        l.Lat = Var(b, ref p) / 1e4; l.Lon = Var(b, ref p) / 1e4;
                        int len = (int)UVar(b, ref p); l.Name = Encoding.UTF8.GetString(b, p, len); p += len;
                        w.Labels.Add(l);
                    }
                    w.Labels.Sort((a, c) => a.Kind != c.Kind ? a.Kind.CompareTo(c.Kind) : a.MinZoom.CompareTo(c.MinZoom)); // important first
                }
            }
            return w;
        }

        static ulong UVar(byte[] b, ref int p) { ulong v = 0; int sh = 0; while (true) { byte c = b[p++]; v |= (ulong)(c & 0x7f) << sh; if (c < 0x80) return v; sh += 7; } }
        static long Var(byte[] b, ref int p) { ulong u = UVar(b, ref p); return (long)(u >> 1) ^ -(long)(u & 1); }

        static void ReadRings(byte[] b, ref int p, List<Ring> into)
        {
            int n = (int)UVar(b, ref p);
            for (int i = 0; i < n; i++)
            {
                int m = (int)UVar(b, ref p);
                var r = new Ring { X = new float[m], Y = new float[m] };
                long lat = 0, lon = 0;
                float x0 = float.MaxValue, y0 = float.MaxValue, x1 = float.MinValue, y1 = float.MinValue;
                for (int k = 0; k < m; k++)
                {
                    lat += Var(b, ref p); lon += Var(b, ref p);
                    WebMercator.ToPixel(Math.Max(-85.05, Math.Min(85.05, lat / 1e4)), lon / 1e4, 0, out double x, out double y);
                    r.X[k] = (float)x; r.Y[k] = (float)y;
                    x0 = Math.Min(x0, r.X[k]); y0 = Math.Min(y0, r.Y[k]); x1 = Math.Max(x1, r.X[k]); y1 = Math.Max(y1, r.Y[k]);
                }
                r.Box = RectangleF.FromLTRB(x0, y0, x1, y1);
                into.Add(r);
            }
        }

        public void Draw(Graphics g, Viewport vp, float dpi)
        {
            double scale = Math.Pow(2, vp.Zoom);
            WebMercator.ToPixel(vp.CenterLat, vp.CenterLon, 0, out double cx, out double cy);
            double left = cx - vp.Width / 2.0 / scale, top = cy - vp.Height / 2.0 / scale;
            var view = new RectangleF((float)left, (float)top, (float)(vp.Width / scale), (float)(vp.Height / scale));
            var st = g.Save();
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using (var water = new SolidBrush(Water)) g.FillRectangle(water, 0, 0, vp.Width, vp.Height);
            // The world repeats east and west when zoomed far out.
            int k0 = (int)Math.Floor(view.Left / 256), k1 = (int)Math.Floor(view.Right / 256);
            for (int k = k0; k <= k1; k++)
            {
                float off = k * 256f;
                using (var land = new SolidBrush(Land)) using (var coast = new Pen(Coast, 1f * dpi))
                    Each(_land, view, off, scale, left, top, pts => { g.FillPolygon(land, pts); g.DrawPolygon(coast, pts); });
                using (var water = new SolidBrush(Water)) using (var coast = new Pen(Coast, 1f * dpi))
                    Each(_lakes, view, off, scale, left, top, pts => { g.FillPolygon(water, pts); g.DrawPolygon(coast, pts); });
                using (var border = new Pen(BorderColor, 1.2f * dpi) { DashStyle = DashStyle.Dash })
                    Each(_borders, view, off, scale, left, top, pts => g.DrawLines(border, pts));
            }
            DrawLabels(g, vp, dpi);
            g.Restore(st);
        }

        static void Each(List<Ring> rings, RectangleF view, float off, double scale, double left, double top, Action<PointF[]> draw)
        {
            var buf = new List<PointF>(1024);
            foreach (var r in rings)
            {
                var box = r.Box; box.Offset(off, 0);
                if (!box.IntersectsWith(view)) continue;
                if (box.Width * scale < 1.5 && box.Height * scale < 1.5) continue; // smaller than a pixel
                buf.Clear();
                float lx = float.NaN, ly = float.NaN;
                for (int i = 0; i < r.X.Length; i++)
                {
                    float x = (float)((r.X[i] + off - left) * scale), y = (float)((r.Y[i] - top) * scale);
                    // Drop points within a pixel of the last one: a whole continent at zoom 2 is a few hundred points.
                    if (i > 0 && i < r.X.Length - 1 && Math.Abs(x - lx) < 0.8f && Math.Abs(y - ly) < 0.8f) continue;
                    buf.Add(new PointF(x, y)); lx = x; ly = y;
                }
                if (buf.Count >= 2) draw(buf.ToArray());
            }
        }

        void DrawLabels(Graphics g, Viewport vp, float dpi)
        {
            var taken = new List<RectangleF>();
            using (var cf = new Font("Segoe UI", 12 * dpi, FontStyle.Bold, GraphicsUnit.Pixel))
            using (var pf = new Font("Segoe UI", 11 * dpi, FontStyle.Regular, GraphicsUnit.Pixel))
            using (var cb = new SolidBrush(Color.FromArgb(170, 190, 200, 210)))
            using (var pb = new SolidBrush(Color.FromArgb(200, 215, 215, 205)))
            using (var dot = new SolidBrush(Color.FromArgb(200, 215, 215, 205)))
            {
                foreach (var l in Labels)
                {
                    bool country = l.Kind == 0;
                    if (country ? (vp.Zoom < l.MinZoom || vp.Zoom > 8) : (vp.Zoom < l.MinZoom || vp.Zoom > 14)) continue;
                    var p = vp.ToScreen(l.Lat, l.Lon);
                    if (p.X < -100 || p.Y < -20 || p.X > vp.Width + 100 || p.Y > vp.Height + 20) continue;
                    string t = country ? l.Name.ToUpperInvariant() : l.Name;
                    var sz = g.MeasureString(t, country ? cf : pf);
                    var r = country ? new RectangleF(p.X - sz.Width / 2, p.Y - sz.Height / 2, sz.Width, sz.Height)
                                    : new RectangleF(p.X + 4 * dpi, p.Y - sz.Height / 2, sz.Width, sz.Height);
                    if (taken.Exists(q => q.IntersectsWith(r))) continue;
                    taken.Add(r);
                    if (!country) g.FillEllipse(dot, p.X - 2.5f * dpi, p.Y - 2.5f * dpi, 5 * dpi, 5 * dpi);
                    g.DrawString(t, country ? cf : pf, country ? cb : pb, r.X, r.Y);
                }
            }
        }
    }
}
