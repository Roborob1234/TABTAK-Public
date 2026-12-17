using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Windows.Forms;

namespace ArmaTakMap
{
    /// <summary>Times map frames at several window sizes, with the basemap cached (0.9.6) and drawn directly
    /// (as before). Used by the release check and by "TABTAK.exe --bench" on a real PC.</summary>
    public static class Bench
    {
        public class Row { public Size Size; public double Direct, Cached; }

        static readonly MethodInfo Paint = typeof(MapView).GetMethod("OnPaint", BindingFlags.NonPublic | BindingFlags.Instance);

        public static void PaintInto(MapView m, Bitmap bmp)
        {
            using (var g = Graphics.FromImage(bmp))
                Paint.Invoke(m, new object[] { new PaintEventArgs(g, new Rectangle(0, 0, bmp.Width, bmp.Height)) });
        }

        /// <summary>For each size: ms per frame drawing the basemap every frame, then with the cache while the
        /// view follows a moving position a few pixels per frame.</summary>
        public static List<Row> Run(MapView m, IEnumerable<Size> sizes, int frames = 10)
        {
            var rows = new List<Row>();
            double lat0 = m.View.CenterLat, lon0 = m.View.CenterLon;
            foreach (var sz in sizes)
            {
                m.Size = sz;
                using (var bmp = new Bitmap(sz.Width, sz.Height, PixelFormat.Format32bppPArgb)) // the screen buffer's format
                {
                    m.View.CenterLat = lat0; m.View.CenterLon = lon0;
                    m.CacheBase = false;
                    double direct = Time(() => { Step(m); PaintInto(m, bmp); }, Math.Max(3, frames / 3));
                    m.View.CenterLat = lat0; m.View.CenterLon = lon0;
                    m.CacheBase = true;
                    double cached = Time(() => { Step(m); PaintInto(m, bmp); }, frames);
                    rows.Add(new Row { Size = sz, Direct = direct, Cached = cached });
                }
            }
            m.View.CenterLat = lat0; m.View.CenterLon = lon0;
            return rows;
        }

        static void Step(MapView m)
        {
            // About 3 px east and 1 px north, like following a moving player.
            double mpp = m.View.MetersPerPixel;
            m.View.CenterLon += 3 * mpp / (111320.0 * Math.Cos(m.View.CenterLat * Math.PI / 180));
            m.View.CenterLat += 1 * mpp / 111320.0;
        }

        static double Time(Action a, int n)
        {
            a(); // warm up (first draw loads tiles)
            var sw = Stopwatch.StartNew();
            for (int i = 0; i < n; i++) a();
            return sw.Elapsed.TotalMilliseconds / n;
        }

        public static string Format(IEnumerable<Row> rows) =>
            string.Join(Environment.NewLine, rows.Select(r => $"{r.Size.Width}x{r.Size.Height}: {r.Direct:0.0} ms a frame drawing the basemap each time (before 0.9.6), {r.Cached:0.0} ms with the cache ({r.Direct / Math.Max(0.01, r.Cached):0.0}x)"));

        /// <summary>TABTAK.exe --bench: the user's own imagery (MBTiles, tile folder or image) and the built-in
        /// Salkhad DTED, at 1024x640, 1920x1080 and 3840x2160. Writes bench.txt beside the EXE.</summary>
        public static int Cli(Settings settings)
        {
            var lines = new List<string> { "TABTAK " + Settings.AppVersion + " frame timing, " + DateTime.Now.ToString("yyyy-MM-dd HH:mm") };
            var m = new MapView { ShowWorld = true, ShowImageryOutline = true };
            IMapLayer img = null;
            try
            {
                string p = settings.Imagery ?? "";
                if (p.EndsWith(".mbtiles", StringComparison.OrdinalIgnoreCase) && File.Exists(p)) img = new MbTilesLayer(p);
                else if (Directory.Exists(p)) img = new TileFolderLayer(p, null);
                else if (p.EndsWith(".xml", StringComparison.OrdinalIgnoreCase) && File.Exists(p)) img = new OnlineTileLayer(p, Path.Combine(Settings.UserDir, "tilecache"));
                else if (File.Exists(p)) img = new GeoImageLayer(p);
            }
            catch (Exception ex) { lines.Add("imagery not loaded: " + ex.Message); }
            if (img != null) m.Layers.Add(img);
            lines.Add("imagery: " + (img?.Name ?? "none (the world map and hillshade are timed)"));
            var relief = new ReliefLayer(ElevationGrid.BuiltIn);
            m.Layers.Add(relief);
            var b = img?.Bounds;
            m.View.CenterLat = b != null ? (b[0] + b[1]) / 2 : 32.49; m.View.CenterLon = b != null ? (b[2] + b[3]) / 2 : 36.71;
            m.View.Zoom = img is TileLayerBase tl ? Math.Min(tl.MaxZoom, Math.Max(tl.MinZoom, 15)) + 0.4 : 14.4;
            if (img is OnlineTileLayer ol)
            {
                // Let the 4K view's tiles load from the tile cache (or download) before timing.
                m.Size = new Size(3840 + 1200, 2160 + 1200);
                using (var bmp = new Bitmap(m.Width, m.Height, PixelFormat.Format32bppPArgb))
                    for (var until = DateTime.UtcNow.AddSeconds(30); DateTime.UtcNow < until; System.Threading.Thread.Sleep(500))
                    { m.CacheBase = false; PaintInto(m, bmp); if (ol.Pending == 0 && !ol.Incomplete) break; }
                lines.Add($"online tiles: {ol.Downloaded} downloaded, {ol.Pending} still pending");
            }
            lines.Add(Format(Run(m, new[] { new Size(1024, 640), new Size(1920, 1080), new Size(3840, 2160) })));
            string outPath = Path.Combine(Settings.ExeDir, "bench.txt");
            try { File.WriteAllLines(outPath, lines); } catch { outPath = Path.Combine(Path.GetTempPath(), "tabtak-bench.txt"); File.WriteAllLines(outPath, lines); }
            Console.WriteLine(string.Join(Environment.NewLine, lines));
            m.Dispose(); img?.Dispose(); relief.Dispose();
            return 0;
        }
    }
}
