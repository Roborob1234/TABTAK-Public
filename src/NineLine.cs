using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Security;
using System.Text;
using System.Xml.Linq;

namespace ArmaTakMap
{
    /// <summary>
    /// A CAS 9-line in ATAK-MIL's CoT form (v0.9.15, Rob). ATAK-MIL broadcasts a 9-line as the target marker itself
    /// (an a-h-G event) carrying the whole 9-line in a &lt;nineline&gt; detail element, together with the IP
    /// (b-m-p-c-ip) and egress (b-m-p-c-cp) points that element names by uid. ArmaTAK reads exactly this
    /// (src/ninelines.rs, tests from captured ATAK-MIL 5.8 9-lines) and fills the JTAC's BCE 9-line page; ATAK-MIL
    /// users see a 9-line they can open; plain ATAK/WinTAK users see the target, IP and egress as markers.
    ///
    /// Headings (line 2, egress heading) are degrees magnetic, line 3 and the egress distance are metres when measured
    /// from a point, and a keyhole IP's line 3 is km for rotary wing, NM for fixed wing, as ATAK-MIL writes them.
    /// </summary>
    public class NineLine
    {
        /// <summary>ATAK-MIL's mark types, by line_7 index (the same list ArmaTAK's fnc_onNineLine uses).</summary>
        public static readonly string[] MarkTypes =
        {
            "NO MARK", "LASER HAND OFF", "LASER", "IR SPARKLE", "VDL TALK ON", "TRP",
            "IDF", "DIRECT FIRE", "SMOKE", "TALK ON", "LINK 16", "BEACON",
            "MARK OF OPPORTUNITY", "FIRE", "WHITE PHOS", "ILLUM",
        };

        /// <summary>Munitions offered by the builder: category, ATAK name, ATAK description. "Rotary" = rotary wing.</summary>
        public static readonly (string Category, string Name, string Description)[] Munitions =
        {
            ("GBU", "GBU-12", "(500-lb LGB)"),
            ("GBU", "GBU-16", "(1000-lb LGB)"),
            ("GBU", "GBU-38", "(500-lb JDAM)"),
            ("GBU", "GBU-31", "(2000-lb JDAM)"),
            ("GBU", "GBU-54", "(500-lb LJDAM)"),
            ("Bomb", "Mk-82", "(500-lb GP)"),
            ("Bomb", "Mk-84", "(2000-lb GP)"),
            ("Missile", "AGM-65 Maverick", "(AGM)"),
            ("Missile", "AGM-114 Hellfire", "(AGM)"),
            ("Gun", "GAU-8 30mm", "(gun)"),
            ("Rotary", "AGM-114 Hellfire", "(range: 8000m)"),
            ("Rotary", "2.75\" Hydra (M151)", "(range: 5000m)"),
            ("Rotary", "2.75\" Flechette (M255)", "(range: 1000m)"),
            ("Rotary", "30mm (M230)", "(range: 1500m)"),
        };

        public static readonly string[] KeyholeLetters = { "A", "B", "C", "D" };

        public string Title = "9-Line 1";
        /// <summary>Type of control, 1-3 (cas_toc).</summary>
        public int Toc = 2;
        /// <summary>Method of attack, "BOT" or "BOC" (cas_moc).</summary>
        public string Moc = "BOT";
        /// <summary>Line 1: the IP/BP name, and the uid of its b-m-p-c-ip point ("" for a keyhole: "Keyhole A".."D").</summary>
        public string IpName = "IP 1", IpUid = "";
        /// <summary>Lines 2 and 3 as sent: magnetic heading IP -> target, distance (metres from a point; km/NM for a keyhole).</summary>
        public string Line2 = "", Line3 = "";
        /// <summary>Line 5.</summary>
        public string Description = "";
        /// <summary>Line 7: index into MarkTypes, and the laser code (1111-1788) or "".</summary>
        public int Mark;
        public string LaserCode = "";
        /// <summary>Line 8: the nearest friendly's uid (closestUID).</summary>
        public string ClosestUid = "";
        /// <summary>Line 9: egress name and the uid of its b-m-p-c-cp point ("" for a keyhole), magnetic heading and metres from the target.</summary>
        public string EgressName = "Egress 1", EgressUid = "", EgressHeading = "", EgressDistance = "";
        /// <summary>"L Pull", "R Pull" or "".</summary>
        public string Pull = "";
        /// <summary>Egress altitude block, ft.</summary>
        public bool UseBlock;
        public int BlockLow, BlockHigh;
        /// <summary>Final attack heading: offset (from the bearing nearest friendly -> target when tracking the friendly, else a true heading), cone width.</summary>
        public bool HasFah, FahReciprocal, FahTracksFriendly = true;
        public int FahOffset, FahWidth = 30;
        /// <summary>Danger close initials, "" when not danger close.</summary>
        public string Dci = "";
        public string MunitionCategory = "GBU", Munition = "GBU-12", MunitionDescription = "(500-lb LGB)";
        public int MunitionCount = 1;
        /// <summary>Threats around the target as ATAK sends them ("grid,status,type,uid,true,lat lon"), kept for display and re-sending.</summary>
        public List<string> Threats = new List<string>();
        /// <summary>The target's own weapons (&lt;targetMunitions&gt;), names only, for display.</summary>
        public List<string> TargetWeapons = new List<string>();
        /// <summary>Who built it.</summary>
        public string CreatorUid = "", CreatorCallsign = "";

