using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace ArmaTakMap
{
    /// <summary>
    /// v0.9.25 (Rob: "release the ATAK icons as GPL-3 without the rest of the code"): icon packs in the open ATAK
    /// iconset format (an iconset.xml with uid and name, PNGs in group folders), loaded at run time from the
    /// Iconsets folder beside TABTAK.exe (IconsetFolder= to move it), as .zip files or plain folders.
    ///
    /// TABTAK contains no icons from any pack and no code from ATAK. A pack is a separate work with its own licence
    /// (the "TABTAK icon pack from ATAK-CIV" is GPL-3, built by tools/iconpack), and TABTAK works the same without it.
    ///
    /// Two generic uses:
    ///  - CoT &lt;usericon iconsetpath="uid/group/file.png"&gt;: drawn from any installed pack with that uid.
    ///  - 2525C symbols: a pack file named by its 15-letter SIDC (ATAK's naming, e.g. sfgpuci--------.png) replaces
    ///    TABTAK's built-in milsymbol drawing for that symbol while IconPackSymbols=true (Settings > Icon packs).
    /// </summary>
    public static class Iconsets
    {
        public class Pack
        {
            public string Uid = "", Name = "", Source = "", License = "";
            /// <summary>Lower-case "group/file.png" -> PNG bytes.</summary>
            public readonly Dictionary<string, byte[]> Files = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
            /// <summary>Number of files named by a 2525C SIDC.</summary>
            public int SymbolCount;
        }

        static readonly object _lock = new object();
        static List<Pack> _packs;
        static Dictionary<string, byte[]> _sidc;               // 15-letter lower-case SIDC -> PNG
        static readonly Dictionary<string, Bitmap> _images = new Dictionary<string, Bitmap>(StringComparer.OrdinalIgnoreCase);
        static string _folder;

        /// <summary>Largest pack file and pack read (a zip bomb or a stray huge file is skipped, not loaded).</summary>
        const long MaxFile = 2L << 20, MaxPack = 200L << 20;
        const int MaxFiles = 20000;

        static readonly Regex SidcName = new Regex("^[sg][a-z][a-z-][a-z-][a-z0-9-]{6}[a-z0-9-]{5}$", RegexOptions.CultureInvariant);

        /// <summary>Use the packs' 2525C symbols instead of the built-in ones (when a pack has them).</summary>
        public static bool UseSymbols = true;

        /// <summary>The folder packs are read from: IconsetFolder=, else Iconsets beside TABTAK.exe.</summary>
        public static string Folder(Settings s) =>
            s == null || string.IsNullOrWhiteSpace(s.IconsetFolder) ? Path.Combine(Settings.ExeDir, "Iconsets") : s.IconsetFolder.Trim();

        /// <summary>Points TABTAK at a folder and (re)reads every pack in it.</summary>
        public static void Load(string folder)
        {
            var packs = new List<Pack>();
            try
            {
                if (Directory.Exists(folder))
                {
                    foreach (var zip in Directory.GetFiles(folder, "*.zip").OrderBy(f => f, StringComparer.OrdinalIgnoreCase))
                        try { var p = FromZip(zip); if (p != null) packs.Add(p); } catch { }
                    foreach (var dir in Directory.GetDirectories(folder).OrderBy(f => f, StringComparer.OrdinalIgnoreCase))
                        try { var p = FromFolder(dir); if (p != null) packs.Add(p); } catch { }
                }
            }
            catch { }
            var sidc = new Dictionary<string, byte[]>(StringComparer.Ordinal);
            foreach (var p in packs)
                foreach (var kv in p.Files)
                {
                    string name = Path.GetFileNameWithoutExtension(kv.Key).ToLowerInvariant();
                    if (!SidcName.IsMatch(name)) continue;
                    p.SymbolCount++;
                    if (!sidc.ContainsKey(name)) sidc[name] = kv.Value;   // first pack (by file name) wins
                }
            lock (_lock)
            {
                _folder = folder; _packs = packs; _sidc = sidc;
                foreach (var b in _images.Values) b.Dispose();
                _images.Clear();
            }
            Symbols.ClearCache();
        }

        static List<Pack> Packs { get { lock (_lock) return _packs ?? new List<Pack>(); } }
        public static IReadOnlyList<Pack> All => Packs;
        public static string LoadedFolder { get { lock (_lock) return _folder; } }
        public static int SymbolCount { get { lock (_lock) return _sidc?.Count ?? 0; } }

        static Pack FromZip(string path)
        {
            using (var z = ZipFile.OpenRead(path))
            {
                var xml = z.Entries.Where(e => e.Name.Equals("iconset.xml", StringComparison.OrdinalIgnoreCase))
                                   .OrderBy(e => e.FullName.Count(c => c == '/')).FirstOrDefault();
                if (xml == null || xml.Length > MaxFile) return null;
                string root = xml.FullName.Substring(0, xml.FullName.Length - xml.Name.Length);
                Pack p;
                using (var s = xml.Open()) p = Header(XDocument.Load(s), path);
                if (p == null) return null;
                long total = 0;
                foreach (var e in z.Entries)
                {
                    if (p.Files.Count >= MaxFiles) break;
                    if (!e.FullName.StartsWith(root, StringComparison.Ordinal) || e.Length <= 0) continue;
                    string rel = e.FullName.Substring(root.Length).Replace('\\', '/');
                    if (rel.Equals("LICENSE.txt", StringComparison.OrdinalIgnoreCase) || rel.Equals("NOTICE.txt", StringComparison.OrdinalIgnoreCase)
                        || rel.Equals("NOTICE", StringComparison.OrdinalIgnoreCase))
                    {
                        if (p.License.Length == 0 && e.Length < 64 * 1024) using (var r = new StreamReader(e.Open())) p.License = FirstLine(r.ReadToEnd());
                        continue;
                    }
                    if (!rel.EndsWith(".png", StringComparison.OrdinalIgnoreCase) || e.Length > MaxFile || rel.Contains("..")) continue;
                    if ((total += e.Length) > MaxPack) break;
                    using (var s = e.Open())
                    using (var ms = new MemoryStream((int)e.Length))
                    {
                        s.CopyTo(ms);
                        if (ms.Length <= MaxFile) p.Files[rel] = ms.ToArray();
                    }
                }
                return p;
            }
        }

        static Pack FromFolder(string dir)
        {
            string xml = Path.Combine(dir, "iconset.xml");
            if (!File.Exists(xml) || new FileInfo(xml).Length > MaxFile) return null;
            var p = Header(XDocument.Load(xml), dir);
            if (p == null) return null;
            foreach (var n in new[] { "NOTICE.txt", "NOTICE", "LICENSE.txt" })
                if (p.License.Length == 0 && File.Exists(Path.Combine(dir, n))) p.License = FirstLine(File.ReadAllText(Path.Combine(dir, n)));
            long total = 0;
            foreach (var f in Directory.EnumerateFiles(dir, "*.png", SearchOption.AllDirectories))
            {
                if (p.Files.Count >= MaxFiles) break;
                long len = new FileInfo(f).Length;
                if (len <= 0 || len > MaxFile || (total += len) > MaxPack) continue;
                p.Files[f.Substring(dir.Length).TrimStart('\\', '/').Replace('\\', '/')] = File.ReadAllBytes(f);
            }
            return p;
        }

        static Pack Header(XDocument doc, string source)
        {
            var r = doc.Root;
            if (r == null || r.Name.LocalName != "iconset") return null;
            string uid = ((string)r.Attribute("uid") ?? "").Trim();
            if (uid.Length == 0 || uid.Length > 100 || uid.Contains("/")) return null;
            return new Pack { Uid = uid, Name = ((string)r.Attribute("name") ?? uid).Trim(), Source = source };
        }

        static string FirstLine(string t)
        {
            foreach (var l in t.Split('\n')) { var s = l.Trim(); if (s.Length > 0) return s.Length > 200 ? s.Substring(0, 200) : s; }
            return "";
        }

        /// <summary>The PNG for a CoT iconsetpath "uid/group/file.png" from an installed pack, or null.</summary>
        public static Bitmap ByPath(string iconsetPath)
        {
            if (string.IsNullOrEmpty(iconsetPath)) return null;
            int slash = iconsetPath.IndexOf('/');
            if (slash <= 0) return null;
            string uid = iconsetPath.Substring(0, slash), rel = iconsetPath.Substring(slash + 1);
            var pack = Packs.FirstOrDefault(p => p.Uid.Equals(uid, StringComparison.OrdinalIgnoreCase));
            if (pack == null || !pack.Files.TryGetValue(rel, out var png)) return null;
            return Decode(pack.Uid + "/" + rel, png);
        }

        /// <summary>A pack's 2525C symbol for a 15-letter SIDC (e.g. sfgpuci--------), or null.</summary>
        public static Bitmap Symbol(string sidc15)
        {
            if (!UseSymbols || sidc15 == null) return null;
            byte[] png;
            lock (_lock) { if (_sidc == null || !_sidc.TryGetValue(sidc15, out png)) return null; }
            return Decode("sidc:" + sidc15, png);
        }

        static Bitmap Decode(string key, byte[] png)
        {
            lock (_lock)
            {
                if (_images.TryGetValue(key, out var hit)) return hit;
                Bitmap bmp = null;
                try
                {
                    using (var ms = new MemoryStream(png))
                    using (var img = Image.FromStream(ms))
                    {
                        if (img.Width <= 1024 && img.Height <= 1024)
                        {
                            bmp = new Bitmap(img.Width, img.Height, PixelFormat.Format32bppPArgb);
                            using (var g = Graphics.FromImage(bmp)) g.DrawImage(img, 0, 0, img.Width, img.Height);
                        }
                    }
                }
                catch { bmp = null; }
                _images[key] = bmp;
                return bmp;
            }
        }

        /// <summary>
        /// Trims a pack image to its visible pixels and scales it to a height (smooth), so a pack symbol is drawn the
        /// same size as the built-in one it replaces.
        /// </summary>
        public static Bitmap Scaled(Bitmap src, int height)
        {
            var box = Visible(src);
            height = Math.Max(8, height);
            int width = Math.Max(8, (int)Math.Round(box.Width * (double)height / box.Height));
            var bmp = new Bitmap(width, height, PixelFormat.Format32bppPArgb);
            using (var g = Graphics.FromImage(bmp))
            {
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                g.DrawImage(src, new Rectangle(0, 0, width, height), box.X, box.Y, box.Width, box.Height, GraphicsUnit.Pixel);
            }
            return bmp;
        }

        /// <summary>The smallest rectangle holding every pixel that isn't (almost) transparent.</summary>
        public static Rectangle Visible(Bitmap b)
        {
            int x0 = b.Width, y0 = b.Height, x1 = -1, y1 = -1;
            for (int y = 0; y < b.Height; y++)
                for (int x = 0; x < b.Width; x++)
                    if (b.GetPixel(x, y).A > 24)
                    {
                        if (x < x0) x0 = x; if (x > x1) x1 = x;
                        if (y < y0) y0 = y; if (y > y1) y1 = y;
                    }
            return x1 < 0 ? new Rectangle(0, 0, b.Width, b.Height) : new Rectangle(x0, y0, x1 - x0 + 1, y1 - y0 + 1);
        }
    }
}
