using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Threading;
using ArmaTakMap;

static class T
{
    static int fails, passes;
    static void Check(bool ok, string what) { if (ok) passes++; else { fails++; Console.WriteLine("FAIL: " + what); } }
    static bool Near(double a, double b, double tol) => Math.Abs(a - b) <= tol;

    static int Main(string[] args)
    {
        string data = args.Length > 0 ? args[0] : "data";

        // --- MGRS (reference values from NGA/GeoTrans) ---
        Check(Mgrs.FromLatLon(38.8895, -77.0352) == "18S UJ 23486 06483", "MGRS Washington: " + Mgrs.FromLatLon(38.8895, -77.0352));
        Check(Mgrs.FromLatLon(0, 0) == "31N AA 66021 00000", "MGRS 0,0: " + Mgrs.FromLatLon(0, 0));
        Check(Mgrs.FromLatLon(51.5007, -0.1246).StartsWith("30U XC 99"), "MGRS London: " + Mgrs.FromLatLon(51.5007, -0.1246));
        Check(Mgrs.FromLatLon(-33.8568, 151.2153).StartsWith("56H LH 3"), "MGRS Sydney: " + Mgrs.FromLatLon(-33.8568, 151.2153));

        // --- v0.9.33: MGRS back to lat/lon, Go to parsing, grid lines ---
        foreach (var (la0, lo0) in new[] { (38.8895, -77.0352), (32.45, 36.6), (39.8, 25.2), (-33.8568, 151.2153), (0.0005, 0.0005), (-0.2, 36.01), (51.5007, -0.1246), (71.5, -150.3), (-79.5, 10.0), (35.99, 35.999) })
        {
            string g = Mgrs.FromLatLon(la0, lo0);
            var pl = GoToParser.Parse(g, double.NaN, double.NaN, out string perr);
            Check(pl != null && GeoMath.Distance(la0, lo0, pl.Lat, pl.Lon) < 1.5, $"MGRS round trip {la0},{lo0} {g} -> {(pl == null ? perr : pl.Lat + "," + pl.Lon)}");
            int z = Mgrs.ZoneOf(la0, lo0);
            Mgrs.ToUtm(la0, lo0, z, out double ue, out double un);
            Mgrs.FromUtm(z, ue, la0 < 0 ? un - 10000000 : un, out double bla, out double blo);
            Check(Near(bla, la0, 1e-7) && Near(blo, lo0, 1e-7), $"UTM inverse {la0},{lo0}");
        }
        var wash = GoToParser.Parse("18SUJ2348606483", double.NaN, double.NaN, out _);
        Check(wash != null && GeoMath.Distance(38.8895, -77.0352, wash.Lat, wash.Lon) < 1.5 && wash.Precision == 1, "Go to: full grid without spaces");
        var w4 = GoToParser.Parse("18S UJ 23 06", double.NaN, double.NaN, out _);
        Check(w4 != null && w4.Precision == 1000 && w4.Text.StartsWith("18S UJ 23 06") && GeoMath.Distance(38.8895, -77.0352, w4.Lat, w4.Lon) < 1000, "Go to: 4-figure grid is the 1 km square: " + w4?.Text);
        var wsq = GoToParser.Parse("uj 2348 0648", 38.9, -77.1, out _);
        Check(wsq != null && wsq.Precision == 10 && GeoMath.Distance(38.8895, -77.0352, wsq.Lat, wsq.Lon) < 15, "Go to: square letters taken near the reference");
        var wd = GoToParser.Parse("2348 0648", 38.95, -77.2, out _);
        Check(wd != null && GeoMath.Distance(38.8895, -77.0352, wd.Lat, wd.Lon) < 15, "Go to: digits only, square nearest the reference");
        // Digits only near a square edge pick the neighbouring square when it is nearer (ref just west of the UJ/VJ edge).
        string edge = Mgrs.FromLatLon(32.45, 36.6);   // Salkhad
        var sal = GoToParser.Parse(edge.Substring(4).Replace(" ", ""), 32.46, 36.61, out _);
        Check(sal != null && GeoMath.Distance(32.45, 36.6, sal.Lat, sal.Lon) < 2, "Go to: 10 digits near Salkhad: " + edge);
        Check(GoToParser.Parse("18S AJ 123 456", 0, 0, out string bad) == null && bad.Contains("not a 100 km square"), "Go to: wrong column letter refused");
        Check(GoToParser.Parse("18S UJ 123 45", 0, 0, out bad) == null && bad.Contains("as many"), "Go to: odd figures refused");
        Check(GoToParser.Parse("123", 32, 36, out bad) == null, "Go to: odd digits refused");
        Check(GoToParser.Parse("1234", double.NaN, double.NaN, out bad) == null && bad.Contains("zone"), "Go to: partial grid needs a position");
        foreach (var (txt, la1, lo1) in new[] { ("32.4512, 36.6012", 32.4512, 36.6012), ("32.4512 36.6012", 32.4512, 36.6012), ("-33.85 151.21", -33.85, 151.21),
                                               ("32.4512N 36.6012E", 32.4512, 36.6012), ("N32.4512 E36.6012", 32.4512, 36.6012), ("33.85S 70.5W", -33.85, -70.5),
                                               ("32°27'04\"N 36°36'04\"E", 32 + 27 / 60.0 + 4 / 3600.0, 36 + 36 / 60.0 + 4 / 3600.0),
                                               ("32 27 04 N 36 36 04 E", 32 + 27 / 60.0 + 4 / 3600.0, 36 + 36 / 60.0 + 4 / 3600.0),
                                               ("32°27.5'N 36°36.25'E", 32 + 27.5 / 60, 36 + 36.25 / 60), ("36.6E 32.45N", 32.45, 36.6) })
        {
            var pl = GoToParser.Parse(txt, 0, 0, out string le);
            Check(pl != null && pl.Precision == 0 && Near(pl.Lat, la1, 1e-6) && Near(pl.Lon, lo1, 1e-6), $"Go to lat/lon '{txt}' -> {(pl == null ? le : pl.Lat + "," + pl.Lon)}");
        }
        Check(GoToParser.Parse("Alpha 1-1", 32, 36, out _) == null, "Go to: a callsign is not a place");
        Check(GoToParser.Parse("91.0, 10.0", 32, 36, out _) == null, "Go to: latitude over 90 refused");

        Check(MgrsGrid.SpacingFor(1, 70) == 100 && MgrsGrid.SpacingFor(10, 70) == 1000 && MgrsGrid.SpacingFor(100, 70) == 10000
              && MgrsGrid.SpacingFor(1400, 70) == 100000 && MgrsGrid.SpacingFor(5000, 70) == 0, "grid spacing by scale");
        Check(MgrsGrid.EdgeLabel(634000, 1000) == "34" && MgrsGrid.EdgeLabel(634500, 100) == "345" && MgrsGrid.EdgeLabel(630000, 10000) == "3"
              && MgrsGrid.EdgeLabel(3600000, 1000) == "00" && MgrsGrid.EdgeLabel(-120000, 1000) == "80", "grid edge labels");
        Check(MgrsGrid.LevelOf(600000) == 1 && MgrsGrid.LevelOf(630000) == 2 && MgrsGrid.LevelOf(634000) == 3 && MgrsGrid.LevelOf(634500) == 4, "grid line levels");
        {
            // Salkhad, about 12 x 9 km at 1 km spacing.
            var gr = MgrsGrid.Build(32.50, 32.42, 36.55, 36.68, 1000);
            var es = gr.Lines.Where(l => l.Level > 0 && l.Easting).ToList(); var ns = gr.Lines.Where(l => l.Level > 0 && !l.Easting).ToList();
            Check(es.Count >= 11 && es.Count <= 16 && ns.Count >= 8 && ns.Count <= 13, $"grid 1 km lines over Salkhad: {es.Count} eastings, {ns.Count} northings");
            bool onLine = true;
            foreach (var l in es.Concat(ns))
                foreach (var part in l.Parts)
                    foreach (var (pla, plo) in part)
                    {
                        Mgrs.ToUtm(pla, plo, l.Zone, out double ee, out double nn);
                        if (Math.Abs((l.Easting ? ee : nn) - l.Value) > 0.5) onLine = false;
                    }
            Check(onLine, "grid lines stay on their easting/northing");
            Check(gr.Lines.All(l => l.Level == 0 || l.Value % 1000 == 0), "grid lines on whole km");
            Check(gr.Cells.Count == 0, "no square letters at 1 km spacing");
            // Across the 36°E zone edge: zone 36 lines end at it, zone 37 lines start there, and the edge is drawn.
            var gz = MgrsGrid.Build(32.6, 32.3, 35.8, 36.2, 10000);
            Check(gz.Lines.Any(l => l.Level == 0 && l.Easting && l.Value == 36), "zone edge drawn at 36E");
            Check(gz.Lines.Where(l => l.Zone == 36).SelectMany(l => l.Parts).SelectMany(p => p).All(q => q.Lon <= 36 + 1e-6)
                  && gz.Lines.Where(l => l.Zone == 37).SelectMany(l => l.Parts).SelectMany(p => p).All(q => q.Lon >= 36 - 1e-6), "grid lines cut at the zone edge");
            Check(gz.Lines.Any(l => l.Zone == 36) && gz.Lines.Any(l => l.Zone == 37), "both zones have lines");
            var gbig = MgrsGrid.Build(33.5, 31.5, 35, 38, 10000);
            string salSq = Mgrs.FromLatLon(32.45, 36.6).Substring(4, 2);
            Check(gbig.Cells.Any(c => c.Text == salSq && GeoMath.Distance(c.Lat, c.Lon, 32.45, 36.6) < 80000), "100 km square letters at 10 km spacing (" + salSq + ")");
            var gzd = MgrsGrid.Build(40, 25, 30, 45, 0);
            Check(gzd.Cells.Any(c => c.Text == "37S") && gzd.Lines.All(l => l.Level == 0), "grid zone designations when zoomed out");
            var geq = MgrsGrid.Build(0.3, -0.3, 36.2, 36.5, 10000);
            Check(geq.Lines.Any(l => !l.Easting && l.Value == 0) && geq.Lines.Where(l => l.Easting && l.Level > 0).All(l => l.Parts.Count == 1), "grid runs across the equator");
        }

        // --- Web Mercator round trip ---
        WebMercator.ToPixel(39.8, 25.3, 12.5, out double px, out double py);
        WebMercator.FromPixel(px, py, 12.5, out double la, out double lo);
        Check(Near(la, 39.8, 1e-9) && Near(lo, 25.3, 1e-9), "mercator round trip");

        // --- Emergency alerts (v0.9.32): ATAK's form out, ATAK's (and our own) read back ---
        {
            var tic = Emergency.ByCode("tic");
            string ax = Emergency.AlertCot(tic, "ANDROID-me", "a-f-G-U-C-I", "Alpha 1-1", 32.49, 36.71, 812.4);
            var ae = CotParser.Parse(ax).Single();
            Check(ae.Uid == "ANDROID-me-9-1-1" && ae.Type == "b-a-o-opn" && ae.How == "h-g-i-g-o" && ae.Callsign == "Alpha 1-1-Alert" && ae.ParentUid == "ANDROID-me", "emergency: ATAK uid, type, how, contact, link");
            Check((string)ae.Detail.Element("emergency").Attribute("type") == "In Contact" && ae.Detail.Element("emergency").Value == "Alpha 1-1", "emergency: <emergency type=\"In Contact\">callsign</emergency>");
            Check(Near((ae.Stale - ae.Time).TotalSeconds, 10, 0.01) && Emergency.IsEmergency(ae) && !Emergency.IsCancel(ae), "emergency: 10 s stale, read as an alert");
            var ce = CotParser.Parse(Emergency.CancelCot("ANDROID-me", "a-f-G-U-C-I", "Alpha 1-1", 32.49, 36.71, double.NaN)).Single();
            Check(ce.Uid == "ANDROID-me-9-1-1" && ce.Type == "b-a-o-can" && Emergency.IsCancel(ce) && (string)ce.Detail.Element("emergency").Attribute("cancel") == "true", "emergency: cancel is b-a-o-can, same uid, cancel=true");
            Check(Emergency.ByCode("911").CotType == "b-a-o-tbl" && Emergency.ByCode("bell").CotType == "b-a-o-pan", "emergency: 911 b-a-o-tbl, ring the bell b-a-o-pan");

            var sosStore = new TrackStore();
            int raised = 0, cancelled = 0;
            sosStore.Emergencies.Raised += a => raised++;
            sosStore.Emergencies.Cancelled += a => cancelled++;
            sosStore.Apply(ae, FeedRole.Team);
            sosStore.Apply(CotParser.Parse(ax).Single(), FeedRole.Team);   // the 5-second repeat
            var al = sosStore.Emergencies.Snapshot();
            Check(al.Count == 1 && raised == 1 && al[0].Callsign == "Alpha 1-1" && al[0].Name == "TROOPS IN CONTACT" && Near(al[0].Lat, 32.49, 1e-9), "emergency: board holds one alert, raised once for its repeats");
            Check(sosStore.Snapshot().Count == 0, "emergency: not put on the map as a marker");
            string atak911 = "<event version=\"2.0\" uid=\"ANDROID-x-9-1-1\" type=\"b-a-o-tbl\" how=\"h-g-i-g-o\" time=\"2026-12-16T10:00:00Z\" start=\"2026-12-16T10:00:00Z\" stale=\"2026-12-16T10:00:10Z\"><point lat=\"1\" lon=\"2\" hae=\"0\" ce=\"9999999\" le=\"9999999\"/><detail><link uid=\"ANDROID-x\" type=\"a-f-G-U-C\" relation=\"p-p\"/><contact callsign=\"JUMP-Alert\"/><emergency type=\"911 Alert\">JUMP</emergency></detail></event>";
            sosStore.Apply(CotParser.Parse(atak911).Single(), FeedRole.Team);
            Check(sosStore.Emergencies.Snapshot().Count == 2 && raised == 2 && sosStore.Emergencies.Snapshot().Any(a => a.Name == "911 ALERT" && a.Callsign == "JUMP"), "emergency: an ATAK 911 alert is read");
            sosStore.Apply(ce, FeedRole.Team);
            Check(sosStore.Emergencies.Snapshot().Count == 1 && cancelled == 1, "emergency: the cancel takes it down");
            sosStore.Apply(CotParser.Parse("<event version=\"2.0\" uid=\"d1\" type=\"t-x-d-d\" how=\"h-g-i-g-o\" time=\"2026-12-16T10:00:00Z\" start=\"2026-12-16T10:00:00Z\" stale=\"2026-12-16T10:01:00Z\"><point lat=\"0\" lon=\"0\" hae=\"0\" ce=\"0\" le=\"0\"/><detail><link uid=\"ANDROID-x-9-1-1\" relation=\"none\" type=\"b-a-o-tbl\"/></detail></event>").Single(), FeedRole.Team);
            Check(sosStore.Emergencies.Snapshot().Count == 0, "emergency: a delete for its uid takes it down too");
            sosStore.Emergencies.OwnUid = () => "ANDROID-me-9-1-1";
            sosStore.Apply(CotParser.Parse(ax).Single(), FeedRole.Team);
            Check(sosStore.Emergencies.Snapshot().Count == 0, "emergency: a copy of our own alert coming back is not shown as someone else's");
        }

        // --- Video feeds on items (v0.9.35): a pilot's TGP stream on their aircraft, ATAK's <__video> ---
        {
            string arma = "<event version=\"2.0\" uid=\"pilot-1\" type=\"a-f-A-M-F-A\" how=\"m-g\" time=\"2026-12-17T03:00:00Z\" start=\"2026-12-17T03:00:00Z\" stale=\"2026-12-17T03:05:00Z\"><point lat=\"32.4\" lon=\"36.7\" hae=\"1500\" ce=\"1\" le=\"1\"/><detail><contact callsign=\"Hawg 1 (A-10C)\"/><__video><ConnectionEntry protocol=\"rtsp\" path=\"/8d8e30cb-202b-4772-b50e-687651b317e3\" address=\"map.clearedhot.ca\" port=\"8554\" uid=\"pilot-1\" alias=\"Hawg 1 (A-10C)\" roverPort=\"-1\" rtspReliable=\"0\" ignoreEmbeddedKLV=\"False\" networkTimeout=\"0\" bufferTime=\"-1\"/></__video></detail></event>";
            var pv = CotParser.Parse(arma).Single();
            Check(pv.Video != null && pv.Video.Url == "rtsp://map.clearedhot.ca:8554/8d8e30cb-202b-4772-b50e-687651b317e3" && pv.Video.Alias == "Hawg 1 (A-10C)", "video: ArmaTAK's ConnectionEntry gives the stream address");
            var vOld = CotParser.Parse(System.Text.RegularExpressions.Regex.Replace(arma, "<__video>.*</__video>", "<__video url=\"rtsp://user@10.0.0.5:8554/live/tgp\"/>")).Single();
            Check(vOld.Video != null && vOld.Video.Url == "rtsp://10.0.0.5:8554/live/tgp", "video: the older <__video url> form is read too (no login kept in the address)");
            var raw = CotParser.Parse(arma.Replace("protocol=\"rtsp\"", "protocol=\"raw\"").Replace("path=\"/8d8e30cb-202b-4772-b50e-687651b317e3\"", "path=\"\"").Replace("address=\"map.clearedhot.ca\"", "address=\"239.1.1.1\"").Replace("port=\"8554\"", "port=\"5000\"")).Single();
            Check(raw.Video != null && raw.Video.Url == "udp://239.1.1.1:5000", "video: ATAK's raw UDP stream becomes udp://");
            foreach (var vBad in new[] { "<__video url=\"file:///C:/Windows/notepad.exe\"/>", "<__video url=\"C:\\evil.exe\"/>", "<__video url=\"rtsp://host:8554/a b\"/>", "<__video url=\"rtsp://ho&quot;st:8554/a\"/>", "<__video url=\"rtsp://host:99999/a\"/>", "<__video></__video>" })
                Check(CotParser.Parse(System.Text.RegularExpressions.Regex.Replace(arma, "<__video>.*</__video>", vBad)).Single().Video == null, "video: refused / none: " + vBad);
            var self = new CotEvent { Uid = "SELF-1", Type = "a-f-G-U-C", Lat = 32.4, Lon = 36.7, Video = pv.Video };
            string rep = TakFraming.SelfReport(self, "Hawg 1", "0.9.35");
            var vBack = CotParser.Parse(rep).Single();
            Check(vBack.Video != null && vBack.Video.Url == pv.Video.Url && rep.Contains("uid=\"SELF-1\" alias=\"Hawg 1\""), "video: our own PLI to the TAK Server carries the stream ArmaTAK put on our position");
            Check(!TakFraming.SelfReport(new CotEvent { Uid = "SELF-1", Type = "a-f-G-U-C" }, "Me", "0.9.35").Contains("__video"), "video: no stream, no <__video> on our PLI");
            Check(VideoFeed.PlayerArgs(@"C:\ff\ffplay.exe", pv.Video, "Hawg \"1\"") == "-rtsp_transport tcp -fflags nobuffer -window_title \"Hawg 1\" \"rtsp://map.clearedhot.ca:8554/8d8e30cb-202b-4772-b50e-687651b317e3\"", "video: ffplay arguments (RTSP over TCP, quotes stripped from the title)");
            Check(VideoFeed.PlayerArgs(@"C:\Program Files\VideoLAN\VLC\vlc.exe", vOld.Video, "T").StartsWith("--rtsp-tcp --network-caching=300"), "video: VLC arguments");
        }

        // --- MEDEVAC / CASEVAC requests (v0.9.34): ATAK's b-r-f-h-c + <_medevac_> out and back in ---
        {
            var med = new Medevac
            {
                Title = "CASEVAC 2", Casevac = true, Callsign = "Dustoff", Freq = "38.90", Urgent = 2, Routine = 1, Hoist = true, Litter = 2, Ambulatory = 1,
                Security = 1, Marking = 2, UsMilitary = 3, Slope = true, SlopeDir = "E", Obstacles = "wires N", Remarks = "smoke on request",
                SenderUid = "ANDROID-me", SenderCallsign = "Alpha 1-1",
            };
            med.ZMists.Add(new Medevac.ZMist { Title = "ZMIST1", Z = "AB1234", M = "GSW", I = "left leg", S = "pale <cold>", T = "TQ 1120" });
            var mev = new CotEvent { Uid = "TABTAK-med-1", Type = Medevac.CotType, Lat = 32.49, Lon = 36.71, Hae = 812.4, Callsign = med.Callsign, Medevac = med };
            string mx = CotWriter.For(mev);
            var mback = CotParser.Parse(mx).Single();
            var mx2 = System.Xml.Linq.XDocument.Parse(mx).Root;
            var mdet = mx2.Element("detail").Element("_medevac_");
            Check(mback.Type == "b-r-f-h-c" && mback.How == "h-g-i-g-o" && mback.Callsign == "Dustoff" && mback.ParentUid == "ANDROID-me" && mback.Medevac != null, "medevac: ATAK type b-r-f-h-c, line 2 call sign as contact callsign, link to the sender");
            Check((string)mdet.Attribute("casevac") == "true" && (string)mdet.Attribute("title") == "CASEVAC 2" && (string)mdet.Attribute("freq") == "38.90"
                  && (string)mdet.Attribute("urgent") == "2" && mdet.Attribute("priority") == null && (string)mdet.Attribute("routine") == "1", "medevac: title, casevac, freq, line 3 counts as ATAK writes them (zero left out)");
            Check((string)mdet.Attribute("hoist") == "true" && mdet.Attribute("equipment_none") == null && (string)mdet.Attribute("litter") == "2" && (string)mdet.Attribute("ambulatory") == "1"
                  && (string)mdet.Attribute("security") == "1" && (string)mdet.Attribute("hlz_marking") == "2" && (string)mdet.Attribute("us_military") == "3", "medevac: lines 4-8 in ATAK's attribute names and indexes");
            Check((string)mdet.Attribute("terrain_slope") == "true" && (string)mdet.Attribute("terrain_slope_dir") == "E" && mdet.Attribute("terrain_none") == null && (string)mdet.Attribute("obstacles") == "wires N", "medevac: line 9 slope with direction, HLZ obstacles");
            var zm = mdet.Element("zMistsMap")?.Element("zMist");
            Check(zm != null && (string)zm.Attribute("title") == "ZMIST1" && (string)zm.Attribute("m") == "GSW" && (string)zm.Attribute("s") == "pale <cold>", "medevac: ZMIST card in <zMistsMap><zMist/>, text escaped");
            var mb = mback.Medevac;
            Check(mb.Title == "CASEVAC 2" && mb.Casevac && mb.Urgent == 2 && mb.Routine == 1 && mb.Hoist && !mb.EquipNone && mb.Litter == 2 && mb.Security == 1 && mb.Marking == 2
                  && mb.UsMilitary == 3 && mb.Slope && mb.SlopeDir == "E" && mb.ZMists.Count == 1 && mb.ZMists[0].T == "TQ 1120" && mb.SenderCallsign == "Alpha 1-1", "medevac: reads back what it wrote");
            Check(mback.DisplayName == "CASEVAC 2" && Near(mback.Hae, 812.4, 0.05) && (mback.Stale - mback.Time).TotalDays > 300, "medevac: labelled with its title, ground height kept, never stale (a mark)");
            var lines = mb.Lines(mback.Lat, mback.Lon, mback.Hae);
            Check(lines.Count >= 9 && lines[0].StartsWith("1  Location: ") && lines[0].Contains("ft MSL") && lines[2] == "3  Precedence: 2 x A Urgent, 1 x C Routine" && lines[5].StartsWith("6  Security: P"), "medevac: readout lines, elevation in ft MSL");
            // ATAK's own form (as MedicalDetailHandler writes it), no TABTAK extras.
            string atakMed = "<event version=\"2.0\" uid=\"8c2a\" type=\"b-r-f-h-c\" how=\"h-g-i-g-o\" time=\"2026-12-16T10:00:00Z\" start=\"2026-12-16T10:00:00Z\" stale=\"2026-12-18T10:00:00Z\"><point lat=\"32.5\" lon=\"36.7\" hae=\"9999999.0\" ce=\"9999999.0\" le=\"9999999.0\"/><detail><contact callsign=\"Med9Line\"/><link uid=\"ANDROID-x\" type=\"a-f-G-U-C\" parent_callsign=\"JUMP\" relation=\"p-p\"/><_flow-tags_ AndroidMedicalLine=\"2026-12-16T10:00:00Z\"/><_medevac_ casevac=\"false\" title=\"MED.16.100000\" freq=\"0.0\" priority=\"1\" equipment_none=\"true\" ambulatory=\"1\" security=\"0\" hlz_marking=\"3\" nonus_civilian=\"1\" terrain_none=\"true\"/><archive/></detail></event>";
            var amed = CotParser.Parse(atakMed).Single();
            Check(amed.Medevac != null && amed.DisplayName == "MED.16.100000" && amed.Medevac.Priority == 1 && amed.Medevac.EquipNone && amed.Medevac.Marking == 3 && amed.Medevac.NonUsCivilian == 1
                  && amed.Medevac.TerrainNone && amed.Medevac.SenderCallsign == "JUMP" && !amed.IsLive, "medevac: an ATAK request is read (title, counts, defaults), a mark that never goes stale");
            var bare = CotParser.Parse(atakMed.Replace("<_medevac_ casevac=\"false\" title=\"MED.16.100000\" freq=\"0.0\" priority=\"1\" equipment_none=\"true\" ambulatory=\"1\" security=\"0\" hlz_marking=\"3\" nonus_civilian=\"1\" terrain_none=\"true\"/>", "")).Single();
            Check(bare.Medevac != null && bare.DisplayName == "Med9Line", "medevac: a b-r-f-h-c without <_medevac_> still counts as a request");
            var many = new Medevac { Title = "M", Urgent = 1 };
            for (int i = 0; i < 20; i++) many.ZMists.Add(new Medevac.ZMist { Title = "Z" + i, Z = new string('x', 500), M = "m", I = "i", S = "s", T = "t" });
            string big = Medevac.Cot(new CotEvent { Uid = "u", Lat = 1, Lon = 2, Medevac = many });
            Check(big.Length < 8000 && CotParser.Parse(big).Single().Medevac.ZMists.Count == Medevac.MaxZMists, $"medevac: at most {Medevac.MaxZMists} cards, text capped, under ArmaTAK's 8 KB relay limit ({big.Length} bytes)");
        }

        // --- CoT parsing, shaped like ArmaTAK's output ---
        string team = "<?xml version=\"1.0\" encoding=\"UTF-8\"?><event version=\"2.0\" uid=\"ANDROID-abc\" type=\"a-f-G-U-C-I\" how=\"m-g\" time=\"2026-12-06T04:00:00Z\" start=\"2026-12-06T04:00:00Z\" stale=\"2026-12-06T04:06:00Z\"><point lat=\"39.8123\" lon=\"25.2456\" hae=\"112.5\" ce=\"9999999\" le=\"9999999\"/><detail><contact callsign=\"Alpha 1-1\" endpoint=\"192.168.1.5:17013:tcp\"/><__group name=\"Cyan\" role=\"Team Member\"/><track course=\"87\" speed=\"1.4\"/><takv device=\"Samsung S24\" os=\"Arma 3\" platform=\"ARMATAK\" version=\"0.9.0.0\" /><remarks>ARMATAK | test</remarks></detail></event>";
        var evs = CotParser.Parse(team);
        Check(evs.Count == 1, "one team event");
        var e = evs[0];
        Check(e.Uid == "ANDROID-abc" && e.Type == "a-f-G-U-C-I" && e.Callsign == "Alpha 1-1", "team fields");
        Check(Near(e.Lat, 39.8123, 1e-9) && Near(e.Hae, 112.5, 1e-9) && Near(e.Course, 87, 1e-9) && Near(e.Speed, 1.4, 1e-9), "team numbers");
        Check(e.GroupName == "Cyan" && e.Remarks == "ARMATAK | test" && e.Affiliation == 'f' && !e.IsDrawing, "team detail");
        Check((e.Stale - e.Time).TotalMinutes == 6, "stale");

        string ellipse = "<?xml version=\"1.0\"?><event version=\"2.0\" uid=\"m1\" type=\"u-d-c-e\" time=\"2026-12-06T04:00:00Z\" start=\"2026-12-06T04:00:00Z\" stale=\"2026-12-06T04:10:00Z\" how=\"h-e\" access=\"Undefined\"><point lat=\"39.8\" lon=\"25.2\" hae=\"0\" ce=\"9999999\" le=\"9999999\"/><detail><shape><ellipse major=\"300\" minor=\"120\" angle=\"45\"/><link uid=\"m1.Style\" type=\"b-x-KmlStyle\" relation=\"p-c\"><Style><LineStyle><color>ffffffff</color></LineStyle></Style></link></shape><contact callsign=\"Objective\"/><strokeColor value=\"-65536\"/><fillColor value=\"1308557312\"/></detail></event>";
        e = CotParser.Parse(ellipse)[0];
        Check(e.HasEllipse && e.EllipseMajor == 300 && e.EllipseMinor == 120 && e.EllipseAngle == 45 && e.IsDrawing, "ellipse");
        Check(e.StrokeArgb == -65536 && e.FillArgb == 1308557312, "colours");

        string rect = "<event version=\"2.0\" uid=\"r1\" type=\"u-d-r\" how=\"h-e\" time=\"2026-12-06T04:00:00Z\" start=\"2026-12-06T04:00:00Z\" stale=\"2026-12-06T04:10:00Z\"><point lat=\"39.8\" lon=\"25.2\" hae=\"0\"/><detail><link point=\"39.81,25.19\"/><link point=\"39.81,25.21\"/><link point=\"39.79,25.21\"/><link point=\"39.79,25.19\"/><contact callsign=\"Box\"/></detail></event>";
        e = CotParser.Parse(rect)[0];
        Check(e.Points.Count == 4 && e.Closed && e.IsDrawing, "rectangle");

        string del = "<?xml version=\"1.0\" encoding=\"UTF-8\" ?><event type=\"t-x-d-d\" version=\"2.0\" how=\"m-g\" uid=\"r1.delete\" time=\"2026-12-06T04:00:00Z\" start=\"2026-12-06T04:00:00Z\" stale=\"2026-12-06T04:01:00Z\"><point ce=\"9999999\" le=\"9999999\" hae=\"0\" lat=\"39.8\" lon=\"25.2\"/><detail><link uid=\"r1\" relation=\"none\" type=\"u-d-r\"/><__forcedelete/></detail></event>";
        e = CotParser.Parse(del)[0];
        Check(e.IsDelete && e.DeleteTarget == "r1", "delete target");

        Check(CotParser.Parse("<event uid='x' type='a-f-G'><point lat='1' lon='2'/></event><event uid='y' type='a-h-G'><point lat='3' lon='4'/></event>").Count == 2, "two events in one packet");
        Check(CotParser.Parse("<event uid='x'><point lat=").Count == 0, "truncated packet ignored");
        Check(CotParser.Parse("<!DOCTYPE x [<!ENTITY a 'b'>]><event uid='x' type='a'/>").Count == 0, "DTD refused");

        // --- NMEA ---
        var nm = new NmeaState();
        var ne = nm.Feed("$GPRMC,040000.00,A,3948.7380,N,02514.7360,E,2.0,135.0,061226,,,A*00\r\n$GPGGA,040000.00,3948.7380,N,02514.7360,E,1,12,1.0,85.0,M,0.0,M,,*00");
        Check(ne != null && Near(ne.Lat, 39.81230, 1e-5) && Near(ne.Lon, 25.24560, 1e-5) && Near(ne.Hae, 85, 1e-9) && Near(ne.Course, 135, 1e-9), "NMEA");

        // --- Heading at a standstill: ArmaTAK sends the unit's facing, so it shows; another EUD's GPS course doesn't ---
        {
            var still = CotParser.Parse(team.Replace("speed=\"1.4\"", "speed=\"0\""))[0];
            Check(still.FromArmaTak && still.ShowsHeading, "ArmaTAK contact standing still shows its heading");
            var eud = CotParser.Parse(team.Replace("speed=\"1.4\"", "speed=\"0\"").Replace("platform=\"ARMATAK\"", "platform=\"ATAK-CIV\""))[0];
            Check(!eud.FromArmaTak && !eud.ShowsHeading, "other EUD standing still hides its GPS course");
            var moving = CotParser.Parse(team.Replace("platform=\"ARMATAK\"", "platform=\"ATAK-CIV\""))[0];
            Check(moving.ShowsHeading, "other EUD moving shows its course");

            var hn = new NmeaState();
            var h1 = hn.Feed("$GPRMC,040000.00,A,3948.7380,N,02514.7360,E,0.0,0.0,061226,,,A*00\r\n$GPGGA,040000.00,3948.7380,N,02514.7360,E,1,12,1.0,85.0,M,0.0,M,,*00\r\n$GPHDT,247.0,T*00");
            Check(h1 != null && Near(h1.Course, 247, 1e-9), "NMEA HDT heading used at a standstill: " + h1?.Course);
            var h2 = hn.Feed("$GPRMC,040001.00,A,3948.7380,N,02514.7360,E,0.0,0.0,061226,,,A*00\r\n$GPGGA,040001.00,3948.7380,N,02514.7360,E,1,12,1.0,85.0,M,0.0,M,,*00\r\n$GPHDT,12.0,T*00");
            Check(h2 != null && Near(h2.Course, 12, 1e-9), "NMEA HDT follows a turn in place");
        }

        // --- Store: stale handling uses lifetime, deletes work ---
        var store = new TrackStore();
        store.Apply(CotParser.Parse(team)[0], FeedRole.Team);
        store.Apply(CotParser.Parse(rect)[0], FeedRole.Team);
        Check(store.Snapshot().Count == 2, "store has 2");
        store.Expire();
        Check(store.Snapshot().Count == 2, "old timestamps not expired immediately (clock skew safe)");
        store.Apply(CotParser.Parse(del)[0], FeedRole.Team);
        Check(store.Snapshot().Count == 1 && store.Snapshot()[0].Event.Uid == "ANDROID-abc", "delete removes rectangle");

        // --- v0.9.23 (Rob): marks never go stale; only users/units do ---
        {
            Func<string, string, string, string> ev = (type, how, detail) =>
                $"<event version=\"2.0\" uid=\"u-{type}-{how}-{detail.Length}\" type=\"{type}\" how=\"{how}\" time=\"2026-12-06T04:00:00Z\" start=\"2026-12-06T04:00:00Z\" stale=\"2026-12-06T04:00:01Z\"><point lat=\"1\" lon=\"2\" hae=\"0\" ce=\"1\" le=\"1\"/><detail>{detail}</detail></event>";
            bool Live(string xml) => CotParser.Parse(xml)[0].IsLive;
            Check(Live(team), "ArmaTAK unit (m-g + track + endpoint) is live");
            Check(Live(ev("a-f-G-U-C", "m-g", "<track course=\"1\" speed=\"0\"/>")), "AI unit / Zeus NPC (m-g + track) is live");
            Check(Live(ev("a-f-G-U-C", "h-e", "<contact callsign=\"x\" endpoint=\"*:-1:stcp\"/>")), "TAK user (endpoint) is live");
            Check(Live(ev("b-m-p-s-p-i", "m-g", "")), "SPI is live");
            Check(!Live(ev("b-m-p-s-m", "h-g-i-g-o", "<archive/>")), "spot marker is a mark");
            Check(!Live(ev("b-m-p-s-m", "m-g", "<takv platform=\"ARMATAK\"/>")), "old ArmaTAK map marker (m-g, no track) is a mark");
            Check(!Live(ev("a-f-G-U-C-I", "h-g-i-g-o", "<track course=\"90\" speed=\"0\"/>")), "Arma unit marker with a direction is a mark");
            Check(!Live(ev("a-h-G", "h-e", "")), "hostile marker is a mark");
            Check(!Live(ev("u-d-f", "m-g", "<link point=\"1,2\"/><link point=\"2,3\"/><track course=\"1\" speed=\"1\"/>")), "a drawing is always a mark");
            var ms = new TrackStore();
            var mark = CotParser.Parse(ev("b-m-p-s-m", "h-g-i-g-o", ""))[0];
            var unit = CotParser.Parse(ev("a-f-G-U-C", "m-g", "<track course=\"1\" speed=\"0\"/>"))[0];
            ms.Apply(mark, FeedRole.Team); ms.Apply(unit, FeedRole.Team);
            var exp = ms.Snapshot().ToDictionary(t => t.Event.Uid, t => t.ExpiresUtc);
            Check(exp[mark.Uid] == DateTime.MaxValue && exp[unit.Uid] < DateTime.UtcNow.AddSeconds(5), "store: the mark never expires, the unit keeps its 1 s life");
            System.Threading.Thread.Sleep(1100);
            ms.Expire();
            Check(ms.Snapshot().Count == 1 && ms.Snapshot()[0].Event.Uid == mark.Uid, "after the stale time only the unit is gone");
            Check(CotWriter.MarkLife >= TimeSpan.FromDays(365), "marks TABTAK sends say a year");
        }

        // --- Marker relay: copies of our own markers don't take them over; deletes of them do ---
        {
            var own = new TrackStore { OwnPackage = "__mine" };
            string deleted = null;
            own.OwnDeleted += u => deleted = u;
            var ownMk = new CotEvent { Uid = "TABTAK-mk-1", Type = "b-m-p-s-m", Lat = 32.5, Lon = 36.7, Callsign = "Marker 1", Time = DateTime.UtcNow, Stale = DateTime.UtcNow.AddDays(1) };
            own.ApplyPackage("__mine", new[] { ownMk });
            string echoXml = CotWriter.For(ownMk).Replace("Marker 1", "Changed");
            Check(echoXml.Contains("<__tabtak/>"), "outgoing marker carries <__tabtak/>");
            Check(CotWriter.Delete("x", "b-m-p-s-m").Contains("<__tabtak/>") && CotShapes.Shape(new CotEvent { Uid = "s", Type = "u-d-f", Points = { new GeoPoint(1, 1), new GeoPoint(2, 2) } }).Contains("<__tabtak/>"), "outgoing delete and shape carry <__tabtak/>");
            own.Apply(CotParser.Parse(echoXml)[0], FeedRole.Team);
            var kept = own.Snapshot().Single(t => t.Event.Uid == "TABTAK-mk-1");
            Check(kept.Package == "__mine" && kept.Event.Callsign == "Marker 1", "echo of own marker leaves it ours and unchanged");
            own.Apply(CotParser.Parse(CotWriter.Delete("TABTAK-mk-1", "b-m-p-s-m"))[0], FeedRole.Team);
            Check(own.Snapshot().Count == 0 && deleted == "TABTAK-mk-1", "delete from another device removes own marker and reports it");
            own.Apply(CotParser.Parse(CotWriter.Delete("other", "b-m-p-s-m"))[0], FeedRole.Team);
            Check(deleted == "TABTAK-mk-1", "delete of an unknown uid reports nothing");
            var plainStore = new TrackStore();
            plainStore.ApplyPackage("__mine", new[] { ownMk });
            plainStore.Apply(CotParser.Parse(echoXml)[0], FeedRole.Team);
            Check(plainStore.Snapshot().Single().Package == null, "without OwnPackage a store behaves as before");
        }

        // --- UDP end to end ---
        int selfPort = FreePort(), teamPort = FreePort();
        var s2 = new TrackStore();
        using (var f1 = new UdpFeed(selfPort, FeedRole.Self, s2))
        using (var f2 = new UdpFeed(teamPort, FeedRole.Team, s2))
        using (var tx = new UdpClient())
        {
            f1.Start(); f2.Start();
            Check(f1.Error == null && f2.Error == null, "bind: " + f1.Error + f2.Error);
            string me = team.Replace("ANDROID-abc", "ME-1").Replace("Alpha 1-1", "Me");
            Send(tx, selfPort, me);
            Send(tx, teamPort, team);
            Send(tx, teamPort, ellipse);
            Send(tx, teamPort, "garbage");
            for (int i = 0; i < 50 && s2.Snapshot().Count < 3; i++) Thread.Sleep(20);
            Check(s2.Snapshot().Count == 3, "udp delivered 3 items, got " + s2.Snapshot().Count);
            Check(s2.SelfUid == "ME-1", "self uid from GNSS port");
            Check(f2.Rejected == 1, "garbage counted as rejected");
            using (var dup = new UdpFeed(teamPort, FeedRole.Team, s2)) { dup.Start(); Check(dup.Error != null, "second listener on same port reports an error"); }
        }

        // --- Rasters ---
        foreach (var name in new[] { "dem_none.tif", "dem_deflate.tif", "dem_lzw_pred.tif", "dem.asc" })
        {
            try
            {
                var g = ElevationGrid.Load(System.IO.Path.Combine(data, name));
                bool okSize = g.Width == 40 && g.Height == 30;
                bool okVals = g.At(0, 0) == 100 && g.At(39, 29) == 100 + 390 + 29 && g.At(7, 3) == 100 + 70 + 3;
                // centre of pixel (7,3): lon 25.075, lat 40 - 0.035
                double z = g.Sample(40 - 0.035, 25.075);
                Check(okSize && okVals && Near(z, 173, 1e-3), $"{name}: size/vals/sample ({g.At(7, 3)}, {z})");
                Check(g.GeoRef.Crs == Crs.Wgs84 && g.Min == 100 && g.Max == 519, $"{name}: crs/range {g.Min}..{g.Max}");
                g.RenderRelief(16, true, out int w, out int h, out int step);
                Check(w == 14 && h == 10 && step == 3, $"{name}: relief downsample {w}x{h} step {step}");
            }
            catch (Exception ex) { Check(false, name + ": " + ex.Message); }
        }

        // --- Data packages ---
        try
        {
            var pkg = DataPackage.Load(System.IO.Path.Combine(data, "test_package.zip"));
            Check(pkg.Name == "OBJ Iron package" && pkg.Uid == "pkg-test-1", "package manifest: " + pkg.Name + " " + pkg.Uid);
            Check(pkg.Events.Count == 5, "package items: " + pkg.Events.Count + " " + string.Join(",", pkg.Events.Select(x => x.Type + ":" + x.Callsign)));
            var cp = pkg.Events.FirstOrDefault(x => x.Uid == "m-checkpoint-1");
            Check(cp != null && cp.Type == "a-h-G" && cp.Callsign == "CP Enemy", "package CoT marker");
            var route = pkg.Events.FirstOrDefault(x => x.Type == "b-m-r");
            Check(route != null && route.Points.Count == 3 && route.IsDrawing, "package route");
            var poly = pkg.Events.FirstOrDefault(x => x.Callsign == "OBJ Iron");
            Check(poly != null && poly.Closed && poly.Points.Count == 5 && poly.StrokeArgb == unchecked((int)0xFFFF0000) && poly.FillArgb == 0x40FF0000, $"KML polygon + StyleMap colours {poly?.StrokeArgb:X} {poly?.FillArgb:X}");
            var hlz = pkg.Events.FirstOrDefault(x => x.Callsign == "HLZ Crow");
            Check(hlz != null && Near(hlz.Lat, 39.848, 1e-9) && Near(hlz.Lon, 25.205, 1e-9) && hlz.Remarks == "Landing zone", "KML point");
            Check(pkg.Events.Any(x => x.Callsign == "Phase line" && !x.Closed && x.Points.Count == 2), "KML line");
            Check(pkg.MapSources.Count == 1 && pkg.Skipped.Any(x => x.Contains("photo.jpg")), "map source found, photo skipped");
            var st = new TrackStore();
            st.ApplyPackage(pkg.Uid, pkg.Events);
            st.Clear(); st.Expire();
            Check(st.Snapshot().Count == 5, "package items survive Clear and Expire");
            st.RemovePackage(pkg.Uid);
            Check(st.Snapshot().Count == 0, "remove package");
        }
        catch (Exception ex) { Check(false, "package: " + ex); }

        // --- Outbound CoT round-trips through our own parser; chat log de-duplicates.
        var gx = CotWriter.GeoChat("me-uid", "Me & you", "T-1", "Alpha <1>", "Hi \"there\" & bye", 39.8, 25.2, out string gid);
        var ge = CotParser.Parse(gx).FirstOrDefault();
        Check(ge != null && ge.IsChat && ge.ChatId == "T-1" && ge.ChatRoom == "Alpha <1>" && ge.Remarks == "Hi \"there\" & bye" && ge.MessageId == gid && ge.ChatSender == "Me & you", "GeoChat round trip (escaping)");
        Check(!gx.Contains("source=\"ARMATAK."), "GeoChat not tagged as ArmaTAK's own");
        var log = new ChatLog();
        Check(log.AddIncoming(ge) && !log.AddIncoming(ge) && log.Unread == 1 && log.Messages("T-1").Count == 1, "chat log drops duplicates");
        log.MarkRead("T-1");
        Check(log.Unread == 0 && log.Conversations()[0].id == CotWriter.AllChatRooms, "chat log read state and order");
        var mk = new CotEvent { Uid = "mk1", Type = "b-m-p-s-m", Lat = 39.81, Lon = 25.21, Callsign = "OBJ <A>", StrokeArgb = -16776961 };
        var me2 = CotParser.Parse(CotWriter.Marker(mk)).FirstOrDefault();
        Check(me2 != null && me2.Uid == "mk1" && me2.Callsign == "OBJ <A>" && me2.StrokeArgb == -16776961 && Near(me2.Lat, 39.81, 1e-6), "marker round trip");
        var de = CotParser.Parse(CotWriter.Delete("mk1", "b-m-p-s-m")).FirstOrDefault();
        Check(de != null && de.IsDelete && de.DeleteTarget == "mk1", "delete round trip");
        var st2 = new TrackStore();
        st2.Apply(ge, FeedRole.Team);
        Check(st2.Snapshot().Count == 0 && st2.Chat.Unread == 1, "chat goes to the chat log, not the map");

        // --- What ArmaTAK's player chat relay sends (its own MessageCot::to_xml output).
        var room = CotParser.Parse(File.ReadAllText(System.IO.Path.Combine(data, "armatak-room.xml"))).FirstOrDefault();
        Check(room != null && room.IsChat && (room.ChatId ?? CotWriter.AllChatRooms) == CotWriter.AllChatRooms && room.ChatSender == "Alpha 1-2 <Lee>" && room.Remarks == "Moving to \"OBJ\" & holding", "ArmaTAK relay: room message parses");
        var dm = CotParser.Parse(File.ReadAllText(System.IO.Path.Combine(data, "armatak-direct.xml"))).FirstOrDefault();
        var log2 = new ChatLog();
        Check(dm != null && log2.AddIncoming(dm) && log2.Messages("ARMA-UID-LEE").Count == 1 && log2.Title("ARMA-UID-LEE") == "Alpha 1-2 <Lee>", "ArmaTAK relay: direct message is a conversation with the sender");
        var old = System.IO.Path.GetTempFileName();
        File.WriteAllText(old, "SettingsVersion=6\nChat=False\nToolbar=basemap,contacts\n");
        var olds = Settings.LoadFrom(old);
        Check(olds.Chat && olds.Toolbar.Split(',').Contains("chat"), "v0.6 settings turn chat on and pin it once");
        File.Delete(old);

        // --- 2525C tactical graphics, exactly as ArmaTAK's tactical.rs sends them (and the APP-28 CoT builder).
        var tg = CotParser.Parse(File.ReadAllText(System.IO.Path.Combine(data, "armatak-tactical-graphics.xml"))).ToDictionary(x => x.Uid);
        Check(tg.Count == 6, "six tactical graphics parse: " + tg.Count);
        var axis = tg["tg-axis"];
        Check(axis.Sidc == "GFGPOLAGM-----X" && axis.Mod("T") == "1 BG" && axis.Points.Count == 2 && axis.MilsymPoint.HasValue, "axis: SIDC, T, two vertices, width point kept apart from the vertices");
        Check(axis.Points[0].Lat > axis.Points[1].Lat && axis.MilsymPoint.Value.Lat < axis.Points[0].Lat, "axis: tip first, width point behind the tip");
        var rfa = tg["tg-rfa"];
        Check(rfa.HasEllipse && rfa.Mod("AM") == "150" && rfa.Mod("T") == "CHURCH" && rfa.Sidc == "GFFPACRC-------", "RFA circle carries AM radius and T");
        var dp = tg["tg-dp"];
        Check(dp.Type == "a-u-G" && dp.Sidc == "GFGPGPPD-------" && !dp.IsDrawing, "decision point is a marker");
        Check(tg["tg-block"].Points.Count == 3 && !tg["tg-block"].Closed, "block task: three open control points");
        var nai = tg["tg-nai"];
        Check(nai.Closed && nai.Dashed && nai.Mod("T") == "3", "NAI: closed, dashed (anticipated)");
        Check(tg["tg-pl"].Mod("T") == "GOLD" && !tg["tg-pl"].Dashed, "phase line: T, solid");
        var plain = CotParser.Parse(rect)[0];
        Check(plain.Sidc == null && !plain.Dashed && plain.Modifiers.Count == 0, "plain drawings carry no 2525C");

        // --- Arma marker symbols (v0.9.12), exactly as ArmaTAK's map_symbol.rs writes them.
        var am = CotParser.Parse(File.ReadAllText(System.IO.Path.Combine(data, "armatak-marker-symbols.xml"))).ToDictionary(x => x.Uid);
        Check(am.Count == 4, "four Arma marker symbols parse: " + am.Count);
        Check(am["am-metis"].Sidc == "SFGPUCI---AE---" && am["am-metis"].Mod("M") == "A COY" && am["am-metis"].Mod("F") == "(+)" && am["am-metis"].ArmaMarker == "mts_blu_frameshape",
            "Metis unit: SIDC with HQ + echelon, modifiers, Arma class");
        Check(am["am-obj"].IconsetPath == "2c3115af-09a8-553e-b202-f91dcaab7889/Draw/hd_objective.png" && am["am-obj"].ArmaMarker == "hd_objective" && am["am-obj"].StrokeArgb == unchecked((int)0xFFE50000),
            "iconset marker: icon path, Arma class, colour");
        Check(am["am-cp"].Sidc == "GFGPGPPK------X" && !am["am-cp"].IsDrawing, "NATO Markers+ check point is a 2525C point graphic");
        var mine = new CotEvent { Uid = "TABTAK-mk-1", Type = "b-m-p-s-m", Lat = 1, Lon = 2, Callsign = "Obj", StrokeArgb = -65536, ArmaMarker = "mil_objective",
            IconsetPath = "2c3115af-09a8-553e-b202-f91dcaab7889/Draw/mil_objective.png" };
        var back = CotParser.Parse(CotWriter.Marker(mine))[0];
        Check(back.ArmaMarker == "mil_objective" && back.IconsetPath == mine.IconsetPath, "a tablet marker carries its Arma class and icon both ways");
        Check(CotParser.Parse(CotWriter.Marker(new CotEvent { Uid = "x", Type = "b-m-p-s-m", Callsign = "x" }))[0].ArmaMarker == null, "plain markers carry no Arma class");

        // --- Heights: feet above mean sea level. Reference values from ArmaTAK's own egm96 crate (exact model).
        const double ALTIS_N = 40.38, SALKHAD_N = 22.95;
        Check(Geoid.Available && Math.Abs(Geoid.Undulation(39.85, 25.2) - ALTIS_N) < 1.0, $"EGM96 geoid at Altis {Geoid.Undulation(39.85, 25.2):0.0} m (ArmaTAK's model: {ALTIS_N} m)");
        Check(Math.Abs(Geoid.Undulation(32.49, 36.71) - SALKHAD_N) < 1.5, $"EGM96 geoid at Salkhad {Geoid.Undulation(32.49, 36.71):0.0} m (ArmaTAK's model: {SALKHAD_N} m)");
        Check(Units.FtMsl(304.8) == "1,000 ft MSL" && Units.Ft(0) == "0 ft", "metres shown as feet MSL");
        var gga = new NmeaState().Feed("$GPGGA,123456.00,3229.4000,N,03642.6600,E,1,12,0.8,500.0,M,20.0,M,,*00");
        Check(gga != null && Math.Abs(gga.Hae - 520.0) < 0.01, "NMEA GGA altitude plus geoid separation is HAE");
        var armaGga = new NmeaState().Feed("$GPGGA,123456.00,3229.4000,N,03642.6600,E,1,12,0.8,520.0,M,0.0,M,,*00");
        Check(armaGga != null && Math.Abs(armaGga.Hae - 520.0) < 0.01, "ArmaTAK's GGA (its HAE, separation 0) stays HAE");

        TakServerChecks();

        // --- CAS 9-lines (v0.9.15): ATAK-MIL's <nineline> form, as ArmaTAK's ninelines.rs reads it ---
        // Magnetic declination: WMM2025, reference values from the world_magnetic_model crate ArmaTAK uses (8 Dec 2026, sea level).
        var wmmDay = new DateTime(2026, 12, 8, 0, 0, 0, DateTimeKind.Utc);
        foreach (var (la9, lo9, dec) in new[] { (39.933, 25.214, 5.560), (32.4, 36.66, 5.019), (37.27, -115.8, 11.335), (49.69, -99.27, 4.364), (-33.86, 151.21, 12.827), (64.0, -20.0, -9.955), (0.0, 0.0, -3.777), (-60.0, 140.0, 30.614) })
            Check(Near(Magnetic.Declination(la9, lo9, wmmDay), dec, 0.01), $"WMM2025 declination at {la9},{lo9}: {Magnetic.Declination(la9, lo9, wmmDay):0.000} (crate {dec})");
        Check(Near(Magnetic.ToMagnetic(5, 39.933, 25.214, wmmDay), 359.44, 0.01), "true 005 is 359.4 magnetic where declination is 5.6 E");
        // v0.9.22: the model is picked by date the way DCS World does (its Data\MagVar\COF files, WMM 1985-2025, newest epoch
        // at or before the date). Reference values: pygeomag 1.1 run on DCS's own COF files (Salkhad 32.40 36.70, Batumi 41.6 41.6).
        foreach (var (y9, mo9, d9, ep9, sal9, bat9) in new[] { (2026, 12, 9, 2025, 5.018, 6.920), (2016, 6, 21, 2015, 4.627, 6.420), (2020, 1, 1, 2020, 4.866, 6.699),
                     (2009, 7, 2, 2005, 4.040, 5.853), (1987, 7, 2, 1985, 3.087, 4.809), (1944, 6, 6, 1985, 0.619, 3.237), (2034, 1, 1, 2025, 5.115, 7.087) })
        {
            var day9 = new DateTime(y9, mo9, d9, 12, 0, 0, DateTimeKind.Utc);
            Check(Magnetic.ModelName(day9) == "WMM-" + ep9, $"{day9:yyyy-MM-dd} uses WMM-{ep9} like DCS (got {Magnetic.ModelName(day9)})");
            Check(Near(Magnetic.Declination(32.40, 36.70, day9), sal9, 0.01) && Near(Magnetic.Declination(41.6, 41.6, day9), bat9, 0.01),
                $"{day9:yyyy-MM-dd} declination Salkhad {Magnetic.Declination(32.40, 36.70, day9):0.000} (ref {sal9}), Batumi {Magnetic.Declination(41.6, 41.6, day9):0.000} (ref {bat9})");
        }
        // Bearings setting: true by default; magnetic subtracts the declination on the MagneticDate.
        {
            var bs = new Settings();
            bs.ApplyBearings();
            Check(!Bearings.UseMagnetic && Magnetic.ModelDate == null && Bearings.Format(90, 32.4, 36.7) == "090°T", "bearings are true by default: " + Bearings.Format(90, 32.4, 36.7));
            bs.Bearings = "magnetic"; bs.MagneticDate = "2016-06-21"; bs.ApplyBearings();
            Check(Bearings.UseMagnetic && Magnetic.ModelName() == "WMM-2015" && Bearings.Format(90, 32.40, 36.70) == "085°M", "magnetic on 2016-06-21 at Salkhad: 090°T reads " + Bearings.Format(90, 32.40, 36.70));
            Check(Bearings.Format(2, 32.40, 36.70) == "357°M" && Bearings.Format(double.NaN, 0, 0) == "---°", "magnetic wraps below 000, unknown course shows ---°");
            Check(Settings.TryMagneticDate("2016-06-21", out _) && !Settings.TryMagneticDate("21/06/2016", out _) && !Settings.TryMagneticDate("", out _), "magnetic date is YYYY-MM-DD");
            bs.Bearings = "true"; bs.MagneticDate = ""; bs.ApplyBearings();
            Check(Bearings.Format(90, 32.40, 36.70) == "090°T" && Magnetic.ModelDate == null, "and back to true");
        }
        foreach (var ok9 in new[] { "1111", "1511", "1788", "1688" }) Check(NineLine.ValidLaserCode(ok9), "laser code " + ok9);
        foreach (var bad9 in new[] { "1110", "1789", "1811", "2111", "151", "15111", "abcd", "" }) Check(!NineLine.ValidLaserCode(bad9), "bad laser code " + bad9);
        Check(NineLine.KeyholeIndex("Keyhole C") == 2 && NineLine.KeyholeIndex("keyhole a") == 0 && NineLine.KeyholeIndex("Park") == -1, "keyhole names");
        Check(NineLine.TargetName(new DateTime(2026, 11, 21, 4, 5, 22, DateTimeKind.Utc)) == "TGT.21.040522", "target named like ATAK-MIL (TGT.21.040522)");

        // The captured ATAK-MIL 5.8 9-line reads back with every line.
        var cap = CotParser.Parse(File.ReadAllText(Path.Combine(data, "atakmil58_target_nineline.xml")))[0];
        var c9 = cap.NineLine;
        Check(c9 != null && c9.Toc == 2 && c9.Moc == "BOT" && c9.IpName == "Park" && c9.IpUid == "a32c5218-8d22-4a95-ac32-d1907fbe8727", "ATAK-MIL 9-line: game plan and line 1");
        Check(c9 != null && c9.Line2.StartsWith("35.88") && c9.Line3.StartsWith("4692.86") && c9.Mark == 2 && c9.LaserCode == "1511", "ATAK-MIL 9-line: lines 2, 3, 7");
        Check(c9 != null && c9.EgressName == "Pumphouse" && c9.EgressHeading == "322.0" && c9.Pull == "R Pull" && c9.UseBlock && c9.BlockLow == 12000 && c9.BlockHigh == 15000, "ATAK-MIL 9-line: egress");
        Check(c9 != null && c9.Munition == "GBU-12" && c9.MunitionCount == 10 && c9.MunitionCategory == "GBU" && c9.Threats.Count == 1 && c9.CreatorCallsign == "ZU1" && !c9.HasFah && c9.FahOffset == 25, "ATAK-MIL 9-line: munition, threat, creator, FAH");
        var capLines = c9 == null ? new System.Collections.Generic.List<string>() : c9.Lines(cap, u => null);
        Check(capLines.Count >= 11 && capLines[0] == "Game plan: Type 2, BOT, GBU-12 x10" && capLines[2] == "2  Heading: 036°M" && capLines[7] == "7  Mark: LASER 1511"
              && capLines.Any(l => l.Contains("Threat SA-2f (Interrupted)")), "ATAK-MIL 9-line shown as lines: " + string.Join(" / ", capLines));

        // A 9-line built here: IP 4 km south-west, egress 3 km north, keyhole maths.
        double tLat = 32.40, tLon = 36.66;
        var built = new NineLine { Toc = 1, Moc = "BOC", IpName = "IP Red", Description = "T-72 in the open", Mark = 2, LaserCode = "1688", EgressName = "Egress Blue", Pull = "L Pull",
                                   UseBlock = true, BlockLow = 8000, BlockHigh = 10000, HasFah = true, FahOffset = 20, FahWidth = 40, Dci = "RH", CreatorUid = "ANDROID-me", CreatorCallsign = "Hammer 1",
                                   ClosestUid = "ANDROID-me", Munition = "2.75\" Flechette (M255)", MunitionCategory = "Rotary", MunitionDescription = "(range: 1000m)", MunitionCount = 6 };
        double m1 = 1 / 111320.0, m1lon = 1 / (111320.0 * Math.Cos(tLat * Math.PI / 180));
        var ipPt = new GeoPoint(tLat - 2828 * m1, tLon - 2828 * m1lon);
        var egPt = new GeoPoint(tLat + 3000 * m1, tLon);
        built.Compute(tLat, tLon, ipPt, egPt, 0, wmmDay);
        double l2 = double.Parse(built.Line2, System.Globalization.CultureInfo.InvariantCulture), l3 = double.Parse(built.Line3, System.Globalization.CultureInfo.InvariantCulture);
        Check(Near(l2, 45 - 5.019, 0.3) && Near(l3, 4000, 15), $"line 2 is the magnetic heading IP -> target ({built.Line2}, wanted ~{45 - 5.019:0.0}) and line 3 metres ({built.Line3})");
        Check(built.EgressHeading == "355.0" && Near(double.Parse(built.EgressDistance, System.Globalization.CultureInfo.InvariantCulture), 3000, 10), $"egress heading magnetic ({built.EgressHeading}) and distance ({built.EgressDistance})");
        var kh = built.Clone(); kh.IpName = "Keyhole C"; kh.IpUid = "";
        kh.Compute(tLat, tLon, null, egPt, 8, wmmDay);
        Check(kh.Line2 == "0.0" && kh.Line3 == "8.0" && kh.DistanceText() == "8.0 km", $"Keyhole C: heading 0.0, 8.0 km for rotary wing, as ATAK-MIL writes it ({kh.Line2}, {kh.Line3})");
        var tev = new CotEvent { Uid = "TABTAK-9l-test", Type = "a-h-G", Lat = tLat, Lon = tLon, Hae = 900 + Geoid.Undulation(tLat, tLon), Callsign = "TGT.08.034500", NineLine = built };
        built.IpUid = "TABTAK-9l-test-ip"; built.EgressUid = "TABTAK-9l-test-cp";
        string x9 = CotWriter.For(tev);
        Check(x9.Contains("type=\"a-h-G\"") && x9.Contains("<nineline cas_moc=\"BOC\"") && x9.Contains("line_1_uid=\"TABTAK-9l-test-ip\"") && x9.Contains("line_9_uid=\"TABTAK-9l-test-cp\"")
              && x9.Contains("name=\"2.75&quot; Flechette (M255)[6]\"") && x9.Contains("<creator uid=\"ANDROID-me\" callsign=\"Hammer 1\"") && x9.Contains("<contact callsign=\"TGT.08.034500\"/>")
              && x9.IndexOf("<nineline ") < x9.IndexOf("<contact ") && !x9.Contains("<takv"), "the target goes out in ATAK-MIL's layout");
        var back9 = CotParser.Parse(x9)[0];
        Check(back9.NineLine != null && back9.NineLine.Line2 == built.Line2 && back9.NineLine.Dci == "RH" && back9.NineLine.FahWidth == 40 && back9.NineLine.HasFah && back9.NineLine.LaserCode == "1688"
              && back9.NineLine.Munition == "2.75\" Flechette (M255)" && back9.NineLine.MunitionCount == 6 && back9.NineLine.BlockHigh == 10000 && Near(back9.Hae, tev.Hae, 0.06) && back9.Callsign == "TGT.08.034500",
              "the 9-line reads back unchanged (it is how mymarkers.cot keeps it)");
        var bl = back9.NineLine.Lines(back9, u => u == "ANDROID-me" ? new CotEvent { Uid = u, Callsign = "Hammer 1", Lat = tLat - 500 * m1, Lon = tLon } : null);
        Check(bl[4] == "4  Elevation: 2,953 ft MSL" && bl[8].StartsWith("8  Friendlies: Hammer 1, 175°M ") && bl[9].Contains("L Pull") && bl[9].Contains("block 8,000-10,000 ft"), "9-line lines: " + string.Join(" / ", bl));
        Check(CotWriter.For(new CotEvent { Uid = "m", Type = "b-m-p-s-m", Lat = 1, Lon = 1 }).IndexOf("<nineline") < 0, "plain markers carry no 9-line");

        // --- Report a bug (v0.9.24) ---
        Check(BugReport.Redact("TakUser=bob\nTakPassword=hunter2\nApiKey = abc\nTakHost=h\nTakPassword=\n").Split('\n') is var rl
              && rl[0] == "TakUser=bob" && rl[1] == "TakPassword=(removed)" && rl[2] == "ApiKey =(removed)" && rl[3] == "TakHost=h" && rl[4] == "TakPassword=", "bug report: passwords and keys taken out of the settings");
        Check(BugReport.ValidRepo("Roborob1234/TABTAK") && !BugReport.ValidRepo("x/../y?z") && !BugReport.ValidRepo("evil.com/a/b") && !BugReport.ValidRepo(""), "bug report: repo names checked");
        var br = new BugReport { Title = "Map goes black", What = "After zooming in past 19 the map is black & white noise.", Steps = "1. Open Salkhad 2. zoom in", Expected = "Imagery", Reporter = "Alpha 1-1",
            CreatedUtc = new DateTime(2026, 12, 15, 20, 0, 0, DateTimeKind.Utc), State = { "Feed: UDP 4349", "TAK Server: Connected" },
            Log = Enumerable.Range(0, 300).Select(i => "12:00:00Z  line " + i + " " + new string('x', 60)).ToArray(), SettingsText = "TakPassword=(removed)" };
        string bmd = br.Markdown(true);
        Check(bmd.StartsWith(BugReport.Marker) && bmd.Contains("### What happened\nAfter zooming".Replace("\n", Environment.NewLine)) && bmd.Contains("Alpha 1-1") && bmd.Contains("Version: TABTAK ")
              && bmd.Contains("TAK Server: Connected") && bmd.Contains("line 299") && bmd.Contains("line 0 ") && bmd.Contains("TakPassword=(removed)"), "bug report: full report has every part");
        Check(br.IssueTitle == "[Bug] Map goes black" && new BugReport { What = new string('a', 200) }.IssueTitle.Length <= 77, "bug report: issue title");
        string burl = br.IssueUrl("Roborob1234/TABTAK");
        Check(burl.StartsWith("https://github.com/Roborob1234/TABTAK/issues/new?labels=bug&title=%5BBug%5D%20Map%20goes%20black&body=") && burl.Length < 6000
              && Uri.UnescapeDataString(burl.Substring(burl.IndexOf("&body=") + 6)).Contains("After zooming in past 19 the map is black & white noise.")
              && !Uri.UnescapeDataString(burl).Contains("line 0 ") && !Uri.UnescapeDataString(burl).Contains("TakPassword"), "bug report: GitHub link is short, keeps the description, leaves out settings (" + burl.Length + " chars)");
        Check(br.IssueUrl("evil.com/x/y").StartsWith("https://github.com/" + BugReport.DefaultRepo + "/"), "bug report: a bad repo setting falls back to TABTAK");
        var bdir = Path.Combine(Path.GetTempPath(), "tabtak-bugtest-" + Guid.NewGuid().ToString("N"));
        string bzip = br.Save(new byte[] { 0x89, 0x50, 0x4E, 0x47 }, bdir);
        string bzip2 = br.Save(null, bdir);
        using (var za = System.IO.Compression.ZipFile.OpenRead(bzip))
            Check(Path.GetFileName(bzip) == "TABTAK-bug-20261215-200000.zip" && za.Entries.Select(x => x.FullName).OrderBy(x => x).SequenceEqual(new[] { "report.md", "screenshot.png" })
                  && new StreamReader(za.GetEntry("report.md").Open()).ReadToEnd() == bmd, "bug report: zip holds report.md and screenshot.png");
        Check(bzip2 != bzip && Path.GetFileName(bzip2) == "TABTAK-bug-20261215-200000-2.zip", "bug report: a second report the same second gets its own name");
        Directory.Delete(bdir, true);
        // The log file: kept between runs as tabtak.1.log, rolled when too big, shared for reading while open.
        var ldir = Path.Combine(Path.GetTempPath(), "tabtak-logtest-" + Guid.NewGuid().ToString("N"));
        AppLog.Start(ldir); AppLog.Info("first run line"); AppLog.Warn("a warning"); AppLog.Error("an error", new InvalidOperationException("boom"));
        AppLog.Start(ldir); AppLog.Info("second run line");
        var lf = AppLog.ReadFiles();
        string cur = lf.Count > 0 ? Encoding.UTF8.GetString(lf[0].Value) : "", prev = lf.Count > 1 ? Encoding.UTF8.GetString(lf[1].Value) : "";
        Check(lf.Count == 2 && lf[0].Key == "tabtak.log" && lf[1].Key == "tabtak.1.log" && cur.Contains("INFO  second run line") && !cur.Contains("first run line")
              && prev.Contains("INFO  first run line") && prev.Contains("WARN  a warning") && prev.Contains("ERROR an error: InvalidOperationException: boom") && prev.Contains(" log started."),
              "log: this run in tabtak.log, the last run in tabtak.1.log, with levels");
        Check(System.Text.RegularExpressions.Regex.IsMatch(cur, @"^\d{4}-\d\d-\d\d \d\d:\d\d:\d\d\.\d{3}Z INFO  ", System.Text.RegularExpressions.RegexOptions.Multiline), "log: lines carry a UTC date and time");
        AppLog.Info("same"); AppLog.Info("same"); AppLog.Info("same"); AppLog.Info("different");
        cur = Encoding.UTF8.GetString(AppLog.ReadFiles()[0].Value);
        Check(System.Text.RegularExpressions.Regex.Matches(cur, "INFO  same").Count == 1 && cur.Contains("(last line repeated 2 more times)"), "log: a repeated line is counted, not repeated");
        AppLog.MaxBytes = 4000; for (int i = 0; i < 100; i++) AppLog.Info("filler " + i + " " + new string('y', 80));
        Check(new FileInfo(AppLog.FilePath).Length <= 4200 && File.Exists(AppLog.PreviousPath) && Encoding.UTF8.GetString(AppLog.ReadFiles()[0].Value).Contains("filler 99"), "log: a log that grows too big rolls over to tabtak.1.log");
        AppLog.MaxBytes = 2 * 1024 * 1024;
        br.LogFiles = AppLog.ReadFiles();
        string lzip = br.Save(null, ldir);
        using (var za = System.IO.Compression.ZipFile.OpenRead(lzip))
            Check(za.GetEntry("logs/tabtak.log") != null && za.GetEntry("logs/tabtak.1.log") != null && new StreamReader(za.GetEntry("logs/tabtak.log").Open()).ReadToEnd().Contains("filler 99")
                  && new StreamReader(za.GetEntry("report.md").Open()).ReadToEnd().Contains("- Log files: logs/tabtak.log ("), "bug report: the log files go into the zip under logs/");
        AppLog.Stop(); Directory.Delete(ldir, true);
        AppLog.Clear(); for (int i = 0; i < 400; i++) AppLog.Add("event " + i); AppLog.Add("event 399");
        Check(AppLog.Lines().Length == 300 && AppLog.Lines()[299].EndsWith("event 399") && AppLog.Lines()[0].EndsWith("event 100") && AppLog.Lines(5).Length == 5, "bug report: log keeps the last 300 lines, repeats dropped");
        var bset = Path.Combine(Path.GetTempPath(), "tabtak-bugset-" + Guid.NewGuid().ToString("N") + ".ini");
        var bst = Settings.LoadFrom(bset); Check(bst.BugReportRepo == "Roborob1234/TABTAK", "bug report: default repo");
        bst.BugReportRepo = "someone/tabtak-bugs"; bst.Save(); Check(Settings.LoadFrom(bset).BugReportRepo == "someone/tabtak-bugs", "bug report: BugReportRepo= saved and read");
        Check(Settings.LoadFrom(bset).AutoPublish, "auto-publish: on by default (markers go into the TAK mission as before)");
        bst.AutoPublish = false; bst.Save(); Check(!Settings.LoadFrom(bset).AutoPublish && File.ReadAllText(bset).Contains("AutoPublish=false"), "auto-publish: AutoPublish=false saved and read");
        File.WriteAllText(bset, "BugReportRepo=https://evil/x\n"); Check(Settings.LoadFrom(bset).BugReportRepo == "Roborob1234/TABTAK", "bug report: bad BugReportRepo= ignored");
        File.Delete(bset);

        Console.WriteLine($"{passes} passed, {fails} failed");
        return fails == 0 ? 0 : 1;
    }

