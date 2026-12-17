using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using System.Threading;
using System.Xml;
using System.Xml.Linq;

namespace ArmaTakMap
{
    /// <summary>An ATAK / MOBAC &lt;customMapSource&gt; file: an XYZ URL template plus zoom range.</summary>
    public class CustomMapSource
    {
        public string Name = "Online map";
        public int MinZoom = 0, MaxZoom = 19;
        public string TileType = "png";
        public string TileUpdate = "None";
        public string Url = "";
        public string[] ServerParts = new string[0];
        public bool InvertY;
        public Color? Background;

        public static CustomMapSource Load(string path)
        {
            XDocument doc;
            using (var xr = XmlReader.Create(path, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null }))
                doc = XDocument.Load(xr);
            var root = doc.Root;
            if (root == null || root.Name.LocalName != "customMapSource")
                throw new InvalidDataException("Expected a <customMapSource> file (ATAK / MOBAC format).");
            string V(string n) => root.Elements().FirstOrDefault(e => e.Name.LocalName.Equals(n, StringComparison.OrdinalIgnoreCase))?.Value.Trim();
            var s = new CustomMapSource();
            s.Name = V("name") ?? Path.GetFileNameWithoutExtension(path);
            if (int.TryParse(V("minZoom"), out int mn)) s.MinZoom = Math.Max(0, mn);
            if (int.TryParse(V("maxZoom"), out int mx)) s.MaxZoom = Math.Min(24, mx);
            s.TileType = (V("tileType") ?? "png").TrimStart('.').ToLowerInvariant();
            // Used as the cached tile's file extension: letters and digits only, so it cannot leave the cache (security review S2).
            if (s.TileType.Length == 0 || s.TileType.Length > 5 || !s.TileType.All(char.IsLetterOrDigit) || s.TileType.Any(c => c > 127)) s.TileType = "png";
            s.TileUpdate = V("tileUpdate") ?? "None";
            s.Url = V("url") ?? throw new InvalidDataException("The map source has no <url>.");
            if (!s.Url.StartsWith("http://", StringComparison.OrdinalIgnoreCase) && !s.Url.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("The map source URL must start with http:// or https://");
            s.ServerParts = (V("serverParts") ?? "").Split(new[] { ' ', ',' }, StringSplitOptions.RemoveEmptyEntries);
            s.InvertY = (V("invertYCoordinate") ?? "").Equals("true", StringComparison.OrdinalIgnoreCase);
            var bg = V("backgroundColor");
            if (bg != null && bg.StartsWith("#") && bg.Length == 7 &&
                int.TryParse(bg.Substring(1), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out int rgb))
                s.Background = Color.FromArgb(255, Color.FromArgb(rgb));
            if (s.MaxZoom < s.MinZoom) s.MaxZoom = s.MinZoom;
            return s;
        }

        public string TileUrl(int z, int x, int y)
        {
            int ty = InvertY ? (1 << z) - 1 - y : y;
            var sb = new StringBuilder(Url);
            sb.Replace("{$z}", z.ToString(CultureInfo.InvariantCulture))
              .Replace("{$x}", x.ToString(CultureInfo.InvariantCulture))
              .Replace("{$y}", ty.ToString(CultureInfo.InvariantCulture))
              .Replace("{$q}", QuadKey(z, x, y))
              .Replace("{z}", z.ToString(CultureInfo.InvariantCulture))
              .Replace("{x}", x.ToString(CultureInfo.InvariantCulture))
              .Replace("{y}", ty.ToString(CultureInfo.InvariantCulture));
            if (ServerParts.Length > 0)
                sb.Replace("{$serverpart}", ServerParts[(x + y) % ServerParts.Length]);
            return sb.ToString();
        }

        public static string QuadKey(int z, int x, int y)
        {
            var sb = new StringBuilder(z);
            for (int i = z; i > 0; i--)
            {
                int mask = 1 << (i - 1), d = 0;
                if ((x & mask) != 0) d += 1;
                if ((y & mask) != 0) d += 2;
                sb.Append((char)('0' + d));
            }
            return sb.ToString();
        }

        /// <summary>A folder-safe version of the name, for the tile cache.</summary>
        public string CacheKey
        {
            get
            {
                var invalid = Path.GetInvalidFileNameChars();
                var safe = new string(Name.Select(c => invalid.Contains(c) || c == ' ' ? '_' : c).ToArray());
                // "." or ".." would leave the cache folder (security review S2).
                return safe.Trim('.').Length == 0 ? "map" : safe;
            }
        }
    }

    /// <summary>
    /// Streams tiles from a customMapSource. Tiles are kept on disk (so a map once viewed works offline)
    /// and downloaded by a few background threads, nearest the centre of the view first.
    /// </summary>
    public class OnlineTileLayer : TileLayerBase
    {
        public readonly CustomMapSource Source;
        public readonly string CacheDir;
        public event Action TileLoaded;