        public bool IsKeyholeIp => KeyholeIndex(IpName) >= 0 && string.IsNullOrEmpty(IpUid);
        public bool IsKeyholeEgress => KeyholeIndex(EgressName) >= 0 && string.IsNullOrEmpty(EgressUid);
        public bool Rotary => string.Equals(MunitionCategory, "Rotary", StringComparison.OrdinalIgnoreCase);

        public NineLine Clone()
        {
            var c = (NineLine)MemberwiseClone();
            c.Threats = new List<string>(Threats);
            c.TargetWeapons = new List<string>(TargetWeapons);
            return c;
        }

        /// <summary>"Keyhole C" -> 2 (A north, B east, C south, D west of the target); -1 if not a keyhole.</summary>
        public static int KeyholeIndex(string name)
        {
            var parts = (name ?? "").Trim().ToUpperInvariant().Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length != 2 || parts[0] != "KEYHOLE") return -1;
            return Array.IndexOf(KeyholeLetters, parts[1]);
        }

        /// <summary>A valid laser code: four digits 1111-1788, first 1, second 1-7, third and fourth 1-8 (as ArmaTAK checks).</summary>
        public static bool ValidLaserCode(string code)
        {
            if (code == null || code.Length != 4 || !code.All(char.IsDigit)) return false;
            int d(int i) => code[i] - '0';
            return d(0) == 1 && d(1) >= 1 && d(1) <= 7 && d(2) >= 1 && d(2) <= 8 && d(3) >= 1 && d(3) <= 8;
        }

        static string F(double v, string fmt = "0.0##########") => v.ToString(fmt, CultureInfo.InvariantCulture);
        static string X(string s) => SecurityElement.Escape(s ?? "");
        static string B(bool b) => b ? "true" : "false";

        /// <summary>
        /// Works out lines 2 and 3 and the egress heading/distance from the points (true bearings turned magnetic with
        /// WMM2025 at the target). ip/egress are null for keyholes; keyholeDistance is km (rotary) or NM.
        /// </summary>
        public void Compute(double tLat, double tLon, GeoPoint? ip, GeoPoint? egress, double keyholeDistance, DateTime? when = null)
        {
            if (ip is GeoPoint i)
            {
                Line2 = F(Magnetic.ToMagnetic(GeoMath.Bearing(i.Lat, i.Lon, tLat, tLon), tLat, tLon, when));
                Line3 = F(GeoMath.Distance(i.Lat, i.Lon, tLat, tLon));
            }
            else
            {
                // A keyhole IP lies north (A), east (B), south (C) or west (D) of the target, so the attack heads the other way:
                // ATAK-MIL wrote line_2="0.0" for Keyhole C.
                int k = KeyholeIndex(IpName);
                Line2 = k >= 0 ? F((k * 90 + 180) % 360) : "";
                Line3 = keyholeDistance > 0 ? F(keyholeDistance, "0.0##") : "";
            }
            if (egress is GeoPoint e)
            {
                EgressHeading = F(Math.Round(Magnetic.ToMagnetic(GeoMath.Bearing(tLat, tLon, e.Lat, e.Lon), tLat, tLon, when)), "0.0");
                EgressDistance = F(GeoMath.Distance(tLat, tLon, e.Lat, e.Lon));
            }
            else { EgressHeading = ""; EgressDistance = ""; }
        }

