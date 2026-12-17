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
    /// A 9-line MEDEVAC / CASEVAC request in ATAK's own CoT form (Rob, v0.9.34). ATAK sends it as a point of type
    /// b-r-f-h-c at the pick-up site carrying a &lt;_medevac_&gt; detail; the attribute names and values below are
    /// the ones ATAK-CIV's MedicalDetailHandler / MedLineView write and read (checked against its source), so ATAK and
    /// WinTAK open a TABTAK request as their own MEDEVAC 9-line and TABTAK reads theirs.
    ///
    /// Line 1 is the point itself (MGRS). Line 2's call sign is the event's &lt;contact callsign&gt; (ATAK keeps the
    /// marker's title separately, in title=), its frequency freq=. Lines 3, 5 and 8 are counts; line 4 and 9 flags;
    /// line 6 security and line 7 marking are indexes into ATAK's lists. ZMIST casualty cards ride in
    /// &lt;zMistsMap&gt;&lt;zMist title z m i s t/&gt;&lt;/zMistsMap&gt;.
    /// </summary>
    public class Medevac
    {
        public const string CotType = "b-r-f-h-c";

        /// <summary>Line 6, ATAK's "security" list (index sent).</summary>
        public static readonly string[] SecurityChoices =
        {
            "N - No enemy troops in area", "P - Possible enemy troops in area",
            "E - Enemy troops, approach with caution", "X - Enemy troops, armed escort required",
        };
        /// <summary>Line 7, ATAK's "hlz_marking" list (index sent); 3 (None) is ATAK's default.</summary>
        public static readonly string[] MarkingChoices = { "A - Panels", "B - Pyrotechnic signal", "C - Smoke", "D - None", "E - Other" };
        public static readonly string[] Directions = { "N", "E", "S", "W" };

        public string Title = "MEDEVAC 1";
        /// <summary>CASEVAC (casevac="true": any vehicle, no dedicated medical asset) rather than MEDEVAC.</summary>
        public bool Casevac;
        /// <summary>Line 2: call sign (the event's contact callsign) and frequency.</summary>
        public string Callsign = "", Freq = "";
        /// <summary>Line 3: patients by precedence (ATAK: A urgent, B priority, C routine).</summary>
        public int Urgent, Priority, Routine;
        /// <summary>Line 4: special equipment.</summary>
        public bool EquipNone = true, Hoist, Extraction, Ventilator, EquipOther;
        public string EquipDetail = "";
        /// <summary>Line 5: patients by type.</summary>
        public int Litter, Ambulatory;
        /// <summary>Line 6: index into SecurityChoices.</summary>
        public int Security;
        /// <summary>Line 7: index into MarkingChoices, and the "other" text.</summary>
        public int Marking = 3;
        public string MarkingOther = "";
        /// <summary>Line 8: patients by nationality and status (ATAK's US/non-US fields: own military, own civilian, other military, other civilian, EPW, child).</summary>
        public int UsMilitary, UsCivilian, NonUsMilitary, NonUsCivilian, Epw, Child;
        /// <summary>Line 9: terrain at the pick-up site.</summary>
        public bool TerrainNone = true, Slope, Rough, Loose, TerrainOther;
        public string SlopeDir = "N", TerrainDetail = "";
        public string Remarks = "";
        /// <summary>HLZ brief (ATAK's HLZ page).</summary>
        public string MarkedBy = "", Obstacles = "", WindsFrom = "", Friendlies = "", Enemy = "", HlzRemarks = "";
        public List<ZMist> ZMists = new List<ZMist>();
        /// <summary>Who sent it (the &lt;link relation="p-p"&gt;): uid and callsign.</summary>
        public string SenderUid = "", SenderCallsign = "";

        public class ZMist
        {
            public string Title = "ZMIST1", Z = "", M = "", I = "", S = "", T = "";
            public ZMist Clone() => (ZMist)MemberwiseClone();
            public bool Empty => (Z + M + I + S + T).Trim().Length == 0;
        }

        public int Patients => Urgent + Priority + Routine;
        public string Kind => Casevac ? "CASEVAC" : "MEDEVAC";

        public Medevac Clone()
        {
            var c = (Medevac)MemberwiseClone();
            c.ZMists = ZMists.Select(z => z.Clone()).ToList();
            return c;
        }

        /// <summary>Most casualty cards sent (keeps the CoT well under ArmaTAK's 8 KB relay limit).</summary>
        public const int MaxZMists = 8;
        const int MaxText = 120;

        static string X(string s) => SecurityElement.Escape(s ?? "");
        static string Cap(string s, int n = MaxText) { s = (s ?? "").Trim(); return s.Length > n ? s.Substring(0, n) : s; }
        static string I(int v) => v.ToString(CultureInfo.InvariantCulture);

        /// <summary>The &lt;_medevac_&gt; element, as ATAK's MedicalDetailHandler writes it (zero counts and false flags left out).</summary>
        public string Element()
        {
            var sb = new StringBuilder("<_medevac_");
            void A(string name, string value) => sb.Append(' ').Append(name).Append("=\"").Append(X(value)).Append('"');
            void N(string name, int v) { if (v > 0) A(name, I(Math.Min(v, 999))); }
            void F(string name, bool v) { if (v) A(name, "true"); }
            A("casevac", Casevac ? "true" : "false");
            A("title", Cap(Title, 60));
            if (Remarks.Trim().Length > 0) A("medline_remarks", Cap(Remarks, 400));
            A("freq", Cap(Freq, 20).Length > 0 ? Cap(Freq, 20) : "0.0");
            N("urgent", Urgent); N("priority", Priority); N("routine", Routine);
            F("equipment_none", EquipNone && !(Hoist || Extraction || Ventilator || EquipOther));
            F("hoist", Hoist); F("extraction_equipment", Extraction); F("ventilator", Ventilator); F("equipment_other", EquipOther);
            if (EquipOther && EquipDetail.Trim().Length > 0) A("equipment_detail", Cap(EquipDetail));
            N("litter", Litter); N("ambulatory", Ambulatory);
            A("security", I(Math.Max(0, Math.Min(SecurityChoices.Length - 1, Security))));
            A("hlz_marking", I(Math.Max(0, Math.Min(MarkingChoices.Length - 1, Marking))));
            if (Marking == 4 && MarkingOther.Trim().Length > 0) A("hlz_other", Cap(MarkingOther));
            N("us_military", UsMilitary); N("us_civilian", UsCivilian); N("nonus_military", NonUsMilitary); N("nonus_civilian", NonUsCivilian);
            N("epw", Epw); N("child", Child);
            bool anyTerrain = Slope || Rough || Loose || TerrainOther;
            F("terrain_none", TerrainNone && !anyTerrain);
            F("terrain_slope", Slope); F("terrain_rough", Rough); F("terrain_loose", Loose); F("terrain_other", TerrainOther);
            if (Slope) A("terrain_slope_dir", Array.IndexOf(Directions, SlopeDir) >= 0 ? SlopeDir : "N");
            if (TerrainOther && TerrainDetail.Trim().Length > 0) A("terrain_other_detail", Cap(TerrainDetail));
            if (MarkedBy.Trim().Length > 0) A("marked_by", Cap(MarkedBy));
            if (Obstacles.Trim().Length > 0) A("obstacles", Cap(Obstacles));
            if (WindsFrom.Trim().Length > 0) A("winds_are_from", Cap(WindsFrom));
            if (Friendlies.Trim().Length > 0) A("friendlies", Cap(Friendlies));
            if (Enemy.Trim().Length > 0) A("enemy", Cap(Enemy));
            if (HlzRemarks.Trim().Length > 0) A("hlz_remarks", Cap(HlzRemarks));
            var cards = ZMists.Where(z => !z.Empty).Take(MaxZMists).ToList();
            if (cards.Count == 0) { sb.Append("/>"); return sb.ToString(); }
            sb.Append("><zMistsMap>");
            foreach (var z in cards)
                sb.Append($"<zMist title=\"{X(Cap(z.Title, 30))}\" z=\"{X(Cap(z.Z))}\" m=\"{X(Cap(z.M))}\" i=\"{X(Cap(z.I))}\" s=\"{X(Cap(z.S))}\" t=\"{X(Cap(z.T))}\"/>");
            sb.Append("</zMistsMap></_medevac_>");
            return sb.ToString();
        }

        /// <summary>Reads a &lt;_medevac_&gt; (from ATAK, WinTAK, another TABTAK or mymarkers.cot). Tolerant of missing or odd values.</summary>
        public static Medevac FromDetail(XElement detail)
        {
            var m = detail?.Element("_medevac_");
            if (m == null) return null;
            string A(string name) => Cap((string)m.Attribute(name) ?? "", 400);
            int N(string name) => int.TryParse(A(name), NumberStyles.Integer, CultureInfo.InvariantCulture, out int v) ? Math.Max(0, Math.Min(999, v)) : 0;
            bool B(string name) => string.Equals(A(name), "true", StringComparison.OrdinalIgnoreCase);
            var r = new Medevac
            {
                Casevac = B("casevac"), Title = A("title"), Remarks = A("medline_remarks"),
                Callsign = Cap((string)detail.Element("contact")?.Attribute("callsign") ?? "", 60), Freq = A("freq"),
                Urgent = N("urgent"), Priority = N("priority"), Routine = N("routine"),
                Hoist = B("hoist"), Extraction = B("extraction_equipment"), Ventilator = B("ventilator"), EquipOther = B("equipment_other"), EquipDetail = A("equipment_detail"),
                Litter = N("litter"), Ambulatory = N("ambulatory"),
                Security = Math.Min(SecurityChoices.Length - 1, N("security")),
                Marking = A("hlz_marking").Length == 0 ? 3 : Math.Min(MarkingChoices.Length - 1, N("hlz_marking")), MarkingOther = A("hlz_other"),
                UsMilitary = N("us_military"), UsCivilian = N("us_civilian"), NonUsMilitary = N("nonus_military"), NonUsCivilian = N("nonus_civilian"),
                Epw = N("epw"), Child = N("child"),
                Slope = B("terrain_slope"), Rough = B("terrain_rough"), Loose = B("terrain_loose"), TerrainOther = B("terrain_other"),
                SlopeDir = Array.IndexOf(Directions, A("terrain_slope_dir").ToUpperInvariant()) >= 0 ? A("terrain_slope_dir").ToUpperInvariant() : "N",
                TerrainDetail = A("terrain_other_detail"),
                MarkedBy = A("marked_by"), Obstacles = A("obstacles"), WindsFrom = A("winds_are_from"), Friendlies = A("friendlies"), Enemy = A("enemy"), HlzRemarks = A("hlz_remarks"),
            };
            r.EquipNone = B("equipment_none") || !(r.Hoist || r.Extraction || r.Ventilator || r.EquipOther);
            r.TerrainNone = B("terrain_none") || !(r.Slope || r.Rough || r.Loose || r.TerrainOther);
            foreach (var z in (m.Element("zMistsMap")?.Elements("zMist") ?? Enumerable.Empty<XElement>()).Take(20))
            {
                string Z(string name) => Cap((string)z.Attribute(name) ?? "");
                r.ZMists.Add(new ZMist { Title = Z("title"), Z = Z("z"), M = Z("m"), I = Z("i"), S = Z("s"), T = Z("t") });
            }
            var link = detail.Elements("link").FirstOrDefault(x => (string)x.Attribute("relation") == "p-p" && x.Attribute("uid") != null);
            r.SenderUid = Cap((string)link?.Attribute("uid") ?? "", 80);
            r.SenderCallsign = Cap((string)link?.Attribute("parent_callsign") ?? "", 60);
            // ATAK's map shows title; with none it falls back on the call sign.
            if (r.Title.Length == 0) r.Title = r.Callsign.Length > 0 ? r.Callsign : r.Kind;
            return r;
        }

        /// <summary>
        /// The request as ATAK sends it: b-r-f-h-c at the pick-up site (hae = ground HAE when known), never stale (a mark),
        /// line 2's call sign as the contact callsign, a p-p link to the sender, the &lt;_medevac_&gt; and remarks.
        /// </summary>
        public static string Cot(CotEvent e)
        {
            var m = e.Medevac;
            string senderUid = m.SenderUid, senderCallsign = m.SenderCallsign;
            var now = DateTime.UtcNow;
            string T(DateTime d) => d.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ss.fffZ", CultureInfo.InvariantCulture);
            string hae = double.IsNaN(e.Hae) ? "9999999.0" : e.Hae.ToString("0.0", CultureInfo.InvariantCulture);
            var sb = new StringBuilder("<?xml version=\"1.0\" encoding=\"UTF-8\"?>");
            sb.Append($"<event version=\"2.0\" uid=\"{X(e.Uid)}\" type=\"{CotType}\" how=\"h-g-i-g-o\" time=\"{T(now)}\" start=\"{T(now)}\" stale=\"{T(now + CotWriter.MarkLife)}\">");
            sb.Append($"<point lat=\"{e.Lat.ToString("0.0000000", CultureInfo.InvariantCulture)}\" lon=\"{e.Lon.ToString("0.0000000", CultureInfo.InvariantCulture)}\" hae=\"{hae}\" ce=\"9999999.0\" le=\"9999999.0\"/>");
            sb.Append("<detail><status readiness=\"false\"/><archive/>");
            string cs = Cap(m.Callsign, 60).Length > 0 ? Cap(m.Callsign, 60) : (senderCallsign ?? "");
            sb.Append($"<contact callsign=\"{X(cs)}\"/>");
            if (!string.IsNullOrEmpty(senderUid))
                sb.Append($"<link uid=\"{X(senderUid)}\" production_time=\"{T(now)}\" type=\"a-f-G-U-C\" parent_callsign=\"{X(senderCallsign)}\" relation=\"p-p\"/>");
            sb.Append(m.Element());
            sb.Append($"<remarks>{X(Cap(m.Remarks, 400))}</remarks><__tabtak/>");
            sb.Append("</detail></event>");
            return sb.ToString();
        }

        static string Counts(params (int N, string Label)[] items)
        {
            var parts = items.Where(x => x.N > 0).Select(x => $"{x.N} x {x.Label}").ToList();
            return parts.Count == 0 ? "-" : string.Join(", ", parts);
        }

        /// <summary>The request as the lines a radio operator reads out. hae is the pick-up site's height (metres HAE, NaN if unknown).</summary>
        public List<string> Lines(double lat, double lon, double hae)
        {
            var l = new List<string>();
            double msl = double.IsNaN(hae) ? double.NaN : Geoid.MslFromHae(hae, lat, lon);
            l.Add("1  Location: " + Mgrs.FromLatLon(lat, lon) + (double.IsNaN(msl) ? "" : ", " + Units.FtMsl(msl)));
            l.Add("2  Freq / call sign: " + (Freq.Length == 0 || Freq == "0.0" ? "-" : Freq) + " / " + (Callsign.Length == 0 ? "-" : Callsign));
            l.Add("3  Precedence: " + Counts((Urgent, "A Urgent"), (Priority, "B Priority"), (Routine, "C Routine")));
            var eq = new List<string>();
            if (Hoist) eq.Add("B Hoist"); if (Extraction) eq.Add("C Extraction equipment"); if (Ventilator) eq.Add("D Ventilator");
            if (EquipOther) eq.Add("E Other" + (EquipDetail.Length > 0 ? " (" + EquipDetail + ")" : ""));
            l.Add("4  Equipment: " + (eq.Count == 0 ? "A None" : string.Join(", ", eq)));
            l.Add("5  Patients: " + Counts((Litter, "L Litter"), (Ambulatory, "A Ambulatory")));
            l.Add("6  Security: " + SecurityChoices[Math.Max(0, Math.Min(SecurityChoices.Length - 1, Security))]);
            l.Add("7  Marking: " + MarkingChoices[Math.Max(0, Math.Min(MarkingChoices.Length - 1, Marking))] + (Marking == 4 && MarkingOther.Length > 0 ? " (" + MarkingOther + ")" : ""));
            l.Add("8  Nationality: " + Counts((UsMilitary, "A Military (own)"), (UsCivilian, "B Civilian (own)"), (NonUsMilitary, "C Military (other)"),
                (NonUsCivilian, "D Civilian (other)"), (Epw, "E EPW"), (Child, "F Child")));
            var te = new List<string>();
            if (Slope) te.Add("S Slope (" + SlopeDir + ")"); if (Rough) te.Add("R Rough"); if (Loose) te.Add("L Loose");
            if (TerrainOther) te.Add("O Other" + (TerrainDetail.Length > 0 ? " (" + TerrainDetail + ")" : ""));
            l.Add("9  Terrain: " + (te.Count == 0 ? "N None" : string.Join(", ", te)));
            if (Remarks.Length > 0) l.Add("Remarks: " + Remarks);
            var hlz = new List<string>();
            if (MarkedBy.Length > 0) hlz.Add("marked by " + MarkedBy);
            if (Obstacles.Length > 0) hlz.Add("obstacles " + Obstacles);
            if (WindsFrom.Length > 0) hlz.Add("winds from " + WindsFrom);
            if (Friendlies.Length > 0) hlz.Add("friendlies " + Friendlies);
            if (Enemy.Length > 0) hlz.Add("enemy " + Enemy);
            if (HlzRemarks.Length > 0) hlz.Add(HlzRemarks);
            if (hlz.Count > 0) l.Add("HLZ: " + string.Join("; ", hlz));
            foreach (var z in ZMists.Where(z => !z.Empty))
                l.Add($"{z.Title}:  Z {Dash(z.Z)}  ·  M {Dash(z.M)}  ·  I {Dash(z.I)}  ·  S {Dash(z.S)}  ·  T {Dash(z.T)}");
            return l;
        }

        static string Dash(string s) => string.IsNullOrWhiteSpace(s) ? "-" : s;
    }
}