        readonly TileCache _mem = new TileCache(500, disposeEvicted: false);
        readonly object _lock = new object();
        readonly List<(int z, int x, int y)> _queue = new List<(int, int, int)>();
        readonly HashSet<string> _queued = new HashSet<string>();
        readonly HashSet<string> _inFlight = new HashSet<string>();
        readonly Dictionary<string, DateTime> _retryAfter = new Dictionary<string, DateTime>();
        readonly HashSet<string> _refreshed = new HashSet<string>();
        readonly List<Thread> _workers = new List<Thread>();
        volatile bool _running = true;
        List<(int, int, int)> _frame;

        public int Downloaded, Failed;
        public string LastError = "";
        public int Pending { get { lock (_lock) return _queue.Count + _inFlight.Count; } }

        static OnlineTileLayer()
        {
            ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12 | (SecurityProtocolType)12288 /* TLS 1.3 */;
            ServicePointManager.DefaultConnectionLimit = Math.Max(ServicePointManager.DefaultConnectionLimit, 8);
        }

        public OnlineTileLayer(string xmlPath, string cacheRoot)
        {
            Source = CustomMapSource.Load(xmlPath);
            Name = Source.Name;
            MinZoom = Source.MinZoom;
            MaxZoom = Source.MaxZoom;
            Background = Source.Background;
            CacheDir = Path.Combine(cacheRoot, Source.CacheKey);
            ScanCache();
            for (int i = 0; i < 4; i++)
            {
                var t = new Thread(Work) { IsBackground = true, Name = "tiles" + i };
                _workers.Add(t);
                t.Start();
            }
        }

        /// <summary>Where this source is known to have tiles: the tiles in its cache plus those loaded this
        /// session (an XML source states no extent). Null until any are known.</summary>
        public override double[] Bounds { get { lock (_covLock) return _cov == null ? null : (double[])_cov.Clone(); } }
        readonly object _covLock = new object();
        double[] _cov;

        void NoteTile(int z, int x, int y)
        {
            Interlocked.Increment(ref MapView.TileGeneration); // the map's cached basemap must take the new tile
            WebMercator.FromPixel(x * 256.0, y * 256.0, z, out double n, out double w);
            WebMercator.FromPixel((x + 1) * 256.0, (y + 1) * 256.0, z, out double s, out double e);
            lock (_covLock)
                _cov = _cov == null ? new[] { n, s, e, w }
                     : new[] { Math.Max(_cov[0], n), Math.Min(_cov[1], s), Math.Max(_cov[2], e), Math.Min(_cov[3], w) };
        }

        /// <summary>Learns the coverage from the lowest zoom level in the tile cache (folder names only).</summary>
        void ScanCache()
        {
            try
            {
                if (!Directory.Exists(CacheDir)) return;
                foreach (var zd in Directory.GetDirectories(CacheDir).Select(d => int.TryParse(Path.GetFileName(d), out int z) ? z : -1).Where(z => z >= 0).OrderBy(z => z))
                {
                    bool any = false;
                    foreach (var xd in Directory.GetDirectories(Path.Combine(CacheDir, zd.ToString())))
                    {
                        if (!int.TryParse(Path.GetFileName(xd), out int x)) continue;
                        foreach (var f in Directory.GetFiles(xd))
                            if (int.TryParse(Path.GetFileNameWithoutExtension(f), out int y)) { NoteTile(zd, x, y); any = true; }
                    }
                    if (any) return;
                }
            }
            catch { }
        }

