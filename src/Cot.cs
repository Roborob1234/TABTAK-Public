using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace ArmaTakMap
{
    public struct GeoPoint
    {
        public double Lat, Lon;
        public GeoPoint(double lat, double lon) { Lat = lat; Lon = lon; }
    }

    /// <summary>One parsed Cursor-on-Target event (only the parts this client draws).</summary>
    public class CotEvent
    {
        public string Uid = "";
        public string Type = "";
        public string How = "";
        public DateTime Time, Start, Stale;
        /// <summary>The &lt;event&gt; this was read from (null for KML and for what TABTAK made itself): v0.9.27 publishes
        /// a data package's CoT to a Data Sync mission as it came, with every detail.</summary>
        public System.Xml.Linq.XElement Source;
        public double Lat, Lon, Hae = double.NaN;
        public string Callsign = "";
        public string Remarks = "";
        public string GroupName = "", GroupRole = "";
        public double Course = double.NaN, Speed = double.NaN;
        public List<GeoPoint> Points = new List<GeoPoint>();
        public bool Closed;
        public double EllipseMajor, EllipseMinor, EllipseAngle;
        public bool HasEllipse;
        public int? StrokeArgb, FillArgb;
        public string DeleteTarget;
        public bool FromNmea;
        /// <summary>Sent by ArmaTAK (&lt;takv platform="ARMATAK"/&gt;): its course is the unit's facing, valid when standing still.</summary>
        public bool FromArmaTak;
        /// <summary>
        /// Whether the course is worth drawing as a heading line. A real EUD's GPS course means nothing at a standstill,
        /// so it is hidden below 0.3 m/s; ArmaTAK sends the unit's facing (getDir), which turning in place changes.
        /// </summary>
        public bool ShowsHeading => !double.IsNaN(Course) && (FromArmaTak || double.IsNaN(Speed) || Speed > 0.3);
        /// <summary>Arma's worldName (lower case) from ArmaTAK: &lt;__armatak world="altis"/&gt; or $PATAK,WORLD,altis.</summary>
        public string World;
        /// <summary>&lt;usericon iconsetpath&gt;: an ATAK iconset icon, e.g. an "ArmaTAK Markers" icon (ArmaIcons).</summary>
        public string IconsetPath;
        /// <summary>The Arma map marker class it was drawn from or is drawn as (&lt;__armatak marker="hd_flag"/&gt;).</summary>
        public string ArmaMarker;
        /// <summary>v0.9.31: the mod tag of a marker sent through ArmaTAK's marker API (&lt;__armatak api="myew"/&gt;), or null.</summary>
        public string ApiSource;
        // GeoChat (b-t-f)
        public string ChatRoom, ChatId, ChatSender, ChatSenderUid, MessageId, RemarksSource;
        /// <summary>Contact endpoint ("ip:port:tcp") where TAK clients send direct chat to this contact.</summary>
        public string Endpoint;

        /// <summary>The platform this item belongs to (&lt;link uid=.. relation="p-p"&gt;), e.g. the aircraft lasing an SPI.</summary>
        /// <summary>The &lt;detail&gt; element as received (for private ArmaTAK messages such as the radio state).</summary>
        public XElement Detail;
        public string ParentUid;
        /// <summary>MIL-STD-2525C SIDC from &lt;__milsym id&gt; (or &lt;__milicon id&gt;), upper case; null if none.</summary>
        public string Sidc;
        /// <summary>2525C text modifiers from &lt;unitmodifier code="T"&gt;text&lt;/unitmodifier&gt; (T, T1, H, W, AM ...).</summary>
        public Dictionary<string, string> Modifiers = new Dictionary<string, string>();
        /// <summary>Extra control point inside &lt;__milsym&gt;: the arrowhead width point of an axis of advance.</summary>
        public GeoPoint? MilsymPoint;
        /// <summary>&lt;strokeStyle value="dashed"/&gt; (2525C planned / anticipated graphics).</summary>
        public bool Dashed;
        /// <summary>The 2525C modifier, or "" if it is not set.</summary>
        public string Mod(string code) => Modifiers.TryGetValue(code, out var v) ? v : "";

        /// <summary>A CAS 9-line riding on this target marker (ATAK-MIL's &lt;nineline&gt;), or null.</summary>
        public NineLine NineLine;
        /// <summary>A MEDEVAC / CASEVAC 9-line request (ATAK's b-r-f-h-c with &lt;_medevac_&gt;), or null (v0.9.34).</summary>
        public Medevac Medevac;
        /// <summary>A video feed on this item (ATAK's &lt;__video&gt;): a pilot's TGP stream on their aircraft, a UAV feed
        /// (v0.9.35). Null when none, or when it isn't a stream address TABTAK would open.</summary>
        public VideoFeed Video;

        /// <summary>The sender asked for no label (&lt;hideLabel/&gt;).</summary>
        public bool HideLabel;
        /// <summary>A sensor point of interest: where a platform's laser or sensor is pointing.</summary>
        public bool IsSpi => Type.StartsWith("b-m-p-s-p-i");
        public bool IsChat => Type.StartsWith("b-t-f");

        public bool IsDelete => Type == "t-x-d-d" || DeleteTarget != null;
        public bool IsDrawing => Type.StartsWith("u-d-") || Type == "b-m-r" || HasEllipse || Points.Count > 1;
        /// <summary>The event had a &lt;track&gt; (course/speed): sent by something that moves.</summary>
        public bool HasTrack;

        /// <summary>
        /// A live position (Rob, v0.9.23: only these go stale; marks never do): a TAK user (contact endpoint), a
        /// machine-reported moving track (how m-*, with &lt;track&gt;: ArmaTAK units, ATAK/WinTAK PLI, UAVs), or a
        /// sensor/laser point. Everything else (markers, drawings, routes, graphics, 9-lines, Arma map markers, even
        /// a marker with a direction) is a mark, kept until it is deleted.
        /// </summary>
        public bool IsLive => !IsDrawing && (!string.IsNullOrEmpty(Endpoint)
                                             || (HasTrack && How.StartsWith("m-"))
                                             || IsSpi || Type.StartsWith("b-m-p-s-p-loc") || FromNmea);

        /// <summary>a-f / a-h / a-n / a-u ... the affiliation letter, or '\0' for non-atoms.</summary>
        public char Affiliation => Type.Length >= 3 && Type[0] == 'a' && Type[1] == '-' ? Type[2] : '\0';

        public string DisplayName => Medevac != null && !string.IsNullOrEmpty(Medevac.Title) ? Medevac.Title : !string.IsNullOrEmpty(Callsign) ? Callsign : Uid;
    }

    public static class CotParser
    {
        static readonly Regex XmlDecl = new Regex(@"<\?xml[^>]*\?>", RegexOptions.Compiled);
        static readonly XmlReaderSettings ReaderSettings = new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit,
            XmlResolver = null,
            ConformanceLevel = ConformanceLevel.Fragment,
            IgnoreComments = true,
        };

        /// <summary>Parses every &lt;event&gt; in a datagram or stream chunk. Bad XML returns an empty list.</summary>
        /// <summary>
        /// Arma's worldName, lower case, or null when it is not a plain name. worldNames are config class names
        /// (letters, digits, underscore); anything else is refused so a packet cannot smuggle a path or a line break
        /// into settings.ini or the map/elevation folders (security review S1).
        /// </summary>
        /// <summary>Most points kept for one drawing.</summary>
        public const int MaxPoints = 2000;

        public static string CleanWorld(string w)
        {
            w = (w ?? "").Trim().ToLowerInvariant();
            if (w.Length == 0 || w.Length > 64) return null;
            foreach (char c in w) if (!((c >= 'a' && c <= 'z') || (c >= '0' && c <= '9') || c == '_' || c == '-')) return null;
            return w;
        }

        public static List<CotEvent> Parse(string text)
        {
            var list = new List<CotEvent>();
            if (string.IsNullOrWhiteSpace(text)) return list;
            text = XmlDecl.Replace(text, "");
            try
            {
                using (var sr = new StringReader(text))
                using (var xr = XmlReader.Create(sr, ReaderSettings))
                {
                    xr.MoveToContent();
                    while (!xr.EOF)
                    {
                        if (xr.NodeType == XmlNodeType.Element && xr.LocalName == "event")
                        {
                            var el = (XElement)XNode.ReadFrom(xr);
                            var ev = FromElement(el);
                            if (ev != null) list.Add(ev);
                        }
                        else xr.Read();
                    }
                }
            }
            catch (XmlException) { /* partial or malformed packet: keep what parsed */ }
            return list;
        }

        static CotEvent FromElement(XElement e)
        {
            var ev = new CotEvent
            {
                Uid = (string)e.Attribute("uid") ?? "",
                Type = (string)e.Attribute("type") ?? "",
                How = (string)e.Attribute("how") ?? "",
                Time = ParseTime((string)e.Attribute("time")),
                Start = ParseTime((string)e.Attribute("start")),
                Stale = ParseTime((string)e.Attribute("stale")),
                Source = e,
            };
            var pt = e.Element("point");
            if (pt != null)
            {
                ev.Lat = D(pt, "lat");
                ev.Lon = D(pt, "lon");
                double hae = D(pt, "hae");
                if (!double.IsNaN(hae) && hae < 9999990) ev.Hae = hae;
            }
            var det = e.Element("detail");
            ev.Detail = det;
            if (det != null)
            {
                var c = det.Element("contact");
                if (c != null) { ev.Callsign = (string)c.Attribute("callsign") ?? ""; ev.Endpoint = (string)c.Attribute("endpoint"); }
                var g = det.Element("__group");
                if (g != null) { ev.GroupName = (string)g.Attribute("name") ?? ""; ev.GroupRole = (string)g.Attribute("role") ?? ""; }
                var t = det.Element("track");
                if (t != null) { ev.HasTrack = true; ev.Course = D(t, "course"); ev.Speed = D(t, "speed"); }
                var tv = det.Element("takv");
                if (tv != null && string.Equals((string)tv.Attribute("platform"), "ARMATAK", StringComparison.OrdinalIgnoreCase)) ev.FromArmaTak = true;
                var r = det.Element("remarks");
                if (r != null) { ev.Remarks = r.Value.Trim(); ev.RemarksSource = (string)r.Attribute("source"); }
                var at = det.Element("__armatak");
                if (at != null)
                {
                    var w = CleanWorld((string)at.Attribute("world")); if (w != null) ev.World = w;
                    string am = ((string)at.Attribute("marker") ?? "").Trim();
                    if (am.Length > 0 && am.Length <= 80) ev.ArmaMarker = am;
                    string api = CleanWorld((string)at.Attribute("api"));   // same rule: a plain lower-case name
                    if (api != null) ev.ApiSource = api;
                }
                string ip = ((string)det.Element("usericon")?.Attribute("iconsetpath") ?? "").Trim();
                if (ip.Length > 0 && ip.Length <= 300) ev.IconsetPath = ip;
                var chat = det.Element("__chat");
                if (chat != null)
                {
                    ev.ChatRoom = (string)chat.Attribute("chatroom");
                    ev.ChatId = (string)chat.Attribute("id");
                    ev.ChatSender = (string)chat.Attribute("senderCallsign");
                    ev.MessageId = (string)chat.Attribute("messageId");
                    var grp = chat.Element("chatgrp");
                    if (grp != null) { ev.ChatSenderUid = (string)grp.Attribute("uid0"); if (ev.ChatId == null) ev.ChatId = (string)grp.Attribute("uid1"); }
                }
                if (ev.ChatSenderUid == null && ev.Type.StartsWith("b-t-f")) ev.ChatSenderUid = (string)det.Element("link")?.Attribute("uid");
                var col = det.Element("color");
                if (col != null && int.TryParse((string)col.Attribute("argb"), NumberStyles.Integer, CultureInfo.InvariantCulture, out int ca)) ev.StrokeArgb = ca;
                var sc = det.Element("strokeColor");
                if (sc != null && int.TryParse((string)sc.Attribute("value"), NumberStyles.Integer, CultureInfo.InvariantCulture, out int s)) ev.StrokeArgb = s;
                var ss = det.Element("strokeStyle");
                if (ss != null) ev.Dashed = string.Equals(((string)ss.Attribute("value") ?? "").Trim(), "dashed", StringComparison.OrdinalIgnoreCase);
                var ms = det.Element("__milsym") ?? det.Element("__milicon");
                if (ms != null)
                {
                    string id = ((string)ms.Attribute("id") ?? "").Trim().ToUpperInvariant();
                    if (id.Length >= 10 && id.Length <= 30) ev.Sidc = id;
                    foreach (var um in ms.Elements("unitmodifier"))
                    {
                        string code = ((string)um.Attribute("code") ?? "").Trim().ToUpperInvariant();
                        string text = um.Value.Trim();
                        if (code.Length > 0 && code.Length <= 4 && text.Length > 0) ev.Modifiers[code] = text.Length > 120 ? text.Substring(0, 120) : text;
                    }
                    var mp = (string)ms.Element("link")?.Attribute("point");
                    if (mp != null)
                    {
                        var parts = mp.Split(',');
                        if (parts.Length >= 2 && TryD(parts[0], out double la) && TryD(parts[1], out double lo)) ev.MilsymPoint = new GeoPoint(la, lo);
                    }
                }
                var fc = det.Element("fillColor");
                if (fc != null && int.TryParse((string)fc.Attribute("value"), NumberStyles.Integer, CultureInfo.InvariantCulture, out int f)) ev.FillArgb = f;

                foreach (var link in det.Elements("link"))
                {
                    string p = (string)link.Attribute("point");
                    if (p != null)
                    {
                        if (ev.Points.Count >= MaxPoints) continue;   // security review S3: bounded drawings
                        var parts = p.Split(',');
                        if (parts.Length >= 2 && TryD(parts[0], out double la) && TryD(parts[1], out double lo))
                            ev.Points.Add(new GeoPoint(la, lo));
                    }
                    else if (ev.Type == "t-x-d-d" && link.Attribute("uid") != null)
                    {
                        ev.DeleteTarget = (string)link.Attribute("uid");
                    }
                    else if (link.Attribute("uid") != null && (string)link.Attribute("relation") == "p-p" && ev.ParentUid == null)
                    {
                        ev.ParentUid = (string)link.Attribute("uid");
                    }
                }
                ev.HideLabel = det.Element("hideLabel") != null;
                try { ev.Video = VideoFeed.FromDetail(det); } catch { ev.Video = null; }
                if (det.Element("nineline") != null) { try { ev.NineLine = NineLine.FromDetail(det); } catch { ev.NineLine = null; } }
                if (det.Element("_medevac_") != null || ev.Type.StartsWith(Medevac.CotType))
                {
                    try { ev.Medevac = Medevac.FromDetail(det) ?? (ev.Type.StartsWith(Medevac.CotType) ? new Medevac { Title = ev.Callsign, Callsign = ev.Callsign } : null); }
                    catch { ev.Medevac = null; }
                }
                if (det.Element("__forcedelete") != null && ev.DeleteTarget == null && ev.Type == "t-x-d-d")
                    ev.DeleteTarget = ev.Uid;

                var ell = det.Element("shape")?.Element("ellipse");
                if (ell != null)
                {
                    ev.EllipseMajor = D(ell, "major");
                    ev.EllipseMinor = D(ell, "minor");
                    ev.EllipseAngle = D(ell, "angle");
                    if (double.IsNaN(ev.EllipseAngle)) ev.EllipseAngle = 0;
                    ev.HasEllipse = ev.EllipseMajor > 0 && ev.EllipseMinor > 0;
                }
            }
            if (ev.Type == "u-d-r") ev.Closed = true;
            else if (ev.Points.Count > 2)
            {
                var a = ev.Points[0]; var b = ev.Points[ev.Points.Count - 1];
                ev.Closed = Math.Abs(a.Lat - b.Lat) < 1e-9 && Math.Abs(a.Lon - b.Lon) < 1e-9;
            }
            if (string.IsNullOrEmpty(ev.Uid)) return null;
            return ev;
        }

        static double D(XElement e, string attr)
            => TryD((string)e.Attribute(attr), out double v) ? v : double.NaN;

        static bool TryD(string s, out double v)
            => double.TryParse(s?.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out v);

        static DateTime ParseTime(string s)
        {
            if (s != null && DateTime.TryParse(s, CultureInfo.InvariantCulture,
                DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var t))
                return t;
            return DateTime.MinValue;
        }
    }

    /// <summary>The NMEA sentences ArmaTAK sends in "WinTAK" GNSS mode, turned into a self-position event.</summary>
    public class NmeaState
    {
        public double Lat = double.NaN, Lon = double.NaN, Alt = double.NaN, Course = double.NaN, SpeedMs = double.NaN;
        /// <summary>Last $--HDT true heading; once any has arrived it is used instead of RMC's course.</summary>
        public double Heading = double.NaN;
        bool HeadingSeen;
        /// <summary>The terrain from ArmaTAK's $PATAK,WORLD sentence.</summary>
        public string World;

        /// <summary>Returns an event when a sentence carried a usable fix.</summary>
        public CotEvent Feed(string text)
        {
            bool got = false;
            foreach (var raw in text.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
            {
                var line = raw.Trim();
                int star = line.IndexOf('*');
                if (star > 0) line = line.Substring(0, star);
                var f = line.Split(',');
                if (f[0] == "$PATAK" && f.Length >= 3 && f[1] == "WORLD") { var w = CotParser.CleanWorld(f[2]); if (w != null) World = w; continue; }
                // True heading (ArmaTAK's unit facing), sent after RMC: it holds when standing still, where RMC's course doesn't.
                if (f[0].Length == 6 && f[0].EndsWith("HDT") && f.Length >= 2)
                {
                    if (double.TryParse(f[1], NumberStyles.Float, CultureInfo.InvariantCulture, out double hdt)) { Heading = hdt; HeadingSeen = true; }
                    continue;
                }
                if (f.Length < 7 || f[0].Length < 6) continue;
                string kind = f[0].Substring(3);
                if (kind == "RMC" && f.Length >= 9 && f[2] == "A")
                {
                    if (LatLon(f[3], f[4], f[5], f[6])) got = true;
                    if (double.TryParse(f[7], NumberStyles.Float, CultureInfo.InvariantCulture, out double kn)) SpeedMs = kn * 0.514444;
                    if (double.TryParse(f[8], NumberStyles.Float, CultureInfo.InvariantCulture, out double crs)) Course = crs;
                }
                else if (kind == "GGA" && f.Length >= 10 && f[6] != "0")
                {
                    if (LatLon(f[2], f[3], f[4], f[5])) got = true;
                    // GGA altitude is above the geoid; add the geoid separation (field 11) to get HAE. ArmaTAK
                    // sends its HAE here with a separation of 0, so its value is used as HAE unchanged.
                    if (double.TryParse(f[9], NumberStyles.Float, CultureInfo.InvariantCulture, out double alt))
                        Alt = alt + (f.Length > 11 && double.TryParse(f[11], NumberStyles.Float, CultureInfo.InvariantCulture, out double sep) ? sep : 0);
                }
            }
            if (!got || double.IsNaN(Lat)) return null;
            var now = DateTime.UtcNow;
            return new CotEvent
            {
                Uid = "SELF-NMEA", Type = "a-f-G-U-C-I", How = "m-g", Callsign = "Me",
                Time = now, Start = now, Stale = now.AddMinutes(2),
                Lat = Lat, Lon = Lon, Hae = Alt, Course = HeadingSeen ? Heading : Course, Speed = SpeedMs, FromNmea = true, World = World,
            };
        }

        bool LatLon(string lat, string ns, string lon, string ew)
        {
            if (!Dm(lat, 2, out double la) || !Dm(lon, 3, out double lo)) return false;
            Lat = ns == "S" ? -la : la;
            Lon = ew == "W" ? -lo : lo;
            return true;
        }

        static bool Dm(string s, int degDigits, out double v)
        {
            v = 0;
            if (string.IsNullOrEmpty(s) || s.Length < degDigits + 2) return false;
            if (!int.TryParse(s.Substring(0, degDigits), NumberStyles.Integer, CultureInfo.InvariantCulture, out int d)) return false;
            if (!double.TryParse(s.Substring(degDigits), NumberStyles.Float, CultureInfo.InvariantCulture, out double m)) return false;
            v = d + m / 60.0;
            return true;
        }
    }
}
