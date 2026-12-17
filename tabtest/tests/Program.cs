using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using ArmaTakMap;   // TABTAK's own parser, NMEA reader, UDP feed and track store
using TabTest;
using GeoMath = TabTest.GeoMath;

/// <summary>
/// TABTEST's checks. Every message TABTEST makes goes through TABTAK's own CotParser / NmeaState / TrackStore
/// (compiled from TABTAK's released source, unchanged), so a pass means TABTAK reads it the way we intend.
/// </summary>
static class T
{
    static int fails, passes;
    static readonly List<string> Lines = new List<string>();
    static void Check(bool ok, string what)
    {
        if (ok) passes++; else fails++;
        string l = (ok ? "PASS  " : "FAIL  ") + what;
        Lines.Add(l); Console.WriteLine(l);
    }
    static bool Near(double a, double b, double tol) => Math.Abs(a - b) <= tol;

    class Capture : ISink
    {
        public readonly List<(string port, string payload, string what)> Sent = new List<(string, string, string)>();
        public void Send(string port, string payload, string what) => Sent.Add((port, payload, what));
    }

    /// <summary>Plays a scenario by hand in 0.25 s steps, feeding every message into a TABTAK TrackStore.</summary>
    class Sim
    {
        public readonly Capture Sink = new Capture();
        public readonly Player P;
        public readonly TrackStore Store = new TrackStore();
        public readonly NmeaState Nmea = new NmeaState();
        public int Unparsed, Parsed;
        public List<string> UnparsedSamples = new List<string>();
        public double T;
        int _seen;
        public Sim(Scenario sc, bool nmea = false)
        {
            P = new Player(sc, Sink) { SelfAsNmea = nmea };
            P.BeginLoop();
        }
        double _loopStart, _nextUnits;
        /// <summary>Runs to global time 'until' (seconds since the start, across loops).</summary>
        public void RunTo(double until, double rate = 1)
        {
            for (; T <= until + 1e-9; T += 0.25)
            {
                double t = T - _loopStart;
                if (t >= P.Sc.Length - 1e-9) { P.EndLoop(); Feed(); P.BeginLoop(); _loopStart = T; t = 0; _nextUnits = T; }
                P.RunActions(t);
                if (T >= _nextUnits - 1e-9) { P.SendUnits(t); _nextUnits += 1 / rate; }
                P.Refresh(t);
                Feed();
            }
        }
        public void Feed()
        {
            for (; _seen < Sink.Sent.Count; _seen++)
            {
                var (port, payload, what) = Sink.Sent[_seen];
                var role = port == "gnss" ? FeedRole.Self : FeedRole.Team;
                if (payload.StartsWith("$"))
                {
                    var ev = Nmea.Feed(payload);
                    if (ev == null) { Unparsed++; UnparsedSamples.Add(payload); } else { Parsed++; Store.Apply(ev, role); }
                    continue;
                }
                var evs = CotParser.Parse(payload);
                if (evs.Count != 1) { Unparsed++; UnparsedSamples.Add(payload); continue; }
                Parsed++;
                Store.Apply(evs[0], role);
            }
        }
        public Track Get(string uid) => Store.Snapshot().FirstOrDefault(t => t.Event.Uid == uid);
        public bool Has(string uid) => Get(uid) != null;
    }

    static Scenario BuiltIn(string start)
    {
        var e = Library.BuiltIns().First(x => x.Title.StartsWith(start));
        return e.Load();
    }

