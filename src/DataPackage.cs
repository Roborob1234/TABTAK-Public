using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace ArmaTakMap
{
    /// <summary>
    /// Reads an ATAK data package (.zip with MANIFEST/manifest.xml), or a loose .cot / .kml / .kmz file,
    /// into CoT events the map can draw. Map source XMLs inside a package are returned separately.
    /// </summary>
    public class DataPackage
    {
        public string Name = "";
        public string Uid = "";
        public readonly List<CotEvent> Events = new List<CotEvent>();
        public readonly List<(string fileName, byte[] xml)> MapSources = new List<(string, byte[])>();
        public readonly List<string> Skipped = new List<string>();

        const long MaxEntryBytes = 64L << 20; // ignore anything bigger than 64 MB inside a package
        const long MaxTotalBytes = 256L << 20; // and stop after 256 MB in all (security review S9)
        const int MaxNesting = 2;              // packages inside packages, at most this deep
        long _total; int _depth;

        static readonly XmlReaderSettings Safe = new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null };

        public static DataPackage Load(string path)
        {
            var p = new DataPackage { Name = Path.GetFileNameWithoutExtension(path) };
            string ext = Path.GetExtension(path).ToLowerInvariant();
            byte[] data = File.ReadAllBytes(path);
            switch (ext)
            {
                case ".zip": case ".dpk": p.ReadZip(data); break;
                case ".kmz": p.ReadKmz(data, Path.GetFileName(path)); break;
                case ".kml": p.ReadKml(data, Path.GetFileName(path)); break;
                default: p.ReadXmlFile(data, Path.GetFileName(path)); break;
            }
            if (string.IsNullOrEmpty(p.Uid)) p.Uid = "file:" + Path.GetFileName(path).ToLowerInvariant();
            return p;
        }

        void ReadZip(byte[] data)
        {
            using (var zip = new ZipArchive(new MemoryStream(data), ZipArchiveMode.Read))
            {
                var manifest = zip.Entries.FirstOrDefault(e => e.FullName.Replace('\\', '/').EndsWith("manifest.xml", StringComparison.OrdinalIgnoreCase));
                if (manifest != null) ReadManifest(ReadEntry(manifest));
                foreach (var e in zip.Entries)
                {
                    if (e == manifest || e.Length == 0 || e.FullName.EndsWith("/")) continue;
                    string name = e.FullName.Replace('\\', '/');
                    if (e.Length > MaxEntryBytes) { Skipped.Add(name + " (too large)"); continue; }
                    string ext = Path.GetExtension(name).ToLowerInvariant();
                    try
                    {
                        if (ext == ".cot" || ext == ".xml") ReadXmlFile(ReadEntry(e), name);
                        else if (ext == ".kml") ReadKml(ReadEntry(e), name);
                        else if (ext == ".kmz") ReadKmz(ReadEntry(e), name);
                        else if (ext == ".zip")
                        {
                            if (_depth >= MaxNesting) { Skipped.Add(name + " (packages nested too deep)"); continue; }
                            _depth++; try { ReadZip(ReadEntry(e)); } finally { _depth--; }   // nested package
                        }
                        else Skipped.Add(name);
                    }
                    catch (Exception ex) { Skipped.Add($"{name} ({ex.Message})"); }
                }
            }
        }

        /// <summary>Reads an entry, trusting not the size its header declares but the bytes that come out.</summary>
        byte[] ReadEntry(ZipArchiveEntry e)
        {
            using (var s = e.Open())
            using (var ms = new MemoryStream())
            {
                var buf = new byte[81920]; int n;
                while ((n = s.Read(buf, 0, buf.Length)) > 0)
                {
                    if (ms.Length + n > MaxEntryBytes) throw new InvalidDataException("too large");
                    if ((_total += n) > MaxTotalBytes) throw new InvalidDataException("package too large in all");
                    ms.Write(buf, 0, n);
                }
                return ms.ToArray();
            }
        }

        void ReadManifest(byte[] xml)
        {
            try
            {
                var doc = XDocument.Load(XmlReader.Create(new MemoryStream(xml), Safe));
                foreach (var p in doc.Descendants().Where(d => d.Name.LocalName == "Parameter"))
                {
                    string n = (string)p.Attribute("name"), v = (string)p.Attribute("value");
                    if (n == "name" && !string.IsNullOrWhiteSpace(v)) Name = v.Trim();
                    if (n == "uid" && !string.IsNullOrWhiteSpace(v)) Uid = v.Trim();
                }
            }
            catch (XmlException) { }
        }

        void ReadXmlFile(byte[] data, string name)
        {
            string text = Decode(data);
            if (text.Contains("<customMapSource"))
            {
                MapSources.Add((Path.GetFileName(name), data));
                return;
            }
            var events = CotParser.Parse(text);
            if (events.Count == 0) { Skipped.Add(name); return; }
            Events.AddRange(events.Where(ev => !ev.IsDelete));
        }

        void ReadKmz(byte[] data, string name)
        {
            using (var zip = new ZipArchive(new MemoryStream(data), ZipArchiveMode.Read))
            {
                var kmls = zip.Entries.Where(e => e.FullName.EndsWith(".kml", StringComparison.OrdinalIgnoreCase) && e.Length < MaxEntryBytes).ToList();
                if (kmls.Count == 0) { Skipped.Add(name + " (no KML inside)"); return; }
                foreach (var k in kmls) ReadKml(ReadEntry(k), name + "/" + k.FullName);
            }
        }

        // ---------- KML ----------

        void ReadKml(byte[] data, string name)
        {
            var doc = XDocument.Load(XmlReader.Create(new MemoryStream(data), Safe));
            var styles = new Dictionary<string, (int? line, int? fill)>();
            foreach (var st in doc.Descendants().Where(d => d.Name.LocalName == "Style" && d.Attribute("id") != null))
                styles["#" + (string)st.Attribute("id")] = StyleColors(st);
            // StyleMaps point at a "normal" style.
            foreach (var sm in doc.Descendants().Where(d => d.Name.LocalName == "StyleMap" && d.Attribute("id") != null))
            {
                var normal = sm.Elements().Where(e => e.Name.LocalName == "Pair")
                    .FirstOrDefault(pr => Child(pr, "key")?.Value.Trim() == "normal");
                string url = Child(normal, "styleUrl")?.Value.Trim();
                if (url != null && styles.TryGetValue(url, out var c)) styles["#" + (string)sm.Attribute("id")] = c;
            }

            int n = 0;
            foreach (var pm in doc.Descendants().Where(d => d.Name.LocalName == "Placemark"))
            {
                n++;
                string title = Child(pm, "name")?.Value.Trim() ?? "";
                string desc = Child(pm, "description")?.Value.Trim() ?? "";
                var (line, fill) = (default(int?), default(int?));
                var inline = pm.Elements().FirstOrDefault(e => e.Name.LocalName == "Style");
                if (inline != null) (line, fill) = StyleColors(inline);
                else
                {
                    string url = Child(pm, "styleUrl")?.Value.Trim();
                    if (url != null && styles.TryGetValue(url, out var c)) (line, fill) = c;
                }
                string baseUid = $"kml:{Uid}:{name}:{n}";
                int part = 0;
                foreach (var geom in pm.Descendants().Where(d => d.Name.LocalName == "Point" || d.Name.LocalName == "LineString" || d.Name.LocalName == "Polygon"))
                {
                    string uid = baseUid + (part++ == 0 ? "" : ":" + part);
                    var ev = new CotEvent { Uid = uid, Callsign = title, Remarks = StripTags(desc), How = "h-g-i-g-o" };
                    if (geom.Name.LocalName == "Point")
                    {
                        var pts = Coords(geom);
                        if (pts.Count == 0) continue;
                        ev.Type = "b-m-p-s-m";
                        ev.Lat = pts[0].Lat; ev.Lon = pts[0].Lon;
                        ev.StrokeArgb = line ?? fill;
                    }
                    else
                    {
                        var ring = geom.Name.LocalName == "Polygon"
                            ? geom.Descendants().FirstOrDefault(d => d.Name.LocalName == "outerBoundaryIs") ?? geom
                            : geom;
                        var pts = Coords(ring);
                        if (pts.Count < 2) continue;
                        ev.Type = "u-d-f";
                        ev.Points.AddRange(pts);
                        ev.Lat = pts.Average(p => p.Lat); ev.Lon = pts.Average(p => p.Lon);
                        ev.Closed = geom.Name.LocalName == "Polygon";
                        if (ev.Closed && (pts[0].Lat != pts[pts.Count - 1].Lat || pts[0].Lon != pts[pts.Count - 1].Lon)) ev.Points.Add(pts[0]);
                        ev.StrokeArgb = line ?? unchecked((int)0xFFFFFFFF);
                        if (ev.Closed) ev.FillArgb = fill;
                    }
                    Events.Add(ev);
                }
            }
        }

        static XElement Child(XElement e, string local) => e?.Elements().FirstOrDefault(c => c.Name.LocalName == local);

        static (int? line, int? fill) StyleColors(XElement style)
        {
            int? Get(string styleName)
            {
                var s = Child(style, styleName);
                string c = Child(s, "color")?.Value.Trim();
                if (c == null || c.Length != 8 || !uint.TryParse(c, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out uint abgr)) return null;
                if (styleName == "PolyStyle" && Child(s, "fill")?.Value.Trim() == "0") return 0;
                // KML is aabbggrr; the map wants aarrggbb.
                uint a = abgr >> 24, b = (abgr >> 16) & 0xFF, g = (abgr >> 8) & 0xFF, r = abgr & 0xFF;
                return unchecked((int)(a << 24 | r << 16 | g << 8 | b));
            }
            return (Get("LineStyle") ?? Get("IconStyle"), Get("PolyStyle"));
        }

        static List<GeoPoint> Coords(XElement e)
        {
            var list = new List<GeoPoint>();
            var c = e.Descendants().FirstOrDefault(d => d.Name.LocalName == "coordinates");
            if (c == null) return list;
            foreach (var tuple in c.Value.Split(new[] { ' ', '\n', '\r', '\t' }, StringSplitOptions.RemoveEmptyEntries))
            {
                var parts = tuple.Split(',');
                if (parts.Length >= 2
                    && double.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out double lon)
                    && double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out double lat))
                    list.Add(new GeoPoint(lat, lon));
            }
            return list;
        }

        static string StripTags(string s)
        {
            var sb = new StringBuilder(); bool tag = false;
            foreach (char ch in s) { if (ch == '<') tag = true; else if (ch == '>') tag = false; else if (!tag) sb.Append(ch); }
            return sb.ToString().Trim();
        }

        static string Decode(byte[] data)
        {
            // UTF-8 with or without BOM; good enough for CoT.
            return Encoding.UTF8.GetString(data).TrimStart('﻿');
        }
    }
}
