using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Text;

namespace ArmaTakMap
{
    /// <summary>
    /// MIL-STD-2525C unit symbols for CoT "a-" types, pre-rendered by milsymbol (MIT licence) into the embedded
    /// resource symbols.bin (see tools/symbols). A CoT type such as a-f-G-U-C-I maps to the 2525C letter SIDC
    /// S F G P UCI---; if that exact function has no symbol, the nearest parent function is used.
    /// </summary>
    public static class Symbols
    {
        public class Symbol { public Bitmap Image; public PointF Anchor; public bool FromPack; }

        static readonly Dictionary<string, (float x, float y, byte[] png)> _raw = Load();
        static readonly Dictionary<string, Symbol> _cache = new Dictionary<string, Symbol>();
        static readonly object _lock = new object();

        /// <summary>Number of symbols available (friend/hostile/neutral/unknown x every function).</summary>
        public static int Count => _raw.Count;

        static Dictionary<string, (float, float, byte[])> Load()
        {
            var d = new Dictionary<string, (float, float, byte[])>();
            try
            {
                using (var s = typeof(Symbols).Assembly.GetManifestResourceStream("ArmaTakMap.symbols.bin"))
                using (var r = new BinaryReader(s))
                {
                    if (Encoding.ASCII.GetString(r.ReadBytes(5)) != "T2525") return d;
                    int n = r.ReadInt32();
                    for (int i = 0; i < n; i++)
                    {
                        string key = Encoding.UTF8.GetString(r.ReadBytes(r.ReadInt32()));
                        float ax = r.ReadSingle(), ay = r.ReadSingle();
                        d[key] = (ax, ay, r.ReadBytes(r.ReadInt32()));
                    }
                }
            }
            catch { /* no symbols: the map falls back to simple frames */ }
            return d;
        }

        /// <summary>Friend, hostile, neutral or unknown frame for a CoT affiliation letter.</summary>
        public static char Frame(char aff)
        {
            switch (aff)
            {
                case 'f': case 'a': case 'd': case 'm': return 'f';
                case 'h': case 's': case 'j': case 'k': return 'h';
                case 'n': return 'n';
                default: return 'u';
            }
        }

        /// <summary>The 2525C lookup key for a CoT type, e.g. a-f-G-U-C-I -> "f|S-G-UCI---", or null.</summary>
        public static string Key(string cotType)
        {
            if (string.IsNullOrEmpty(cotType) || !cotType.StartsWith("a-")) return null;
            var p = cotType.Split('-');
            if (p.Length < 3 || p[1].Length != 1 || p[2].Length != 1) return null;
            var fn = new StringBuilder();
            for (int i = 3; i < p.Length && fn.Length < 6; i++) if (p[i].Length == 1) fn.Append(p[i]); else break;
            return Frame(p[1][0]) + "|S-" + p[2] + "-" + fn.ToString().PadRight(6, '-');
        }

        /// <summary>
        /// The lookup key for a 2525C letter SIDC from a CoT &lt;__milsym id&gt;, e.g. SFGPUCI--------- -> "f|S-G-UCI---"
        /// or the decision point GFGPGPPD------- -> "f|G-G-GPPD--". Null unless it is a unit (S) or tactical graphic (G).
        /// </summary>
        public static string SidcKey(string sidc)
        {
            if (string.IsNullOrEmpty(sidc) || sidc.Length < 10) return null;
            sidc = sidc.ToUpperInvariant();
            if (sidc[0] != 'S' && sidc[0] != 'G') return null;
            return Frame(char.ToLowerInvariant(sidc[1])) + "|" + sidc[0] + "-" + sidc[2] + "-" + sidc.Substring(4, 6).Replace('*', '-');
        }

        /// <summary>The symbol for a 2525C SIDC (units and single-point tactical graphics), falling back to parent functions.</summary>
        public static Symbol ForSidc(string sidc) => Lookup(SidcKey(sidc));

        /// <summary>The symbol for a CoT type, falling back to parent functions; null if none.</summary>
        public static Symbol For(string cotType) => Lookup(Key(cotType));

        static Symbol Lookup(string key)
        {
            if (key == null) return null;
            lock (_lock)
            {
                if (_cache.TryGetValue(key, out var hit)) return hit;
                Symbol sym = null;
                string k = key;
                for (int len = 6; len >= 0 && sym == null; len--)
                {
                    k = key.Substring(0, 6) + key.Substring(6, len).PadRight(6, '-');
                    // v0.9.25: an installed icon pack's symbol for this SIDC comes first (Iconsets, IconPackSymbols=).
                    if (Iconsets.Symbol(PackName(k)) is Bitmap packed)
                    {
                        var img = Iconsets.Scaled(packed, FrameHeight(key));
                        sym = new Symbol { Image = img, Anchor = new PointF(img.Width / 2f, img.Height / 2f), FromPack = true };
                        break;
                    }
                    if (_raw.TryGetValue(k, out var raw))
                    {
                        using (var ms = new MemoryStream(raw.png))
                        using (var img = Image.FromStream(ms))
                            sym = new Symbol { Image = new Bitmap(img), Anchor = new PointF(raw.x, raw.y) };
                    }
                }
                _cache[key] = sym;
                return sym;
            }
        }

        /// <summary>Forgets drawn symbols (after icon packs are reloaded or switched on/off).</summary>
        public static void ClearCache() { lock (_lock) _cache.Clear(); }

        /// <summary>ATAK's file name for a unit key: "f|S-G-UCI---" -> "sfgpuci--------"; null for tactical graphics.</summary>
        public static string PackName(string key)
        {
            if (key == null || key.Length != 12 || key[2] != 'S') return null;
            return ("s" + key[0] + key[4] + "p" + key.Substring(6, 6) + "-----").ToLowerInvariant();
        }

        static readonly Dictionary<string, int> _frameHeight = new Dictionary<string, int>();

        /// <summary>Height of the built-in symbol for this frame and dimension, so pack symbols draw the same size.</summary>
        static int FrameHeight(string key)
        {
            string fk = key.Substring(0, 6);
            if (_frameHeight.TryGetValue(fk, out int h)) return h;
            h = 48;
            string k = Resolve(key) ?? Resolve(fk + "------");
            if (k != null && _raw.TryGetValue(k, out var raw))
                try { using (var ms = new MemoryStream(raw.png)) using (var img = Image.FromStream(ms)) h = img.Height; } catch { }
            return _frameHeight[fk] = h;
        }

        /// <summary>The 2525C key actually used for a CoT type (after falling back), for the details page.</summary>
        public static string ResolvedKey(string cotType) => Resolve(Key(cotType));

        /// <summary>The 2525C key actually used for a SIDC (after falling back).</summary>
        public static string ResolvedSidcKey(string sidc) => Resolve(SidcKey(sidc));

        static string Resolve(string key)
        {
            if (key == null) return null;
            for (int len = 6; len >= 0; len--)
            {
                string k = key.Substring(0, 6) + key.Substring(6, len).PadRight(6, '-');
                if (_raw.ContainsKey(k)) return k;
            }
            return null;
        }
    }
}