    static int Main(string[] args)
    {
        // ---------- every built-in scenario parses cleanly ----------
        var all = Library.BuiltIns();
        Check(all.Count == 5, $"5 built-in scenarios ({string.Join(", ", all.Select(a => a.Title))})");
        foreach (var e in all)
        {
            var sc = e.Load();
            Check(sc.Ok && sc.Warnings.Count == 0, $"built-in \"{e.Title}\" has no errors or warnings {string.Join("; ", sc.Errors.Concat(sc.Warnings))}");
            Check(Near(sc.Origin.Lat, 32.4917, 1e-6) && Near(sc.Origin.Lon, 36.7111, 1e-6), $"\"{e.Title}\" is centred on Salkhad");
        }

        // ---------- every message of every built-in, two loops, is read by TABTAK's parser ----------
        foreach (var e in all)
        {
            var sc = e.Load();
            foreach (bool nmea in new[] { false, true })
            {
                var sim = new Sim(sc, nmea);
                sim.RunTo(sc.Length * 2 - 0.5, sc.Rate);
                Check(sim.Unparsed == 0 && sim.Parsed > 0, $"\"{e.Title}\"{(nmea ? " (own position as NMEA)" : "")}: all {sim.Parsed} messages read by TABTAK's parser" +
                    (sim.Unparsed > 0 ? " FIRST BAD: " + sim.UnparsedSamples[0] : ""));
            }
        }

        // ---------- Salkhad patrol: the timeline happens in TABTAK's track store ----------
        {
            var sim = new Sim(BuiltIn("Salkhad patrol"));
            sim.RunTo(5);
            Check(sim.Store.SelfUid == "TABTEST-ME", "patrol: own position arrives on the GNSS port and becomes TABTAK's self");
            Check(new[] { "TABTEST-A12", "TABTEST-A13", "TABTEST-A14", "TABTEST-A15", "TABTEST-V1", "TABTEST-H1", "TABTEST-UAV1" }.All(sim.Has), "patrol: team, vehicle, helicopter and UAV on the map");
            var ao = sim.Get("TABTEST-AO").Event;
            Check(ao.Type == "u-d-r" && ao.Points.Count == 4 && ao.Closed && ao.IsDrawing && ao.StrokeArgb == unchecked((int)0xFF00FF00), "patrol: AO rectangle u-d-r, 4 corners, green");
            var pl = sim.Get("TABTEST-PL1").Event;
            Check(pl.Type == "u-d-f" && pl.Points.Count == 3 && !pl.Closed && pl.IsDrawing, "patrol: phase line u-d-f, 3 points, open");
            var obj = sim.Get("TABTEST-OBJ").Event;
            Check(obj.Type == "u-d-c-e" && obj.HasEllipse && Near(obj.EllipseMajor, 350, 1e-6) && Near(obj.EllipseMinor, 220, 1e-6) && Near(obj.EllipseAngle, 60, 1e-6)
                && obj.FillArgb == 0x40FF0000 && obj.StrokeArgb == unchecked((int)0xFFFF0000), "patrol: OBJ ellipse 350x220 at 60 deg, red with 25% fill");
            var rv = sim.Get("TABTEST-RV").Event;
            Check(rv.Type == "b-m-p-s-m" && rv.Callsign == "RV Bronze" && rv.StrokeArgb == unchecked((int)0xFFFFFF00), "patrol: RV spot marker, yellow");
            var a14 = sim.Get("TABTEST-A14").Event;
            Check(a14.GroupName == "Cyan" && a14.GroupRole == "Team Lead" && a14.Callsign == "Alpha 1-4" && Near(a14.Speed, 1.6, 1e-6), "patrol: team lead's group, role, callsign, speed");
            Check(!sim.Has("TABTEST-EN1"), "patrol: enemy MG not there before 20 s");
            sim.RunTo(30);
            var en1 = sim.Get("TABTEST-EN1").Event;
            Check(en1 != null && en1.Type == "a-h-G" && en1.Affiliation == 'h' && en1.Remarks == "2x PKM, dug in", "patrol: enemy MG appears at 20 s as a hostile with remarks");
            Check(sim.Store.Chat.Messages(CotWriter.AllChatRooms).Any(m => m.Text.Contains("Contact, enemy MG")), "patrol: chat line reaches TABTAK's chat log");
            sim.RunTo(45);
            var en2a = sim.Get("TABTEST-EN2").Event;
            sim.RunTo(65);
            var en2b = sim.Get("TABTEST-EN2").Event;
            Check(en2a != null && en2b != null && Math.Abs(en2a.Lon - en2b.Lon) > 0.001, "patrol: enemy BMP moves at 60 s");
            sim.RunTo(101);
            Check(!sim.Has("TABTEST-EN2"), "patrol: enemy BMP deleted at 100 s (t-x-d-d)");
            var sbf = sim.Get("TABTEST-SBF").Event;
            Check(sbf.Type == "u-d-f" && sbf.Closed && sbf.Points.Count == 5, "patrol: SBF polygon closed (u-d-f, first point repeated)");
            sim.RunTo(179.75);
            Check(!sim.Has("TABTEST-EN1") && sim.Has("TABTEST-CAS"), "patrol: MG deleted at 150 s, CASEVAC LZ there");
            sim.RunTo(180.5);
            Check(sim.P.Loop == 2 && new[] { "TABTEST-AO", "TABTEST-PL1", "TABTEST-OBJ", "TABTEST-RV", "TABTEST-SBF", "TABTEST-CAS" }.All(u => !sim.Has(u)),
                "patrol: loop end deletes every marker and drawing");
            sim.RunTo(184);
            Check(sim.P.Loop == 2 && sim.Has("TABTEST-AO") && sim.Has("TABTEST-RV"), "patrol: loop 2 draws them again");
            var h1 = sim.Get("TABTEST-H1").Event;
            var centre = GeoMath.Offset(sim.P.Sc.Origin, 300, 200);
            Check(Near(GeoMath.Distance(centre, new LatLon(h1.Lat, h1.Lon)), 1800, 5), "patrol: helicopter orbits at 1800 m");
            Check(Near(h1.Hae, 1500, 1e-6), "patrol: helicopter height 1500 m");
        }

        // ---------- Markers and drawings: everything appears, then everything is deleted ----------
        {
            var sim = new Sim(BuiltIn("Markers and drawings"));
            sim.RunTo(20);
            var ids = new[] { "M1", "M2", "M3", "M4", "M5", "M6", "M7", "E1", "E2", "R1", "L1", "P1" }.Select(x => "TABTEST-" + x).ToArray();
            Check(ids.All(sim.Has), "markers: all 12 markers and drawings on the map at 20 s");
            Check(sim.Get("TABTEST-M3").Event.Affiliation == 'h' && sim.Get("TABTEST-M4").Event.Affiliation == 'n' && sim.Get("TABTEST-M5").Event.Affiliation == 'u', "markers: hostile, neutral and unknown affiliations");
            var e2 = sim.Get("TABTEST-E2").Event;
            Check(e2.HasEllipse && Near(e2.EllipseMajor, 150, 1e-6) && Near(e2.EllipseMinor, 150, 1e-6), "markers: circle radius=150 becomes a 150x150 ellipse");
            var r1 = sim.Get("TABTEST-R1").Event;
            Check(r1.Points.Count == 4 && r1.Closed, "markers: 2-corner rect expands to 4 corners");
            double lat0 = sim.Get("TABTEST-M1").Event.Lat;
            sim.RunTo(31);
            Check(sim.Get("TABTEST-M1").Event.Lat < lat0 - 0.001, "markers: move shifts M1 south");
            sim.RunTo(94);
            Check(ids.All(u => !sim.Has(u)), "markers: all 12 deleted one by one by 93 s");
            Check(sim.Store.Snapshot().Count == 1 && sim.Store.SelfUid == "TABTEST-ME", "markers: only own position left");
        }

        // ---------- Air ops: from/until windows and speeds ----------
        {
            var sim = new Sim(BuiltIn("Air ops"));
            sim.RunTo(30, 2);
            Check(!sim.Has("TABTEST-HX"), "air: enemy helicopter not there before 60 s");
            sim.RunTo(70, 2);
            var hx = sim.Get("TABTEST-HX").Event;
            Check(hx != null && hx.Affiliation == 'h' && hx.Type == "a-h-A-M-H", "air: enemy helicopter appears at 60 s");
            var j1 = sim.Get("TABTEST-J1").Event;
            Check(Near(j1.Speed, 180, 1e-6) && Near(GeoMath.Distance(sim.P.Sc.Origin, new LatLon(j1.Lat, j1.Lon)), 6000, 10), "air: jet orbits at 6 km, 180 m/s");
        }

        // ---------- Air ops: laser spots (SPIs) shaped exactly like ArmaTAK's ----------
        {
            var sim = new Sim(BuiltIn("Air ops"));
            List<(string port, string payload, string what)> Spis(string owner) => sim.Sink.Sent.Where(x => x.what == "SPI " + owner).ToList();
            sim.RunTo(19.75, 2);
            Check(!sim.Store.Snapshot().Any(t => t.Event.Type == "b-m-p-s-p-i"), "SPI: none before the first laser (20 s)");
            sim.RunTo(30, 2);
            var spi = sim.Get("TABTEST-J1.SPI1");
            var aaa = sim.Get("TABTEST-AAA").Event;
            Check(spi != null && spi.Event.Type == "b-m-p-s-p-i" && spi.Event.Callsign == "Viper 1 (A-164).DP1", "SPI: Viper 1 laser arrives as b-m-p-s-p-i, uid TABTEST-J1.SPI1, callsign \"Viper 1 (A-164).DP1\"");
            Check(spi != null && Near(spi.Event.Lat, aaa.Lat, 1e-6) && Near(spi.Event.Lon, aaa.Lon, 1e-6), "SPI: on the ZU-23 it lases");
            Check(spi != null && Near((spi.ExpiresUtc - spi.ReceivedUtc).TotalSeconds, 7, 0.2), "SPI: 7 s stale, like ArmaTAK");
            string x = Spis("Viper 1 (A-164)").Last().payload;
            // Element order and attributes of ArmaTAK's CursorOverTime::convert_to_xml for a DigitalPointerPayload.
            var shape = new System.Text.RegularExpressions.Regex(
                "^<\\?xml version=\"1.0\" encoding=\"UTF-8\" \\?><event type=\"b-m-p-s-p-i\" version=\"2.0\" how=\"m-g\" uid=\"TABTEST-J1.SPI1\" time=\"[^\"]+\" start=\"[^\"]+\" stale=\"[^\"]+\">" +
                "<point ce=\"9999999\" le=\"9999999\" hae=\"[-0-9.]+\" lat=\"[-0-9.]+\" lon=\"[-0-9.]+\" />" +
                "<detail><takv device=\"Samsung S24\" os=\"Arma 3\" platform=\"ARMATAK\" version=\"0.9.0.0\" /><precisionlocation altsrc=\"DTED0\" />" +
                "<link uid=\"TABTEST-J1\" type=\"a-f-G-U-C\" relation=\"p-p\" /><hideLabel /><contact callsign=\"Viper 1 \\(A-164\\).DP1\" /><uid Droid=\"Viper 1 \\(A-164\\).DP1\"/></detail></event>$");
            Check(shape.IsMatch(x), "SPI: same elements, attributes and order as ArmaTAK's digital pointer CoT, linked p-p to the aircraft: " + x);
            int n45 = Spis("Viper 1 (A-164)").Count;
            Check(n45 >= 19 && n45 <= 22, $"SPI: re-sent with every update while lasing ({n45} in the first 10 s at 2/s)");
            sim.RunTo(45, 2);
            int atOff = Spis("Viper 1 (A-164)").Count;
            sim.RunTo(69.75, 2);
            Check(Spis("Viper 1 (A-164)").Count == atOff && !sim.Sink.Sent.Any(s2 => s2.payload.Contains("t-x-d-d") && s2.payload.Contains(".SPI1")),
                "SPI: laser off at 45 s stops it and sends no delete (it goes stale, as in ArmaTAK)");
            int afterOff = Spis("Viper 1 (A-164)").Count;
            var gw = sim.Get("TABTEST-UAV2.SPI1").Event;
            var want = GeoMath.Offset(sim.P.Sc.Origin, 2600, -1400);
            Check(gw.Callsign == "Greyhawk 1.DP1" && Near(gw.Lat, want.Lat, 1e-6) && Near(gw.Lon, want.Lon, 1e-6), "SPI: Greyhawk 1 lases a fixed point");
            sim.RunTo(75, 2);
            double lon1 = sim.Get("TABTEST-J1.SPI1").Event.Lon;
            var hx1 = sim.Get("TABTEST-HX").Event;
            sim.RunTo(85, 2);
            var spi2 = sim.Get("TABTEST-J1.SPI1").Event;
            var hx2 = sim.Get("TABTEST-HX").Event;
            Check(Spis("Viper 1 (A-164)").Count > afterOff && Near(spi2.Lat, hx2.Lat, 1e-6) && Near(spi2.Lon, hx2.Lon, 1e-6) && Math.Abs(spi2.Lon - lon1) > 0.001 && Near(spi2.Hae, 1400, 0.01),
                "SPI: Viper 1 laser follows the moving enemy helicopter (moving SPI at its height)");
            sim.RunTo(100, 2);
            var t72 = sim.Get("TABTEST-T72").Event; var gw2 = sim.Get("TABTEST-UAV2.SPI1").Event;
            Check(Near(gw2.Lat, t72.Lat, 1e-6) && Near(gw2.Lon, t72.Lon, 1e-6), "SPI: Greyhawk 1 switches to the T-72 (same SPI uid moves)");
            sim.RunTo(239.75, 2);
            Check(sim.Sink.Sent.Where(s2 => s2.what.StartsWith("SPI ")).All(s2 => CotParser.Parse(s2.payload).Count == 1), "SPI: every SPI read by TABTAK's parser");
            int total = sim.Sink.Sent.Count(s2 => s2.what == "SPI Viper 1 (A-164)");
            Check(total == (45 - 20) * 2 + (130 - 70) * 2,
                "SPI: Viper 1 lases 20-45 s and 70-130 s only (" + sim.Sink.Sent.Count(s2 => s2.what == "SPI Viper 1 (A-164)") + " SPIs)");
            var bad = Scenario.Parse("unit J \"J\" a-f-A-M-F speed=100 radius=1000 @0,0\nat 1 laser NOPE @0,0\nat 2 laser J NOTHING\nat 3 laser J off");
            Check(bad.Errors.Count == 2 && bad.Errors[0].StartsWith("line 2:") && bad.Errors[1].StartsWith("line 3:"), "SPI: laser from an unknown unit or at an unknown target is an error (" + string.Join(" | ", bad.Errors) + ")");
        }

        // ---------- Stale and dropouts: own position gap ----------
        {
            var sc = BuiltIn("Stale and dropouts");
            var sim = new Sim(sc);
            sim.RunTo(39);
            int before = sim.Sink.Sent.Count(s => s.port == "gnss");
            sim.RunTo(69);
            int during = sim.Sink.Sent.Count(s => s.port == "gnss");
            sim.RunTo(75);
            int after = sim.Sink.Sent.Count(s => s.port == "gnss");
            Check(before >= 39 && during == before && after > during, $"stale: own position stops at 40 s and returns at 70 s ({before}/{during}/{after})");
            var shortM = sim.Get("TABTEST-SHORT");
            Check(shortM != null && shortM.ExpiresUtc == DateTime.MaxValue, "stale: a marker with a 45 s stale stays on the map (TABTAK 0.9.23+: marks never go stale)");
            var q1 = sim.Get("TABTEST-Q1");
            Check(q1 != null && Near((q1.ExpiresUtc - q1.ReceivedUtc).TotalSeconds, 90, 0.5), "stale: Quiet 1 has the scenario's 90 s stale");
            Check(sim.Sink.Sent.Count(s => s.what.StartsWith("unit Quiet")) == 20, "stale: Quiet 1 sends only for its first 20 s");
        }

        // ---------- routes ----------
        {
            var sc = Scenario.Parse("origin 32.4917 36.7111\nlength 100\nunit U1 \"U\" a-f-G-U-C-I speed=10 @0,0 @100,0\nunit U2 \"U2\" a-f-G-U-C-I speed=10 mode=loop @0,0 @100,0\nunit U3 \"U3\" a-f-G-U-C-I speed=10 mode=once @0,0 @100,0");
            var p = new Player(sc, new Capture());
            void At(string uid, double t, double wantE, double wantCourse, string what)
            {
                p.UnitState(sc.Units.First(u => u.Uid == uid), t, out var pos, out double c, out double s);
                GeoMath.ToMetres(sc.Origin, pos, out double e, out double n);
                Check(Near(e, wantE, 0.5) && Near(n, 0, 0.5) && Near(c, wantCourse, 0.5), $"route: {what} (east {e:0.0} m, course {c:0})");
            }
            At("U1", 5, 50, 90, "pingpong halfway out after 5 s");
            At("U1", 15, 50, 270, "pingpong halfway back after 15 s");
            At("U2", 15, 50, 90, "loop restarts at the start");
            At("U3", 15, 100, 90, "once stops at the end");
        }

        // ---------- script errors give line numbers ----------
        {
            var bad = Scenario.Parse("name Bad\nlength 60\nunit A \"x\" notatype @0,0\nat 5 marker M1 \"m\" b-m-p-s-m\nat 10 move NOPE @1,1\nat 3 blah\nfoo bar\nunit B \"b\" a-f-G speed=x @0,0");
            Check(!bad.Ok && bad.Errors.Count == 6, "errors: 6 problems found: " + string.Join(" | ", bad.Errors));
            Check(bad.Errors.Any(x => x.StartsWith("line 3:")) && bad.Errors.Any(x => x.StartsWith("line 4:")) && bad.Errors.Any(x => x.StartsWith("line 5:"))
                && bad.Errors.Any(x => x.StartsWith("line 6:")) && bad.Errors.Any(x => x.StartsWith("line 7:")) && bad.Errors.Any(x => x.StartsWith("line 8:")), "errors: each names its line");
            var warn = Scenario.Parse("length 60\nunit A \"a\" a-f-G speed=0 @0,0 @10,10\nat 70 log late");
            Check(warn.Ok && warn.Warnings.Count == 2, "warnings: route without speed, step after loop end");
            var abs = Scenario.Parse("origin 10.5,20.25\nunit A \"a\" a-f-G 10.6,20.3");
            Check(abs.Ok && Near(abs.Origin.Lon, 20.25, 1e-9) && !abs.Units[0].Points[0].Relative, "positions: lat,lon absolute and origin lat,lon form");
            var col = Scenario.Parse("at 1 marker M \"Label # not a comment\" b-m-p-s-m @0,0 color=#80112233 # comment");
            Check(col.Ok && col.Actions[0].Label == "Label # not a comment" && col.Actions[0].Color == unchecked((int)0x80112233), "parsing: # inside quotes and colours with alpha");
        }

        // ---------- the example in the README is a valid script ----------
        {
            string readme = System.IO.File.ReadAllText(System.IO.Path.Combine(AppContext.BaseDirectory, "../../../../README.md"));
            int a = readme.IndexOf("```\nname"), b = readme.IndexOf("```", a + 4);
            var ex = Scenario.Parse(readme.Substring(a + 4, b - a - 4));
            Check(a > 0 && ex.Ok && ex.Warnings.Count == 0 && ex.Units.Count == 4 && ex.Actions.Count == 13, $"README example script is valid ({string.Join("; ", ex.Errors.Concat(ex.Warnings))})");
            var sim = new Sim(ex);
            sim.RunTo(35);
            Check(sim.Unparsed == 0 && sim.Has("X1") && sim.Has("SBF") && sim.Has("V1"), "README example plays and TABTAK reads it");
        }

        // ---------- raw XML with placeholders ----------
        {
            var sc = Scenario.Parse("origin 32.4917 36.7111\nat 1 raw port=4242 <event version=\"2.0\" uid=\"RAW1\" type=\"a-n-G\" how=\"h-e\" time=\"{now}\" start=\"{now}\" stale=\"{stale+120}\"><point {@100,200} hae=\"0\" ce=\"9999999\" le=\"9999999\"/><detail><contact callsign=\"Raw #1\"/></detail></event>");
            var sim = new Sim(sc);
            sim.RunTo(2);
            var r = sim.Get("RAW1");
            Check(sc.Ok && r != null && r.Event.Callsign == "Raw #1" && r.ExpiresUtc == DateTime.MaxValue && sim.Sink.Sent[0].port == "4242", "raw: XML line with {now} {stale+120} {@e,n} placeholders and port= (a mark: never stale in TABTAK)");
            GeoMath.ToMetres(sc.Origin, new LatLon(r.Event.Lat, r.Event.Lon), out double e, out double n);
            Check(Near(e, 100, 0.5) && Near(n, 200, 0.5), "raw: {@100,200} places it 100 m east, 200 m north");
        }

        // ---------- NMEA own position ----------
        {
            var p = new LatLon(32.4917, 36.7111);
            var ev = new NmeaState().Feed(CotBuild.Nmea(p, 1300, 87, 2, DateTime.UtcNow));
            Check(ev != null && Near(ev.Lat, p.Lat, 1e-6) && Near(ev.Lon, p.Lon, 1e-6) && Near(ev.Hae, 1300, 0.1) && Near(ev.Course, 87, 0.1) && Near(ev.Speed, 2, 0.01), "NMEA: TABTAK reads RMC+GGA position, height, course, speed");
            var s = new LatLon(-33.5, -70.25);
            var ev2 = new NmeaState().Feed(CotBuild.Nmea(s, 10, 0, 0, DateTime.UtcNow));
            Check(ev2 != null && Near(ev2.Lat, -33.5, 1e-6) && Near(ev2.Lon, -70.25, 1e-6), "NMEA: south/west hemispheres");
        }

        // ---------- delete everything ----------
        {
            var sim = new Sim(BuiltIn("Salkhad patrol"));
            sim.RunTo(50);
            int n = sim.P.DeleteEverything();
            sim.Feed();
            Check(n == 14 && sim.Store.Snapshot().Count == 0, $"delete all: {n} deletes clear TABTAK's map completely (left: {string.Join(",", sim.Store.Snapshot().Select(t => t.Event.Uid))})");
        }

        // ---------- real UDP into TABTAK's own listener ----------
        {
            int self = FreePort(), team = FreePort();
            var store = new TrackStore();
            using (var f1 = new UdpFeed(self, FeedRole.Self, store))
            using (var f2 = new UdpFeed(team, FeedRole.Team, store))
            {
                f1.Start(); f2.Start();
                using (var sink = new UdpSink("127.0.0.1", self, team))
                {
                    var r = new Runner(BuiltIn("Salkhad patrol"), sink, new RunOptions { Loops = 1, Speed = 30, Rate = 10 });
                    var logs = new List<string>(); r.Log = s => { lock (logs) logs.Add(s); };
                    r.Start();
                    for (int i = 0; i < 100 && r.Running; i++) Thread.Sleep(100);
                    Thread.Sleep(300);
                    Check(!r.Running && logs.Any(l => l.Contains("Done: 1 loop")), "UDP: 1 loop at x30 speed finishes on its own (" + logs.LastOrDefault() + ")");
                    Check(f1.Packets > 0 && f2.Packets > 20 && f1.Rejected == 0 && f2.Rejected == 0, $"UDP: TABTAK's listeners got {f1.Packets} own-position and {f2.Packets} team packets, none rejected");
                    Check(store.SelfUid == "TABTEST-ME", "UDP: TABTAK's self is TABTEST-ME");
                    var snap = store.Snapshot();
                    Check(snap.Any(t => t.Event.Uid == "TABTEST-A12") && !snap.Any(t => t.Event.Type.StartsWith("u-d-") || t.Event.Type == "b-m-p-s-m"), "UDP: team on the map, markers and drawings cleared at loop end");
                    Check(sink.Errors == 0, "UDP: no send errors");
                }
            }
        }

        // ---------- stress over real UDP ----------
        {
            int self = FreePort(), team = FreePort();
            var store = new TrackStore();
            using (var f1 = new UdpFeed(self, FeedRole.Self, store))
            using (var f2 = new UdpFeed(team, FeedRole.Team, store))
            {
                f1.Start(); f2.Start();
                using (var sink = new UdpSink("127.0.0.1", self, team))
                {
                    var r = new Runner(BuiltIn("Basic"), sink, new RunOptions { Loops = 0, Speed = 1, Rate = 1, StressUnits = 500, StressRate = 4 });
                    r.Start();
                    Thread.Sleep(2500);
                    int midCount = store.Snapshot().Count(t => t.Event.Uid.StartsWith("TABTEST-STRESS-"));
                    long sent = r.StressSent;
                    r.Stop();
                    Thread.Sleep(500);
                    Check(sent >= 3000, $"stress: 500 units x 4/s sent {sent} messages in 2.5 s (want ~5000)");
                    Check(midCount == 500, $"stress: TABTAK's store held all 500 stress units ({midCount}), packets rejected {f2.Rejected}");
                    Check(store.Snapshot().Count(t => t.Event.Uid.StartsWith("TABTEST-STRESS-")) == 0, "stress: Stop deletes the stress units");
                }
            }
        }

        // ---------- listening for what TABTAK sends back ----------
        {
            int port = FreePort();
            using (var l = new ReturnListener())
            {
                var got = new List<string>();
                l.OnMessage = (s, raw) => { lock (got) got.Add(s); };
                l.Start(port);
                var mk = new CotEvent { Uid = "mk1", Type = "b-m-p-s-m", Lat = 32.5, Lon = 36.72, Callsign = "Drop <1>", StrokeArgb = -65536 };
                CotWriter.Send("127.0.0.1", port, CotWriter.Marker(mk));
                CotWriter.Send("127.0.0.1", port, CotWriter.Delete("mk1", "b-m-p-s-m"));
                CotWriter.Send("127.0.0.1", port, CotWriter.GeoChat("ME", "Alpha 1-1", CotWriter.AllChatRooms, CotWriter.AllChatRooms, "hello & bye", 32.5, 36.7, out _));
                for (int i = 0; i < 30 && got.Count < 3; i++) Thread.Sleep(50);
                Check(l.Error == null && got.Count == 3, $"listen: got TABTAK's marker, delete and chat ({string.Join(" | ", got)})");
                Check(got.Count == 3 && got[0].StartsWith("b-m-p-s-m \"Drop <1>\"") && got[1] == "delete mk1" && got[2] == "chat from Alpha 1-1 to All Chat Rooms: hello & bye", "listen: summaries read right");
            }
            using (var busy = new UdpClient(new IPEndPoint(IPAddress.Any, port)))
            using (var l2 = new ReturnListener())
            {
                l2.Start(port);
                Check(l2.Error != null && l2.Error.Contains("in use"), "listen: a busy port is reported, not a crash (" + l2.Error + ")");
            }
        }

        Console.WriteLine($"{passes} passed, {fails} failed");
        if (args.Length > 0) System.IO.File.WriteAllLines(args[0], Lines);
        return fails == 0 ? 0 : 1;
    }

    static int FreePort()
    {
        var u = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        int p = ((IPEndPoint)u.Client.LocalEndPoint).Port;
        u.Close();
        return p;
    }
}