        /// <summary>The &lt;nineline&gt; element, attributes named and spelt as ATAK-MIL 5.8 writes them.</summary>
        public string Element()
        {
            var sb = new StringBuilder();
            void A(string name, string value) => sb.Append(' ').Append(name).Append("=\"").Append(X(value)).Append('"');
            sb.Append("<nineline");
            A("cas_moc", Moc); A("cas_title", Title); A("line_9_pull", Pull); A("cas_toc", Toc.ToString(CultureInfo.InvariantCulture));
            A("closestUID", ClosestUid); A("show_gtl", "false"); A("remarks_fahDisplayEnabled", B(HasFah)); A("hasMunition", B(!string.IsNullOrEmpty(Munition)));
            A("show_aim", "false"); A("display_flags", "1"); A("remarks_fahWidth", FahWidth.ToString(CultureInfo.InvariantCulture)); A("hasFAH", B(HasFah));
            A("show_fah", B(HasFah)); A("show_stat", "true"); A("line_1", IpName);
            if (EgressDistance.Length > 0) A("line_9_distance", EgressDistance);
            A("line_2", Line2); A("show_ttt", "false"); A("line_dci", Dci);
            if (EgressHeading.Length > 0) A("line_9_heading", EgressHeading);
            A("line_5_description", Description); A("show_calls", "false"); A("offset", "0");
            A("line_7_safetyzoneenabled", "false"); A("line_9", EgressName); A("line_1_uid", IpUid);
            if (UseBlock) { A("line_9_blockL", BlockLow.ToString(CultureInfo.InvariantCulture)); }
            A("line_7", Mark.ToString(CultureInfo.InvariantCulture)); A("line_7_code", LaserCode); A("line_3", Line3);
            A("fahTracksFriendly", B(FahTracksFriendly)); A("line_9_uid", EgressUid); A("show_aca", "false");
            A("fahTracksClosestFriendly", B(FahTracksFriendly));
            if (UseBlock) A("line_9_blockH", BlockHigh.ToString(CultureInfo.InvariantCulture));
            A("designatorUID", ClosestUid); A("fah_has_reciprocal", B(FahReciprocal)); A("remarks_fahOffsetAngle", FahOffset.ToString(CultureInfo.InvariantCulture));
            A("closestLocked", "true"); A("line_9_useBlock", B(UseBlock)); A("line_6_index", "0"); A("show_txt", "false"); A("line_7_other", "");
            sb.Append('>');
            for (int i = 0; i < Threats.Count && i < 20; i++) sb.Append($"<ninelinestatMap threat{i}=\"{X(Threats[i])}\"/>");
            if (!string.IsNullOrEmpty(Munition))
                sb.Append($"<nineLineMunitions><category name=\"{X(MunitionCategory)}\"><weapon standing=\"0\" countPos=\"0\" name=\"{X(Munition)}[{Math.Max(1, MunitionCount)}]\" description=\"{X(MunitionDescription)}\" prone=\"0\"/></category></nineLineMunitions>");
            sb.Append("</nineline>");
            return sb.ToString();
        }

        static readonly Dictionary<string, string> Empty = new Dictionary<string, string>();

