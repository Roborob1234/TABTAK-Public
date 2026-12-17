using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace ArmaTakMap
{
    /// <summary>
    /// Elevation that follows the Arma terrain (Rob, v0.9.1): a folder holding one sub-folder per terrain, named by
    /// Arma's worldName in lower case, each with its DTED cells (&lt;world&gt;/DTED/eXXX/nYY.dt2), and an index.json
    /// listing every terrain's cells and bounds. Several terrains share the same 1-degree cell (Altis and Stratis,
    /// the Chernaruses...), so only one terrain's folder is used at a time: its cells are joined into one grid.
    /// The folder is read from disk; nothing from it is built into TABTAK.
    /// </summary>
    public static class TerrainElevation
    {
        /// <summary>The Elevation= value that follows the terrain (the default since v0.9.1).</summary>
        public const string Mode = "terrain";

        public class Entry
        {
            public string World, Title, Dir;
            public double South = double.NaN, North = double.NaN, West = double.NaN, East = double.NaN;
            public readonly List<string> Cells = new List<string>();   // full paths
            public bool HasBounds => !double.IsNaN(South) && !double.IsNaN(North) && !double.IsNaN(West) && !double.IsNaN(East);
            public bool Contains(double lat, double lon) => HasBounds && lat >= South && lat <= North && lon >= West && lon <= East;
            public double Area => HasBounds ? (North - South) * (East - West) : double.MaxValue;
            public string Name => string.IsNullOrEmpty(Title) ? Terrain.Pretty(World) : Title;
        }

        /// <summary>The folder to use: the setting, else "Elevation" beside TABTAK.exe (C:\TABTAK\Elevation).</summary>
        public static string Root(Settings s) =>
            string.IsNullOrWhiteSpace(s.ElevationFolder) ? Path.Combine(Settings.ExeDir, "Elevation") : s.ElevationFolder.Trim();

        static string _cacheRoot; static DateTime _cacheStamp; static List<Entry> _cache;

        /// <summary>Every terrain in the folder: from index.json, else from its sub-folders. Empty if there is none.</summary>
        public static List<Entry> Index(string root)
        {
            if (string.IsNullOrEmpty(root) || !Directory.Exists(root)) return new List<Entry>();
            string idx = Path.Combine(root, "index.json");
            DateTime stamp = File.Exists(idx) ? File.GetLastWriteTimeUtc(idx) : Directory.GetLastWriteTimeUtc(root);
            if (_cache != null && _cacheRoot == root && _cacheStamp == stamp) return _cache;
            List<Entry> list;
            try { list = File.Exists(idx) ? ParseIndex(root, File.ReadAllText(idx)) : Scan(root); }
            catch (Exception) { list = Scan(root); }
            _cacheRoot = root; _cacheStamp = stamp; _cache = list;
            return list;
        }

        /// <summary>index.json: {"terrains":{"altis":{"title","folder":"altis/DTED","cells":["DTED/e025/n39.dt2"],"bounds":{"south","north","west","east"}}}}</summary>
        public static List<Entry> ParseIndex(string root, string json)
        {
            var list = new List<Entry>();
            var top = new Terrain.Json(json).Value() as Dictionary<string, object>;
            if (top == null || !(top.TryGetValue("terrains", out var t) && t is Dictionary<string, object> terrains)) return list;
            string rootFull = Path.GetFullPath(root);
            foreach (var kv in terrains)
            {
                if (!(kv.Value is Dictionary<string, object> o)) continue;
                string world = kv.Key.Trim().ToLowerInvariant();
                string folder = o.TryGetValue("folder", out var f) ? f as string : null;
                // "folder" is "<world>/DTED"; cells are relative to the terrain's own folder ("DTED/e025/n39.dt2").
                string first = string.IsNullOrEmpty(folder) ? world : folder.Replace('\\', '/').Split('/')[0];
                var e = new Entry { World = world, Title = o.TryGetValue("title", out var ti) ? ti as string : null, Dir = Path.Combine(root, first) };
                if (o.TryGetValue("bounds", out var b) && b is Dictionary<string, object> bd)
                {
                    double D(string k) => bd.TryGetValue(k, out var v) && v is double d ? d : double.NaN;
                    e.South = D("south"); e.North = D("north"); e.West = D("west"); e.East = D("east");
                }
                if (o.TryGetValue("cells", out var c) && c is List<object> cells)
                    foreach (var cell in cells.OfType<string>())
                    {
                        string p = Path.GetFullPath(Path.Combine(e.Dir, cell.Replace('/', Path.DirectorySeparatorChar)));
                        if (p.StartsWith(rootFull, StringComparison.OrdinalIgnoreCase) && File.Exists(p)) e.Cells.Add(p);
                    }
                if (e.Cells.Count == 0) e.Cells.AddRange(Dted(e.Dir));
                if (e.Cells.Count > 0) list.Add(e);
            }
            return list;
        }

        static List<Entry> Scan(string root)
        {
            var list = new List<Entry>();
            foreach (var dir in Directory.GetDirectories(root))
            {
                var e = new Entry { World = Path.GetFileName(dir).ToLowerInvariant(), Dir = dir };
                e.Cells.AddRange(Dted(dir));
                if (e.Cells.Count > 0) list.Add(e);
            }
            return list;
        }

        static IEnumerable<string> Dted(string dir) => !Directory.Exists(dir) ? Enumerable.Empty<string>()
            : Directory.GetFiles(dir, "*.dt?", SearchOption.AllDirectories).Where(p => ".dt0.dt1.dt2".Contains(Path.GetExtension(p).ToLowerInvariant())).OrderBy(p => p);

        /// <summary>The terrain ArmaTAK named.</summary>
        public static Entry ForWorld(List<Entry> list, string world) =>
            string.IsNullOrEmpty(world) ? null : list.FirstOrDefault(e => string.Equals(e.World, world.Trim(), StringComparison.OrdinalIgnoreCase));

        /// <summary>No terrain name (older ArmaTAK): the smallest terrain whose bounds hold this position.</summary>
        public static Entry ForPosition(List<Entry> list, double lat, double lon) =>
            list.Where(e => e.Contains(lat, lon)).OrderBy(e => e.Area).FirstOrDefault();

        /// <summary>One grid from a terrain's cells (each cropped to where it has heights).</summary>
        public static ElevationGrid Load(Entry e)
        {
            var grids = e.Cells.Select(p => ElevationGrid.LoadDted(File.ReadAllBytes(p))).ToList();
            var g = grids.Count == 1 ? grids[0] : Mosaic(grids);
            g.ComputeRange();
            g.Note = "DTED heights are above mean sea level (" + e.Name + ").";
            return g;
        }

        static ElevationGrid Mosaic(List<ElevationGrid> grids)
        {
            double pw = grids.Min(g => g.GeoRef.PixelW), ph = grids.Min(g => -g.GeoRef.PixelH);
            double west = grids.Min(g => g.GeoRef.OriginX), north = grids.Max(g => g.GeoRef.OriginY);
            double east = grids.Max(g => g.GeoRef.OriginX + g.Width * g.GeoRef.PixelW);
            double south = grids.Min(g => g.GeoRef.OriginY + g.Height * g.GeoRef.PixelH);
            int w = (int)Math.Round((east - west) / pw), h = (int)Math.Round((north - south) / ph);
            if ((long)w * h > 400_000_000L) throw new InvalidDataException("The terrain's elevation is too large to load.");
            var data = new float[(long)w * h];
            for (long i = 0; i < data.LongLength; i++) data[i] = float.NaN;
            foreach (var g in grids)
            {
                // Target pixels inside this cell, filled from the cell's nearest post (cells share their edge posts).
                int c0 = Math.Max(0, (int)Math.Floor((g.GeoRef.OriginX - west) / pw + 1e-6));
                int c1 = Math.Min(w - 1, (int)Math.Ceiling((g.GeoRef.OriginX + g.Width * g.GeoRef.PixelW - west) / pw - 1e-6) - 1);
                int r0 = Math.Max(0, (int)Math.Floor((north - g.GeoRef.OriginY) / ph + 1e-6));
                int r1 = Math.Min(h - 1, (int)Math.Ceiling((north - (g.GeoRef.OriginY + g.Height * g.GeoRef.PixelH)) / ph - 1e-6) - 1);
                for (int r = r0; r <= r1; r++)
                {
                    double lat = north - (r + 0.5) * ph;
                    int sr = (int)Math.Floor((lat - g.GeoRef.OriginY) / g.GeoRef.PixelH);
                    if (sr < 0 || sr >= g.Height) continue;
                    for (int c = c0; c <= c1; c++)
                    {
                        double lon = west + (c + 0.5) * pw;
                        int sc = (int)Math.Floor((lon - g.GeoRef.OriginX) / g.GeoRef.PixelW);
                        if (sc < 0 || sc >= g.Width) continue;
                        float v = g.Data[(long)sr * g.Width + sc];
                        if (!float.IsNaN(v)) data[(long)r * w + c] = v;
                    }
                }
            }
            return new ElevationGrid
            {
                Width = w, Height = h, Data = data,
                GeoRef = new GeoRef { OriginX = west, OriginY = north, PixelW = pw, PixelH = -ph, Crs = Crs.Wgs84 },
            };
        }
    }
}