    // --- TAK Server link: account from ArmaTAK, enrollment, TLS streaming, against a stand-in TAK Server ---
    static void TakServerChecks()
    {
        var acct = CotParser.Parse("<event version=\"2.0\" uid=\"ARMATAK-TAKSERVER\" type=\"y-a-t-s\" how=\"m-g\" time=\"2026-12-06T04:00:00Z\" start=\"2026-12-06T04:00:00Z\" stale=\"2026-12-06T04:05:00Z\"><point lat=\"0\" lon=\"0\"/><detail><__takserver host=\"tak.example\" enrollPort=\"8446\" streamPort=\"8089\" username=\"zeus\" password=\"p&amp;w\" role=\"zeus\"/></detail></event>");
        var prof = acct.Count == 1 ? TakServerProfile.FromEvent(acct[0]) : null;
        Check(prof != null && prof.Host == "tak.example" && prof.Username == "zeus" && prof.Password == "p&w" && prof.StreamPort == 8089 && prof.RoleLabel == "Zeus", "TAK Server account from ArmaTAK");
        var accStore = new TrackStore(); CotEvent got = null; accStore.TakServerAccount += ev => got = ev;
        accStore.Apply(acct[0], FeedRole.Team);
        Check(got != null && accStore.Snapshot().Count == 0, "account event raised, not drawn");
        // Security review S9: packages nested more than 2 deep are not opened.
        byte[] Zip(string name, byte[] content)
        {
            using (var ms = new MemoryStream())
            {
                using (var z = new System.IO.Compression.ZipArchive(ms, System.IO.Compression.ZipArchiveMode.Create, true))
                using (var es = z.CreateEntry(name).Open()) es.Write(content, 0, content.Length);
                return ms.ToArray();
            }
        }
        var inner = Encoding.UTF8.GetBytes("<event version=\"2.0\" uid=\"deep\" type=\"a-h-G\" how=\"h-e\" time=\"2026-12-06T04:00:00Z\" start=\"2026-12-06T04:00:00Z\" stale=\"2026-12-06T05:00:00Z\"><point lat=\"1\" lon=\"1\"/><detail/></event>");
        var nested = Zip("a.cot", inner);
        for (int i = 0; i < 4; i++) nested = Zip("p" + i + ".zip", nested);
        var deepFile = Path.Combine(Path.GetTempPath(), "tabtak-s9-" + Guid.NewGuid().ToString("N") + ".zip");
        File.WriteAllBytes(deepFile, nested);
        try { var dp = DataPackage.Load(deepFile); Check(dp.Events.Count == 0 && dp.Skipped.Any(x => x.Contains("nested too deep")), "data packages nested too deep are not opened"); }
        finally { File.Delete(deepFile); }
        // Security review S10: live contacts and chat ids are bounded.
        var flood = new TrackStore();
        for (int i = 0; i < TrackStore.MaxTracks + 300; i++)
            flood.Apply(new CotEvent { Uid = "flood-" + i, Type = "a-h-G", Lat = 1, Lon = 1, Time = DateTime.UtcNow, Stale = DateTime.UtcNow.AddMinutes(5) }, FeedRole.Team);
        Check(flood.Snapshot().Count <= TrackStore.MaxTracks && flood.Snapshot().Any(t => t.Event.Uid == "flood-" + (TrackStore.MaxTracks + 299)), "contacts capped at " + TrackStore.MaxTracks + ", newest kept");
        // Security review S11: an account decides where TABTAK sends everything, so only from this PC or our own ArmaTAK.
        UdpFeed.SelfSource = null;
        Check(UdpFeed.TrustedForAccount(System.Net.IPAddress.Loopback), "TAK account accepted from this PC");
        Check(!UdpFeed.TrustedForAccount(System.Net.IPAddress.Parse("192.168.1.50")), "TAK account refused from another LAN host");
        UdpFeed.SelfSource = System.Net.IPAddress.Parse("192.168.1.20");
        Check(UdpFeed.TrustedForAccount(System.Net.IPAddress.Parse("192.168.1.20")), "TAK account accepted from the ArmaTAK that sends our position");
        Check(!UdpFeed.TrustedForAccount(System.Net.IPAddress.Parse("192.168.1.50")), "TAK account still refused from others");
        UdpFeed.SelfSource = null;
        // Security review S3: only this PC, unless another computer is allowed.
        UdpFeed.AllowedSources = new string[0];
        Check(UdpFeed.SourceAllowed(System.Net.IPAddress.Loopback), "CoT from this PC accepted");
        Check(!UdpFeed.SourceAllowed(System.Net.IPAddress.Parse("192.0.2.77")), "CoT from another computer refused by default");
        UdpFeed.AllowedSources = new[] { "192.0.2.77" };
        Check(UdpFeed.SourceAllowed(System.Net.IPAddress.Parse("192.0.2.77")) && !UdpFeed.SourceAllowed(System.Net.IPAddress.Parse("192.0.2.78")), "AllowedSources lets in just the listed computer");
        UdpFeed.AllowedSources = new[] { "any" };
        Check(UdpFeed.SourceAllowed(System.Net.IPAddress.Parse("192.0.2.78")), "AllowedSources=any lets everyone in");
        UdpFeed.AllowedSources = new string[0];
        var big = new StringBuilder("<event version=\"2.0\" uid=\"big\" type=\"u-d-f\" how=\"h-e\" time=\"2026-12-06T04:00:00Z\" start=\"2026-12-06T04:00:00Z\" stale=\"2026-12-06T05:00:00Z\"><point lat=\"1\" lon=\"1\"/><detail>");
        for (int i = 0; i < 3000; i++) big.Append($"<link point=\"1.{i:0000},1.0\"/>");
        big.Append("</detail></event>");
        var bigEv = CotParser.Parse(big.ToString());
        Check(bigEv.Count == 1 && bigEv[0].Points.Count == CotParser.MaxPoints, "drawing points capped at " + CotParser.MaxPoints);
        Check(CotWriter.TakLinkStatus(true, "me-1").Contains("type=\"y-a-t-l\"") && CotWriter.TakLinkStatus(true, "me-1").Contains("linked=\"true\" uid=\"me-1\""), "TAK link status for ArmaTAK (y-a-t-l)");
        // Security review S1: terrain names are plain identifiers only.
        Check(CotParser.CleanWorld(" Salkhad ") == "salkhad" && CotParser.CleanWorld("chernarus_summer") == "chernarus_summer", "plain terrain names kept");
        Check(CotParser.CleanWorld("altis\nImagery=\\\\evil\\share") == null && CotParser.CleanWorld("../x") == null && CotParser.CleanWorld("") == null, "terrain names with line breaks or paths refused");
        var inj = CotParser.Parse("<event version=\"2.0\" uid=\"s\" type=\"a-f-G\" how=\"m-g\" time=\"2026-12-06T04:00:00Z\" start=\"2026-12-06T04:00:00Z\" stale=\"2026-12-06T04:05:00Z\"><point lat=\"1\" lon=\"1\"/><detail><__armatak world=\"altis&#10;Imagery=x\"/></detail></event>");
        Check(inj.Count == 1 && inj[0].World == null, "CoT terrain name with &#10; ignored");

        var buf = new StringBuilder("<?xml version=\"1.0\"?><event uid=\"a\"><detail/></event><event uid=\"b\"/><event uid=\"c\"><det");
        var fr = TakFraming.TakeEvents(buf);
        Check(fr.Count == 2 && fr[0].EndsWith("</event>") && fr[1] == "<event uid=\"b\"/>" && buf.ToString() == "<event uid=\"c\"><det", "TAK Server framing");
        Check(TakFraming.JsonString("{\"signedCert\":\"QUJD\\n\",\"ca0\":\"x\"}", "signedCert") == "QUJD\n", "enrollment JSON");
        var ne = TakFraming.NameEntries("<ns2:certificateConfig><nameEntries><nameEntry name=\"O\" value=\"TAK\"/><nameEntry name=\"OU\" value=\"Arma\"/></nameEntries></ns2:certificateConfig>");
        Check(ne.Count == 2 && ne[0].Value == "TAK" && ne[1].Key == "OU", "enrollment name entries");
        var subj = new System.Security.Cryptography.X509Certificates.X500DistinguishedName(TakFraming.CsrSubject("armatak-blufor", ne));
        var rdn = new System.Security.Cryptography.X509Certificates.X500DistinguishedName(subj.RawData).Format(false);
        Check(subj.RawData.Length > 0 && TakFraming.CsrSubject("a,b", ne) == "OU=Arma, O=TAK, CN=a_b", "CSR subject: CN first when encoded (" + rdn + ")");
        var pemCsr = TakFraming.CsrPem(new byte[] { 1, 2, 3 });
        Check(pemCsr == "-----BEGIN CERTIFICATE REQUEST-----\nAQID\n-----END CERTIFICATE REQUEST-----\n", "CSR sent as PEM text");

        var mnames = TakFraming.MissionNames("{\"version\":\"3\",\"data\":[{\"name\":\"ArmaTAK OPFOR\",\"uids\":[{\"data\":\"u\",\"details\":{\"name\":\"nested\"}}]},{\"name\":\"ArmaTAK BLUFOR\",\"keywords\":[]}]}");
        Check(mnames.Count == 2 && mnames[0] == "ArmaTAK BLUFOR" && mnames[1] == "ArmaTAK OPFOR", "Data Sync mission names (" + string.Join("|", mnames) + ")");
        Check(TakFraming.PickMission(mnames, "west", "BLUFOR") == "ArmaTAK BLUFOR" && TakFraming.PickMission(mnames, "east", "OPFOR") == "ArmaTAK OPFOR", "markers go into the side's mission");
        Check(TakFraming.PickMission(mnames, "zeus", "Zeus") == null && TakFraming.PickMission(new[] { "Zeus notes" }, "zeus", "Zeus") == "Zeus notes", "Zeus never writes into a side's mission");
        Check(TakFraming.PickMission(new[] { "Op X" }, "west", "BLUFOR") == "Op X" && TakFraming.PickMission(new string[0], "west", "BLUFOR") == null, "only mission used; none, none");
        var tg = TakFraming.PublishTargets(new[] { "Alpha plan", "ArmaTAK BLUFOR", "ArmaTAK OPFOR", "Zeus notes" }, "west", "BLUFOR");
        Check(tg.Count == 4 && tg[0] == "ArmaTAK BLUFOR", "package publish: side's mission offered first (" + string.Join("|", tg) + ")");
        Check(string.Join("|", TakFraming.PublishTargets(new[] { "ArmaTAK BLUFOR", "Zeus notes" }, "zeus", "Zeus")) == "Zeus notes", "package publish: Zeus only into Zeus missions");
        Check(TakFraming.PublishTargets(new string[0], "west", "BLUFOR").Count == 0, "package publish: no missions, no choice");
        Check(TakFraming.UploadName("Op <x>/y?.zip") == "Op _x__y_.zip" && TakFraming.UploadName("") == "package.zip", "package publish: file name safe for the TAK Server");
        Check(TakFraming.UploadMime("a.KMZ") == "application/vnd.google-earth.kmz" && TakFraming.UploadMime("a.dpk") == "application/x-zip-compressed", "package publish: file types");
        var kmlEv = new CotEvent { Uid = "k1", Type = "b-m-p-s-m", Lat = 1, Lon = 2, Callsign = "From KML" };
        Check(TakFraming.PackageItemCot(kmlEv, DateTime.UtcNow).Contains("uid=\"k1\""), "package publish: KML item written as a marker");
        Check(TakFraming.ToMission("<event><detail><x/></detail></event>", "A&B") == "<event><detail><x/><marti><dest mission=\"A&amp;B\"/></marti></detail></event>", "mission tag added to the detail");
        var ms = new TrackStore(); ms.OwnPackage = "mine";
        ms.ApplyPackage("mine", new[] { new CotEvent { Uid = "own", Type = "b-m-p-s-m", Lat = 1, Lon = 1 } });
        ms.ApplyMission("M", new[] { new CotEvent { Uid = "own", Type = "b-m-p-s-m", Lat = 2, Lon = 2 }, new CotEvent { Uid = "g1", Type = "u-d-r", Lat = 1, Lon = 1 } });
        Check(ms.Snapshot().Find(t => t.Event.Uid == "own").Package == "mine" && ms.Snapshot().Find(t => t.Event.Uid == "g1").Package == "mission:M", "mission copy of our own marker stays ours");
        ms.ApplyMission("M", new CotEvent[0]);
        Check(ms.Snapshot().Find(t => t.Event.Uid == "g1") == null && ms.Snapshot().Find(t => t.Event.Uid == "own") != null, "removed from the mission, removed here");

        // v0.9.20: which account. In Arma, ArmaTAK's (even "none for your slot") wins; outside, the built-in one.
        var arma = new TakServerProfile { Host = "h", Username = "armatak-opfor", Role = "east" };
        var noAcct = new TakServerProfile { Role = "east" };
        var manual = new TakServerProfile { Host = "h", Username = "typed", Role = "manual" };
        var bi = new TakServerProfile { Host = "h", Username = "armatak-blufor", Role = "west", BuiltIn = true };
        var empty = new TakServerProfile();
        TakServerProfile C(bool on, TakServerProfile a, bool fresh, bool inArma, TakServerProfile m, string mode) => TakServerProfile.Choose(on, a, fresh, inArma, m, bi, mode);
        Check(C(true, null, false, false, empty, "outside") == bi, "TAK account: built-in at start, not in Arma");
        Check(C(true, arma, true, true, empty, "outside") == arma, "TAK account: ArmaTAK's slot account wins in a mission");
        Check(C(true, noAcct, true, true, empty, "outside").IsEmpty && C(true, noAcct, false, true, empty, "always").IsEmpty, "TAK account: 'no account for your slot' never falls back to BLUFOR");
        Check(C(true, null, false, true, empty, "outside").IsEmpty, "TAK account: in a mission without accounts, built-in steps aside (outside)");
        Check(C(true, null, false, true, empty, "always") == bi, "TAK account: in a mission without accounts, built-in kept (always)");
        Check(C(true, arma, false, false, empty, "outside") == bi, "TAK account: back to built-in after leaving the mission");
        Check(C(true, null, false, false, manual, "outside") == manual && C(true, arma, true, true, manual, "outside") == arma, "TAK account: typed account over built-in, Arma's over typed");
        Check(C(true, null, false, false, empty, "off").IsEmpty && C(false, arma, true, true, manual, "always").IsEmpty, "TAK account: built-in off; link off");
        var shipped = Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "src", "Resources");
        if (!File.Exists(Path.Combine(shipped, BuiltInTak.P12Name))) Console.WriteLine("SKIP: shipped built-in TAK account (public tree, no tester add-on)");
        else try
        {
            var sp = BuiltInTak.Load(File.ReadAllBytes(Path.Combine(shipped, BuiltInTak.P12Name)), File.ReadAllBytes(Path.Combine(shipped, BuiltInTak.InfoName)), File.ReadAllBytes(Path.Combine(shipped, BuiltInTak.CaName)));
            Check(sp != null && sp.Username == "armatak-blufor" && sp.Host == "tak.clearedhot.ca" && sp.StreamPort == 8089 && sp.MissionPort == 8443 && sp.Role == "west"
                && sp.Cert.HasPrivateKey && sp.Ca.Subject.Contains("CRFtakserver") && sp.Cert.NotAfter > DateTime.Now.AddDays(60),
                $"TAK account: shipped built-in account {sp?.Username}@{sp?.Host}, valid to {sp?.Cert.NotAfter:yyyy-MM-dd}, CA {sp?.Ca.GetNameInfo(X509NameType.SimpleName, false)}");
        }
        catch (Exception ex) { Check(false, "TAK account: shipped built-in account: " + ex.Message); }