        /// <summary>Reads a &lt;nineline&gt; element (from ATAK-MIL, another TABTAK, or mymarkers.cot). Tolerant: unknown or missing attributes are skipped.</summary>
        public static NineLine FromDetail(XElement detail)
        {
            var nl = detail?.Element("nineline");
            if (nl == null) return null;
            string A(string name) => (string)nl.Attribute(name) ?? "";
            int I(string name, int def) => int.TryParse(A(name), NumberStyles.Integer, CultureInfo.InvariantCulture, out int v) ? v
                : double.TryParse(A(name), NumberStyles.Float, CultureInfo.InvariantCulture, out double d) && !double.IsNaN(d) ? (int)Math.Round(d) : def;
            var n = new NineLine
            {
                Title = A("cas_title"), Moc = A("cas_moc"), Toc = Math.Max(1, Math.Min(3, I("cas_toc", 2))),
                IpName = A("line_1"), IpUid = A("line_1_uid"), Line2 = A("line_2"), Line3 = A("line_3"),
                Description = A("line_5_description"), Mark = Math.Max(0, I("line_7", 0)), LaserCode = A("line_7_code"),
                ClosestUid = A("closestUID"),
                EgressName = A("line_9"), EgressUid = A("line_9_uid"), EgressHeading = A("line_9_heading"), EgressDistance = A("line_9_distance"),
                Pull = A("line_9_pull"), UseBlock = A("line_9_useBlock") == "true", BlockLow = I("line_9_blockL", 0), BlockHigh = I("line_9_blockH", 0),
                HasFah = A("hasFAH") == "true", FahOffset = I("remarks_fahOffsetAngle", 0), FahWidth = I("remarks_fahWidth", 30),
                FahReciprocal = A("fah_has_reciprocal") == "true",
                FahTracksFriendly = (A("fahTracksClosestFriendly").Length > 0 ? A("fahTracksClosestFriendly") : A("fahTracksFriendly")) != "false",
                Dci = A("line_dci"),
            };
            if (!n.UseBlock && (n.BlockLow > 0 || n.BlockHigh > 0)) n.UseBlock = A("line_9_useBlock").Length == 0;
            foreach (var s in nl.Elements("ninelinestatMap").SelectMany(e => e.Attributes()).Where(a => a.Name.LocalName.StartsWith("threat")))
                n.Threats.Add(s.Value);
            var weapon = nl.Element("nineLineMunitions")?.Elements("category").SelectMany(c => c.Elements("weapon").Select(w => (c, w))).FirstOrDefault();
            if (weapon?.w != null)
            {
                string name = (string)weapon.Value.w.Attribute("name") ?? "";
                int br = name.IndexOf('[');
                n.Munition = (br >= 0 ? name.Substring(0, br) : name).Trim();
                if (br >= 0 && int.TryParse(name.Substring(br + 1).TrimEnd(']'), out int count)) n.MunitionCount = count;
                n.MunitionDescription = (string)weapon.Value.w.Attribute("description") ?? "";
                n.MunitionCategory = (string)weapon.Value.c.Attribute("name") ?? "";
            }
            else { n.Munition = ""; n.MunitionCategory = ""; n.MunitionDescription = ""; }
            n.TargetWeapons = detail.Element("targetMunitions")?.Descendants("weapon").Select(w => ((string)w.Attribute("name") ?? "").Split('[')[0].Trim())
                .Where(s => s.Length > 0).ToList() ?? new List<string>();
            n.CreatorUid = (string)detail.Element("creator")?.Attribute("uid") ?? "";
            n.CreatorCallsign = (string)detail.Element("creator")?.Attribute("callsign") ?? "";
            return n;
        }

        /// <summary>
        /// The target event, laid out like ATAK-MIL's: status, archive, the &lt;nineline&gt;, a link and creator naming the
        /// JTAC, the 2525C hostile icon, and the target's callsign. hae is the target elevation in metres HAE (line 4).
        /// </summary>
        public static string TargetCot(CotEvent t)
        {
            var n = t.NineLine;
            var now = DateTime.UtcNow;
            string T(DateTime d) => d.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ss.fffZ", CultureInfo.InvariantCulture);
            string hae = double.IsNaN(t.Hae) ? "9999999.0" : t.Hae.ToString("0.0", CultureInfo.InvariantCulture);
            string type = t.Type.StartsWith("a-h") ? t.Type : "a-h-G";
            string creatorType = "a-f-G-U-C";
            var sb = new StringBuilder();
            sb.Append("<?xml version=\"1.0\" encoding=\"UTF-8\"?>");
            sb.Append($"<event version=\"2.0\" uid=\"{X(t.Uid)}\" type=\"{X(type)}\" how=\"h-g-i-g-o\" time=\"{T(now)}\" start=\"{T(now)}\" stale=\"{T(now + CotWriter.MarkLife)}\">");
            sb.Append($"<point lat=\"{t.Lat.ToString("0.0000000", CultureInfo.InvariantCulture)}\" lon=\"{t.Lon.ToString("0.0000000", CultureInfo.InvariantCulture)}\" hae=\"{hae}\" ce=\"9999999.0\" le=\"9999999.0\"/>");
            sb.Append("<detail><status readiness=\"true\"/><archive/>");
            sb.Append(n.Element());
            sb.Append($"<remarks>{X(t.Remarks)}</remarks><color argb=\"-1\"/>");
            if (!string.IsNullOrEmpty(n.CreatorUid))
            {
                sb.Append($"<link uid=\"{X(n.CreatorUid)}\" production_time=\"{T(now)}\" type=\"{creatorType}\" parent_callsign=\"{X(n.CreatorCallsign)}\" relation=\"p-p\"/>");
                sb.Append($"<creator uid=\"{X(n.CreatorUid)}\" callsign=\"{X(n.CreatorCallsign)}\" time=\"{T(now)}\" type=\"{creatorType}\"/>");
            }
            sb.Append($"<usericon iconsetpath=\"COT_MAPPING_2525C/a-h/{X(type)}\"/>");
            if (!double.IsNaN(t.Hae)) sb.Append("<precisionlocation altsrc=\"DTED2\"/>");
            sb.Append("<targetMunitions munitionVisibility=\"false\"/>");
            sb.Append($"<contact callsign=\"{X(t.Callsign)}\"/><__tabtak/>");
            sb.Append("</detail></event>");
            return sb.ToString();
        }

