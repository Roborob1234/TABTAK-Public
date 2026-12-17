using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Text;

namespace ArmaTakMap
{
    /// <summary>
    /// The "ArmaTAK Markers" icons (v0.9.12): one icon for each Arma map marker that has no 2525C symbol (hand-drawn
    /// markers, letters, flags, respawn, locations...). ArmaTAK sends these as spot markers with
    /// &lt;usericon iconsetpath="&lt;iconset uid&gt;/&lt;group&gt;/&lt;class&gt;.png"/&gt; and &lt;__armatak marker="&lt;class&gt;"/&gt;;
    /// ATAK/WinTAK show them with the iconset installed, TABTAK has them built in (Resources/armaicons.bin, made by
    /// ArmaTAK's tools/markers/emit.py). The drawings are original (CC0): white with a black outline, tinted with
    /// the marker colour.
    /// </summary>
    public static class ArmaIcons
    {
        /// <summary>The iconset uid (uuid5 of ArmaTAK's iconset URL), the first part of every icon path.</summary>
        public const string IconsetUid = "2c3115af-09a8-553e-b202-f91dcaab7889";

        public class Entry { public string Class, Glyph, Name, Group; public string Path => IconsetUid + "/" + Group + "/" + Class + ".png"; }

        static readonly Dictionary<string, byte[]> _png = new Dictionary<string, byte[]>();
        static readonly Dictionary<string, Entry> _byClass = new Dictionary<string, Entry>(StringComparer.OrdinalIgnoreCase);
        static readonly List<Entry> _all = new List<Entry>();
        static readonly Dictionary<string, Bitmap> _images = new Dictionary<string, Bitmap>();
        static readonly Dictionary<(string, int), Bitmap> _tinted = new Dictionary<(string, int), Bitmap>();
        static readonly object _lock = new object();

        static ArmaIcons()
        {
            try
            {
                using (var s = typeof(ArmaIcons).Assembly.GetManifestResourceStream("ArmaTakMap.armaicons.bin"))
                using (var r = new BinaryReader(s))
                {
                    if (Encoding.ASCII.GetString(r.ReadBytes(5)) != "TARM2") return;
                    string Str() => Encoding.UTF8.GetString(r.ReadBytes(r.ReadInt32()));
                    int glyphs = r.ReadInt32();
                    for (int i = 0; i < glyphs; i++) { string k = Str(); _png[k] = r.ReadBytes(r.ReadInt32()); }
                    int rows = r.ReadInt32();
                    for (int i = 0; i < rows; i++)
                    {
                        var e = new Entry { Class = Str(), Glyph = Str(), Name = Str(), Group = Str() };
                        _byClass[e.Class] = e;
                        _all.Add(e);
                    }
                }
            }
            catch { /* no icons: spot markers stay dots */ }
        }

        /// <summary>Number of Arma marker classes with an icon.</summary>
        public static int Count => _all.Count;
        /// <summary>Number of distinct drawings.</summary>
        public static int GlyphCount => _png.Count;
        public static IReadOnlyList<Entry> All => _all;

        public static Entry ByClass(string cls) => cls != null && _byClass.TryGetValue(cls, out var e) ? e : null;

        /// <summary>The entry for an ArmaTAK Markers iconset path ("&lt;uid&gt;/&lt;group&gt;/&lt;class&gt;.png"), or null.</summary>
        public static Entry ByPath(string iconsetPath)
        {
            if (string.IsNullOrEmpty(iconsetPath) || !iconsetPath.StartsWith(IconsetUid + "/", StringComparison.OrdinalIgnoreCase)) return null;
            string file = iconsetPath.Substring(iconsetPath.LastIndexOf('/') + 1);
            if (file.EndsWith(".png", StringComparison.OrdinalIgnoreCase)) file = file.Substring(0, file.Length - 4);
            return ByClass(file);
        }

        /// <summary>The icon for a marker: from its iconset path, else from its Arma class; null if neither is ours.</summary>
        public static Entry For(CotEvent e) => ByPath(e.IconsetPath) ?? ByClass(e.ArmaMarker);

        /// <summary>The drawing tinted with a colour (white parts take the colour, the outline stays black), cached.</summary>
        public static Bitmap Image(Entry e, Color tint)
        {
            if (e == null) return null;
            lock (_lock)
            {
                var key = (e.Glyph, tint.ToArgb());
                if (_tinted.TryGetValue(key, out var hit)) return hit;
                if (!_images.TryGetValue(e.Glyph, out var plain))
                {
                    if (!_png.TryGetValue(e.Glyph, out var bytes)) return null;
                    using (var ms = new MemoryStream(bytes))
                    using (var img = System.Drawing.Image.FromStream(ms))
                        plain = new Bitmap(img);
                    _images[e.Glyph] = plain;
                }
                // Multiply: white -> tint, black stays black. A black marker would vanish into its own
                // outline, so very dark tints keep a light outline instead.
                var bmp = new Bitmap(plain.Width, plain.Height, PixelFormat.Format32bppPArgb);
                using (var g = Graphics.FromImage(bmp))
                using (var ia = new ImageAttributes())
                {
                    bool dark = tint.R * 0.3 + tint.G * 0.59 + tint.B * 0.11 < 50;
                    var m = new ColorMatrix(new[]
                    {
                        new float[] { dark ? -0.7f : tint.R / 255f, 0, 0, 0, 0 },
                        new float[] { 0, dark ? -0.7f : tint.G / 255f, 0, 0, 0 },
                        new float[] { 0, 0, dark ? -0.7f : tint.B / 255f, 0, 0 },
                        new float[] { 0, 0, 0, 1, 0 },
                        new float[] { dark ? 0.8f + tint.R / 255f : 0, dark ? 0.8f + tint.G / 255f : 0, dark ? 0.8f + tint.B / 255f : 0, 0, 1 },
                    });
                    ia.SetColorMatrix(m);
                    g.DrawImage(plain, new Rectangle(0, 0, plain.Width, plain.Height), 0, 0, plain.Width, plain.Height, GraphicsUnit.Pixel, ia);
                }
                _tinted[key] = bmp;
                return bmp;
            }
        }
    }
}