        // v0.9.37: update check reads latest.json and GitHub release answers, compares versions as numbers.
        var ui = UpdateCheck.Parse("{\"version\": \"0.9.40\", \"url\": \"https://github.com/x/y/releases\", \"notes\": \"Line \\\"one\\\"\"}");
        Check(ui != null && ui.Version == "0.9.40" && ui.Url == "https://github.com/x/y/releases" && ui.Notes == "Line \"one\"", "update: latest.json read");
        var gr = UpdateCheck.Parse("{\"tag_name\":\"v1.0.0\",\"html_url\":\"https://github.com/x/y/releases/tag/v1.0.0\",\"body\":\"n\"}");
        Check(gr != null && gr.Version == "1.0.0" && gr.Url.EndsWith("v1.0.0"), "update: GitHub release answer read");
        Check(UpdateCheck.Parse("{\"version\":\"0.9.40\",\"url\":\"javascript:alert(1)\"}").Url == "" && UpdateCheck.Parse("{\"version\":\"0.9.40\",\"url\":\"http://x\"}").Url == "", "update: only https pages kept");
        Check(UpdateCheck.Parse("{\"version\":\"latest\"}") == null && UpdateCheck.Parse("") == null && UpdateCheck.Parse("<html>") == null, "update: no version, no answer");
        Check(UpdateCheck.Compare("0.9.10", "0.9.9") > 0 && UpdateCheck.Compare("0.9.36", "0.9.36") == 0 && UpdateCheck.Compare("0.9.36", "1.0") < 0 && UpdateCheck.Compare("1.0", "1.0.0") == 0, "update: versions compared as numbers");
        Check(UpdateCheck.IsNewer(ui, "0.9.37") && !UpdateCheck.IsNewer(ui, "0.9.40") && !UpdateCheck.IsNewer(null, "0.9.37"), "update: newer only when higher");
        Check(UpdateCheck.SafeSource(UpdateCheck.DefaultUrl) && UpdateCheck.SafeSource("http://127.0.0.1:5/latest.json") && !UpdateCheck.SafeSource("http://example.com/latest.json") && !UpdateCheck.SafeSource("file:///c:/x.json"), "update: check address https or this PC only");
        var repoLatest = Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "latest.json");
        var rl = File.Exists(repoLatest) ? UpdateCheck.Parse(File.ReadAllText(repoLatest)) : null;
        Check(rl != null && UpdateCheck.SafePage(rl.Url), "update: repository latest.json readable (" + rl?.Version + ")");

        try { TakStandIn.Run(Check); }
        catch (Exception ex) { Check(false, "TAK Server stand-in: " + ex); }
    }

    static int FreePort() { var l = new TcpListener(IPAddress.Loopback, 0); l.Start(); int p = ((IPEndPoint)l.LocalEndpoint).Port; l.Stop(); return p; }
    static void Send(UdpClient c, int port, string s) { var b = Encoding.UTF8.GetBytes(s); c.Send(b, b.Length, "127.0.0.1", port); }
}