        /// <summary>ATAK-MIL's target name: "TGT.&lt;day&gt;.&lt;hhmmss&gt;" in UTC, e.g. TGT.21.040522.</summary>
        public static string TargetName(DateTime utc) => "TGT." + utc.ToUniversalTime().ToString("dd.HHmmss", CultureInfo.InvariantCulture);

        static double D(string s) => double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out double v) ? v : double.NaN;

        /// <summary>Line 3 as words: metres from a point, km (rotary) or NM for a keyhole.</summary>
        public string DistanceText()
        {
            double v = D(Line3);
            if (double.IsNaN(v)) return "-";
            if (v >= 100) return GeoMath.FormatDistance(v) + $" ({v / 1852:0.0} NM)";
            return Rotary ? $"{v:0.0} km" : $"{v:0.0} NM";
        }

        static string Deg(string s) { double v = D(s); return double.IsNaN(v) ? "-" : $"{((Math.Round(v) % 360) + 360) % 360:000}°M"; }

        /// <summary>
        /// The 9-line as the lines a JTAC reads out. lookup finds a contact by uid (for the nearest friendly); elevation is the
        /// target's in metres MSL (NaN if unknown).
        /// </summary>
        public List<string> Lines(CotEvent target, Func<string, CotEvent> lookup)
        {
            var l = new List<string>();
            string munition = string.IsNullOrEmpty(Munition) ? "" : $", {Munition}" + (MunitionCount > 1 ? $" x{MunitionCount}" : "");
            l.Add($"Game plan: Type {Toc}, {Moc}{munition}");
            l.Add("1  IP/BP: " + (string.IsNullOrEmpty(IpName) ? "-" : IpName));
            l.Add("2  Heading: " + Deg(Line2));
            l.Add("3  Distance: " + DistanceText());
            double msl = double.IsNaN(target.Hae) ? double.NaN : Geoid.MslFromHae(target.Hae, target.Lat, target.Lon);
            l.Add("4  Elevation: " + (double.IsNaN(msl) ? "-" : Units.FtMsl(msl)));
            l.Add("5  Target: " + (string.IsNullOrEmpty(Description) ? "-" : Description));
            l.Add("6  Location: " + Mgrs.FromLatLon(target.Lat, target.Lon));
            string mark = Mark >= 0 && Mark < MarkTypes.Length ? MarkTypes[Mark] : "-";
            if (ValidLaserCode(LaserCode)) mark += " " + LaserCode;
            l.Add("7  Mark: " + mark);
            var fr = string.IsNullOrEmpty(ClosestUid) ? null : lookup?.Invoke(ClosestUid);
            if (fr != null)
            {
                double brg = Magnetic.ToMagnetic(GeoMath.Bearing(target.Lat, target.Lon, fr.Lat, fr.Lon), target.Lat, target.Lon);
                l.Add($"8  Friendlies: {fr.DisplayName}, {brg:000}°M {GeoMath.FormatDistance(GeoMath.Distance(target.Lat, target.Lon, fr.Lat, fr.Lon))}");
            }
            else l.Add("8  Friendlies: " + (string.IsNullOrEmpty(ClosestUid) ? "-" : "not on this map"));
            var eg = new List<string> { string.IsNullOrEmpty(EgressName) ? "-" : EgressName };
            if (EgressHeading.Length > 0) eg.Add(Deg(EgressHeading));
            if (Pull.Length > 0) eg.Add(Pull);
            if (UseBlock) eg.Add($"block {BlockLow:#,0}-{BlockHigh:#,0} ft");
            l.Add("9  Egress: " + string.Join(", ", eg));
            var rem = new List<string>();
            if (HasFah) rem.Add($"FAH {(FahTracksFriendly ? "friendly " : "")}{(FahOffset >= 0 ? "+" : "")}{FahOffset}° ±{FahWidth / 2}°" + (FahReciprocal ? " or reciprocal" : ""));
            if (Dci.Length > 0) rem.Add("Danger close " + Dci);
            foreach (var t in Threats) { var p = t.Split(','); if (p.Length >= 3) rem.Add($"Threat {p[2].Trim()} ({p[1].Trim()})"); }
            if (TargetWeapons.Count > 0) rem.Add("Target weapons " + string.Join(", ", TargetWeapons));
            l.Add("Remarks: " + (rem.Count == 0 ? "-" : string.Join("; ", rem)));
            if (!string.IsNullOrEmpty(CreatorCallsign)) l.Add("From " + CreatorCallsign);
            return l;
        }
    }
}