        static string Key(int z, int x, int y) => z + "/" + x + "/" + y;
        string DiskPath(int z, int x, int y)
        {
            string p = Path.GetFullPath(Path.Combine(CacheDir, z.ToString(), x.ToString(), y + "." + Source.TileType));
            // Belt and braces for S2: a tile is never written outside this map's cache folder.
            if (!p.StartsWith(Path.GetFullPath(CacheDir) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("tile path outside the cache");
            return p;
        }

        /// <summary>Cached tiles older than this are shown, then downloaded again (0 = never). From TileMaxAgeDays=.</summary>
        public static int MaxAgeDays = 30;
        /// <summary>Largest tile accepted from a server.</summary>
        public const int MaxTileBytes = 4 << 20;

        /// <summary>Reads a response, refusing more than max bytes (security review S7).</summary>
        public static byte[] ReadCapped(Stream s, int max)
        {
            using (var ms = new MemoryStream())
            {
                var buf = new byte[81920]; int n;
                while ((n = s.Read(buf, 0, buf.Length)) > 0)
                {
                    if (ms.Length + n > max) throw new InvalidDataException($"response larger than {max / 1024} KB");
                    ms.Write(buf, 0, n);
                }
                return ms.ToArray();
            }
        }

        protected override void BeginFrame() { _frame = new List<(int, int, int)>(); _retryWaiting = false; }

        /// <summary>The last draw lacked tiles that are queued or waiting to be tried again: draw again later
        /// even if no tile arrives (the map caches its basemap and would not ask otherwise).</summary>
        public bool Incomplete { get; private set; }
        bool _retryWaiting;

        protected override void EndFrame()
        {
            // Replace the queue with what this frame wants, in the order it asked: stale requests from
            // an earlier view are dropped so panning doesn't wait behind them.
            lock (_lock)
            {
                _queue.Clear(); _queued.Clear();
                foreach (var t in _frame)
                {
                    string k = Key(t.Item1, t.Item2, t.Item3);
                    if (_inFlight.Contains(k) || !_queued.Add(k)) continue;
                    _queue.Add(t);
                }
                Monitor.PulseAll(_lock);
            }
            Incomplete = _frame.Count > 0 || _retryWaiting;
            _frame = null;
        }

        protected override Bitmap GetTile(int z, int x, int y)
        {
            string k = Key(z, x, y);
            if (_mem.TryGet(k, out var bmp)) return bmp;
            lock (_lock)
                if (_retryAfter.TryGetValue(k, out var until) && until > DateTime.UtcNow) { if (until != DateTime.MaxValue) _retryWaiting = true; return null; }
            _frame?.Add((z, x, y));
            return null;
        }

        void Work()
        {
            while (_running)
            {
                (int z, int x, int y) t;
                lock (_lock)
                {
                    while (_running && _queue.Count == 0) Monitor.Wait(_lock, 1000);
                    if (!_running) return;
                    t = _queue[0];
                    _queue.RemoveAt(0);
                    string k0 = Key(t.z, t.x, t.y);
                    _queued.Remove(k0);
                    if (!_inFlight.Add(k0)) continue;
                }
                string k = Key(t.z, t.x, t.y);
                try { Fetch(t.z, t.x, t.y, k); }
                finally { lock (_lock) _inFlight.Remove(k); }
            }
        }

        void Fetch(int z, int x, int y, string k)
        {
            string path;
            try { path = DiskPath(z, x, y); } catch { lock (_lock) _retryAfter[k] = DateTime.MaxValue; return; }
            if (File.Exists(path))
            {
                var cached = TileCache.Decode(File.ReadAllBytes(path));
                if (cached != null)
                {
                    _mem.Put(k, cached); NoteTile(z, x, y); TileLoaded?.Invoke();
                    // Fresh enough: done. Older than TileMaxAgeDays: keep showing it and fetch it again, so a map
                    // updated on the server (e.g. Salkhad z18/19 rendered properly) reaches the tablet.
                    bool stale = MaxAgeDays > 0 && DateTime.UtcNow - File.GetLastWriteTimeUtc(path) > TimeSpan.FromDays(MaxAgeDays);
                    lock (_lock) if (!stale || _refreshed.Contains(k)) return;
                    lock (_lock) _refreshed.Add(k);
                }
            }
            try
            {
                var req = (HttpWebRequest)WebRequest.Create(Source.TileUrl(z, x, y));
                req.UserAgent = "TABTAK/" + Settings.AppVersion + " (Arma 3 CoT map)";
                req.Timeout = 15000;
                req.ReadWriteTimeout = 15000;
                req.AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate;
                ClientCert.Attach(req); // DCS maps on tiles.clearedhot.ca:8448 need it (v0.9.10)
                byte[] data;
                using (var resp = (HttpWebResponse)req.GetResponse())
                using (var s = resp.GetResponseStream())
                    data = ReadCapped(s, MaxTileBytes);
                var bmp = TileCache.Decode(data);
                if (bmp == null) throw new InvalidDataException("not an image");
                try
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(path));
                    string tmp = path + ".part";
                    File.WriteAllBytes(tmp, data);
                    if (File.Exists(path)) File.Delete(path);
                    File.Move(tmp, path);
                }
                catch { /* cache folder not writable: still show the tile */ }
                _mem.Put(k, bmp);
                NoteTile(z, x, y);
                Interlocked.Increment(ref Downloaded);
                TileLoaded?.Invoke();
            }
            catch (WebException ex) when (ex.Response is HttpWebResponse r && (r.StatusCode == HttpStatusCode.NotFound || r.StatusCode == HttpStatusCode.NoContent))
            {
                // Outside the map's coverage: don't ask again this session.
                lock (_lock) _retryAfter[k] = DateTime.MaxValue;
            }
            catch (Exception ex)
            {
                Interlocked.Increment(ref Failed);
                LastError = ex is WebException we && we.Response is HttpWebResponse hr ? $"HTTP {(int)hr.StatusCode}" : ex.Message;
                lock (_lock) _retryAfter[k] = DateTime.UtcNow.AddSeconds(30);
            }
        }

        public string Describe()
        {
            string s = $"{Name}: {Downloaded} tiles";
            int p = Pending;
            if (p > 0) s += $", {p} loading";
            if (Failed > 0) s += $", {Failed} failed ({LastError})";
            return s;
        }

        public override void Dispose()
        {
            _running = false;
            lock (_lock) Monitor.PulseAll(_lock);
            // Tiles are left to the garbage collector: a worker may still be adding one.
        }
    }
}
