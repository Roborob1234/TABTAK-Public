using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace TabTest
{
    public struct LatLon
    {
        public double Lat, Lon;
        public LatLon(double lat, double lon) { Lat = lat; Lon = lon; }
        public override string ToString() => Lat.ToString("0.000000", CultureInfo.InvariantCulture) + "," + Lon.ToString("0.000000", CultureInfo.InvariantCulture);
    }

    public static class GeoMath
    {
        const double MetresPerDegLat = 111320.0;
        public static LatLon Offset(LatLon o, double east, double north)
            => new LatLon(o.Lat + north / MetresPerDegLat, o.Lon + east / (MetresPerDegLat * Math.Cos(o.Lat * Math.PI / 180)));

        public static void ToMetres(LatLon o, LatLon p, out double east, out double north)
        {
            north = (p.Lat - o.Lat) * MetresPerDegLat;
            east = (p.Lon - o.Lon) * MetresPerDegLat * Math.Cos(o.Lat * Math.PI / 180);
        }

        public static double Distance(LatLon a, LatLon b) { ToMetres(a, b, out double e, out double n); return Math.Sqrt(e * e + n * n); }

        /// <summary>Bearing a→b in degrees true, 0..360.</summary>
        public static double Bearing(LatLon a, LatLon b)
        {
            ToMetres(a, b, out double e, out double n);
            double d = Math.Atan2(e, n) * 180 / Math.PI;
            return (d + 360) % 360;
        }
    }

    /// <summary>A position written in a scenario: "lat,lon" or "@east,north" (metres from the origin).</summary>
    public struct PosSpec
    {
        public bool Relative;
        public double A, B;
        public LatLon Resolve(LatLon origin) => Relative ? GeoMath.Offset(origin, A, B) : new LatLon(A, B);
    }

    public enum RouteMode { PingPong, Loop, Once }

    /// <summary>A moving (or still) contact sent every update: own position or a team member, vehicle, aircraft.</summary>
    public class UnitDef
    {
        public int Line;
        public bool IsSelf;
        public string Uid, Callsign, Type;
        public string Group = "Cyan", Role = "Team Member";
        public double Speed;            // m/s
        public double Radius;           // >0 = orbit around Points[0]
        public double Hae = double.NaN;
        public double Stale = double.NaN;
        public RouteMode Mode = RouteMode.PingPong;
        public string Port;             // null = default (gnss for self, cot for units)
        public List<PosSpec> Points = new List<PosSpec>();
        public List<(double from, double to)> Active = new List<(double, double)>();
        public string Remarks;

        public bool IsActive(double t) => Active.Count == 0 || Active.Any(a => t >= a.from && t < a.to);
        /// <summary>When the unit first starts moving (start of its first active window).</summary>
        public double StartTime => Active.Count == 0 ? 0 : Active.Min(a => a.from);
    }

    public enum ActionKind { Marker, Move, Delete, Ellipse, Rect, Line, Polygon, Chat, Raw, Log, Laser }

    /// <summary>A timed step: "at &lt;seconds&gt; &lt;verb&gt; ...".</summary>
    public class ActionDef
    {
        public int Line;
        public double At;
        public ActionKind Kind;
        public string Uid, Label, Type, Text, Room, Port;
        public List<PosSpec> Points = new List<PosSpec>();
        public int? Color, Fill;
        public double Major, Minor, Angle;
        public double Stale = double.NaN;
        public string Remarks;
    }

    public class Scenario
    {
        public string Name = "Untitled";
        public string Description = "";
        public string Source = "";          // file path or "built-in: …"
        public LatLon Origin = new LatLon(32.4917, 36.7111);   // Salkhad town centre
        public double Length = 120;
        public double UnitStale = 30;
        public double MarkerStale = 600;
        public double Refresh = 15;
        public bool ClearAtLoopEnd = true;
        public double Rate = 1;
        public double DefaultHae = 1300;
        public List<UnitDef> Units = new List<UnitDef>();
        public List<ActionDef> Actions = new List<ActionDef>();
        public List<string> Errors = new List<string>();
        public List<string> Warnings = new List<string>();

        public bool Ok => Errors.Count == 0;

        static readonly Dictionary<string, uint> NamedColours = new Dictionary<string, uint>(StringComparer.OrdinalIgnoreCase)
        {
            ["red"] = 0xFFFF0000, ["green"] = 0xFF00FF00, ["blue"] = 0xFF0000FF, ["yellow"] = 0xFFFFFF00,
            ["cyan"] = 0xFF00FFFF, ["magenta"] = 0xFFFF00FF, ["white"] = 0xFFFFFFFF, ["black"] = 0xFF000000,
            ["orange"] = 0xFFFF7F00, ["purple"] = 0xFF800080, ["brown"] = 0xFF8B4513, ["grey"] = 0xFF808080, ["gray"] = 0xFF808080,
        };

        public static bool TryColour(string s, out int argb)
        {
            argb = 0;
            if (string.IsNullOrEmpty(s)) return false;
            if (NamedColours.TryGetValue(s, out uint u)) { argb = unchecked((int)u); return true; }
            string h = s.TrimStart('#');
            if ((h.Length == 6 || h.Length == 8) && uint.TryParse(h, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out u))
            {
                if (h.Length == 6) u |= 0xFF000000;
                argb = unchecked((int)u); return true;
            }
            if (int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out argb)) return true;
            return false;
        }

        static readonly Regex PosRx = new Regex(@"^(@)?(-?\d+(?:\.\d+)?),(-?\d+(?:\.\d+)?)$", RegexOptions.Compiled);

        public static bool TryPos(string s, out PosSpec p)
        {
            p = default;
            var m = PosRx.Match(s);
            if (!m.Success) return false;
            p.Relative = m.Groups[1].Success;
            p.A = double.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture);
            p.B = double.Parse(m.Groups[3].Value, CultureInfo.InvariantCulture);
            if (!p.Relative && (Math.Abs(p.A) > 90 || Math.Abs(p.B) > 180)) return false;
            return true;
        }

        /// <summary>Splits a line on spaces, keeping "quoted text" together. key="a b" stays one token.</summary>
        public static List<string> Tokenize(string line)
        {
            var list = new List<string>();
            var sb = new StringBuilder();
            bool inQ = false, any = false;
            foreach (char c in line)
            {
                if (c == '"') { inQ = !inQ; any = true; continue; }
                if (!inQ && char.IsWhiteSpace(c))
                {
                    if (any || sb.Length > 0) { list.Add(sb.ToString()); sb.Clear(); any = false; }
                    continue;
                }
                sb.Append(c);
            }
            if (any || sb.Length > 0) list.Add(sb.ToString());
            return list;
        }

        static string StripComment(string line)
        {
            bool inQ = false;
            for (int i = 0; i < line.Length; i++)
            {
                if (line[i] == '"') inQ = !inQ;
                else if (line[i] == '#' && !inQ && (i == 0 || char.IsWhiteSpace(line[i - 1]))) return line.Substring(0, i);
            }
            return line;
        }

        static bool D(string s, out double v) => double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out v);

        public static Scenario Parse(string text, string source = "")
        {
            var sc = new Scenario { Source = source };
            var lines = text.Replace("\r\n", "\n").Split('\n');
            var desc = new List<string>();
            for (int i = 0; i < lines.Length; i++)
            {
                int ln = i + 1;
                string raw = lines[i];
                string trimmed = raw.Trim();
                if (trimmed.StartsWith("##")) { desc.Add(trimmed.Substring(2).Trim()); continue; }
                // "raw" keeps the rest of the line verbatim (XML may contain '#').
                var rawM = Regex.Match(trimmed, @"^at\s+(\S+)\s+raw\s+(?:port=(\S+)\s+)?(<.*)$", RegexOptions.IgnoreCase);
                if (rawM.Success)
                {
                    if (!D(rawM.Groups[1].Value, out double at)) { sc.Errors.Add($"line {ln}: bad time '{rawM.Groups[1].Value}'"); continue; }
                    sc.Actions.Add(new ActionDef { Line = ln, At = at, Kind = ActionKind.Raw, Text = rawM.Groups[3].Value, Port = rawM.Groups[2].Success ? rawM.Groups[2].Value : null });
                    continue;
                }
                var tok = Tokenize(StripComment(raw));
                if (tok.Count == 0) continue;
                try { sc.ParseLine(tok, ln); }
                catch (FormatException ex) { sc.Errors.Add($"line {ln}: {ex.Message}"); }
            }
            sc.Description = string.Join(" ", desc).Trim();
            sc.Actions = sc.Actions.OrderBy(a => a.At).ThenBy(a => a.Line).ToList();
            sc.Validate();
            return sc;
        }

        void ParseLine(List<string> t, int ln)
        {
            string kw = t[0].ToLowerInvariant();
            double v;
            switch (kw)
            {
                case "name": Need(t, 2, "name \"text\""); Name = string.Join(" ", t.Skip(1)); return;
                case "origin":
                    if (t.Count == 2 && TryPos(t[1], out var op) && !op.Relative) { Origin = new LatLon(op.A, op.B); return; }
                    Need(t, 3, "origin <lat> <lon>");
                    if (!D(t[1], out double la) || !D(t[2], out double lo)) throw new FormatException("origin needs two numbers: origin 32.4917 36.7111");
                    Origin = new LatLon(la, lo); return;
                case "length": Length = Num(t, "length <seconds>"); if (Length <= 0) throw new FormatException("length must be more than 0"); return;
                case "stale": UnitStale = Num(t, "stale <seconds>"); return;
                case "markerstale": MarkerStale = Num(t, "markerstale <seconds>"); return;
                case "refresh": Refresh = Num(t, "refresh <seconds>"); return;
                case "rate": Rate = Num(t, "rate <updates per second>"); if (Rate <= 0) throw new FormatException("rate must be more than 0"); return;
                case "hae": DefaultHae = Num(t, "hae <metres>"); return;
                case "clear":
                    Need(t, 2, "clear yes|no");
                    ClearAtLoopEnd = Bool(t[1]); return;
                case "self":
                case "unit":
                    Units.Add(ParseUnit(t, ln, kw == "self")); return;
                case "at":
                    Need(t, 3, "at <seconds> <action> ...");
                    if (!D(t[1], out v)) throw new FormatException($"bad time '{t[1]}'");
                    Actions.Add(ParseAction(t, ln, v)); return;
                default:
                    throw new FormatException($"unknown word '{t[0]}' (expected name, origin, length, stale, refresh, rate, clear, hae, self, unit or at)");
            }
        }

        static void Need(List<string> t, int n, string usage) { if (t.Count < n) throw new FormatException("expected: " + usage); }
        static double Num(List<string> t, string usage)
        {
            Need(t, 2, usage);
            if (!D(t[1], out double v)) throw new FormatException($"'{t[1]}' is not a number ({usage})");
            return v;
        }
        static bool Bool(string s) => s.Equals("yes", StringComparison.OrdinalIgnoreCase) || s.Equals("true", StringComparison.OrdinalIgnoreCase) || s == "1" || s.Equals("on", StringComparison.OrdinalIgnoreCase);

        static Dictionary<string, string> SplitKeys(List<string> t, int from, List<PosSpec> points, List<string> rest)
        {
            var kv = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            for (int i = from; i < t.Count; i++)
            {
                string s = t[i];
                int eq = s.IndexOf('=');
                if (eq > 0) { kv[s.Substring(0, eq)] = s.Substring(eq + 1); continue; }
                if (TryPos(s, out var p)) { points.Add(p); continue; }
                if (s.Equals("route", StringComparison.OrdinalIgnoreCase) || s.Equals("orbit", StringComparison.OrdinalIgnoreCase) || s.Equals("at", StringComparison.OrdinalIgnoreCase)) continue;
                rest.Add(s);
            }
            return kv;
        }

        static double KNum(Dictionary<string, string> kv, string key, double def)
        {
            if (!kv.TryGetValue(key, out string s)) return def;
            if (!D(s, out double v)) throw new FormatException($"{key}= needs a number, got '{s}'");
            return v;
        }

        static int? KCol(Dictionary<string, string> kv, string key)
        {
            if (!kv.TryGetValue(key, out string s)) return null;
            if (!TryColour(s, out int c)) throw new FormatException($"{key}= '{s}' is not a colour (red, green, #RRGGBB or #AARRGGBB)");
            return c;
        }

        static readonly Regex TypeRx = new Regex(@"^[a-z](-[A-Za-z0-9]+)+$", RegexOptions.Compiled);

        UnitDef ParseUnit(List<string> t, int ln, bool self)
        {
            Need(t, 4, (self ? "self" : "unit") + " <uid> \"callsign\" <cot type> [speed=] [positions...]");
            var u = new UnitDef { Line = ln, IsSelf = self, Uid = t[1], Callsign = t[2], Type = t[3] };
            if (!TypeRx.IsMatch(u.Type)) throw new FormatException($"'{u.Type}' is not a CoT type like a-f-G-U-C-I");
            var rest = new List<string>();
            var kv = SplitKeys(t, 4, u.Points, rest);
            if (rest.Count > 0) throw new FormatException($"don't understand '{rest[0]}' (positions are lat,lon or @east,north with no spaces)");
            u.Speed = KNum(kv, "speed", 0);
            u.Radius = KNum(kv, "radius", 0);
            u.Hae = KNum(kv, "hae", KNum(kv, "alt", double.NaN));
            u.Stale = KNum(kv, "stale", double.NaN);
            if (kv.TryGetValue("group", out string g)) u.Group = g;
            if (kv.TryGetValue("role", out string r)) u.Role = r;
            if (kv.TryGetValue("port", out string port)) u.Port = port;
            if (kv.TryGetValue("remarks", out string rem)) u.Remarks = rem;
            if (kv.TryGetValue("mode", out string mode))
            {
                switch (mode.ToLowerInvariant())
                {
                    case "pingpong": case "back": u.Mode = RouteMode.PingPong; break;
                    case "loop": u.Mode = RouteMode.Loop; break;
                    case "once": case "stop": u.Mode = RouteMode.Once; break;
                    default: throw new FormatException($"mode={mode}: use pingpong, loop or once");
                }
            }
            double from = KNum(kv, "from", double.NaN), until = KNum(kv, "until", double.NaN);
            if (!double.IsNaN(from) || !double.IsNaN(until))
                u.Active.Add((double.IsNaN(from) ? 0 : from, double.IsNaN(until) ? double.MaxValue : until));
            if (kv.TryGetValue("active", out string act))
            {
                foreach (var part in act.Split(new[] { ';', '/' }, StringSplitOptions.RemoveEmptyEntries))
                {
                    var ab = part.Split('-');
                    if (ab.Length != 2 || !D(ab[0], out double a) || !(ab[1] == "" || D(ab[1], out _)))
                        throw new FormatException($"active={act}: use start-end;start-end in seconds, e.g. active=0-40;60-120");
                    u.Active.Add((a, ab[1] == "" ? double.MaxValue : double.Parse(ab[1], CultureInfo.InvariantCulture)));
                }
            }
            if (u.Points.Count == 0) throw new FormatException($"{u.Uid} needs at least one position (lat,lon or @east,north)");
            return u;
        }

        ActionDef ParseAction(List<string> t, int ln, double at)
        {
            string verb = t[2].ToLowerInvariant();
            var a = new ActionDef { Line = ln, At = at };
            var rest = new List<string>();
            var kv = SplitKeys(t, 3, a.Points, rest);
            a.Color = KCol(kv, "color") ?? KCol(kv, "colour");
            a.Fill = KCol(kv, "fill");
            a.Stale = KNum(kv, "stale", double.NaN);
            if (kv.TryGetValue("remarks", out string rem)) a.Remarks = rem;
            if (kv.TryGetValue("port", out string port)) a.Port = port;
            string Arg(int i, string usage) { if (rest.Count <= i) throw new FormatException("expected: at " + at + " " + usage); return rest[i]; }
            void NoMore(int n) { if (rest.Count > n) throw new FormatException($"don't understand '{rest[n]}'"); }
            void Pts(int min, string usage) { if (a.Points.Count < min) throw new FormatException($"{verb} needs {min}+ positions: at {at} {usage}"); }
            switch (verb)
            {
                case "marker":
                    a.Kind = ActionKind.Marker;
                    a.Uid = Arg(0, "marker <uid> \"label\" <type> <position>"); a.Label = Arg(1, "marker <uid> \"label\" <type> <position>");
                    a.Type = rest.Count > 2 ? rest[2] : "b-m-p-s-m"; NoMore(3);
                    if (!TypeRx.IsMatch(a.Type)) throw new FormatException($"'{a.Type}' is not a CoT type like b-m-p-s-m or a-h-G");
                    Pts(1, "marker <uid> \"label\" <type> <position>"); break;
                case "move":
                    a.Kind = ActionKind.Move; a.Uid = Arg(0, "move <uid> <position>"); NoMore(1); Pts(1, "move <uid> <position>"); break;
                case "delete":
                    a.Kind = ActionKind.Delete; a.Uid = Arg(0, "delete <uid>"); NoMore(1); break;
                case "ellipse": case "circle":
                    a.Kind = ActionKind.Ellipse;
                    a.Uid = Arg(0, "ellipse <uid> \"label\" <centre> major= minor= angle="); a.Label = rest.Count > 1 ? rest[1] : a.Uid; NoMore(2);
                    Pts(1, "ellipse <uid> \"label\" <centre> major=<m> minor=<m>");
                    double rad = KNum(kv, "radius", double.NaN);
                    a.Major = KNum(kv, "major", double.IsNaN(rad) ? 200 : rad); a.Minor = KNum(kv, "minor", double.IsNaN(rad) ? a.Major : rad); a.Angle = KNum(kv, "angle", 0);
                    if (a.Major <= 0 || a.Minor <= 0) throw new FormatException("major and minor must be more than 0");
                    break;
                case "rect": case "rectangle":
                    a.Kind = ActionKind.Rect;
                    a.Uid = Arg(0, "rect <uid> \"label\" <corner> <corner>"); a.Label = rest.Count > 1 ? rest[1] : a.Uid; NoMore(2);
                    if (a.Points.Count != 2 && a.Points.Count != 4) throw new FormatException("rect needs 2 opposite corners or 4 corners");
                    break;
                case "line":
                    a.Kind = ActionKind.Line;
                    a.Uid = Arg(0, "line <uid> \"label\" <p1> <p2> ..."); a.Label = rest.Count > 1 ? rest[1] : a.Uid; NoMore(2);
                    Pts(2, "line <uid> \"label\" <p1> <p2> ..."); break;
                case "polygon": case "shape":
                    a.Kind = ActionKind.Polygon;
                    a.Uid = Arg(0, "polygon <uid> \"label\" <p1> <p2> <p3> ..."); a.Label = rest.Count > 1 ? rest[1] : a.Uid; NoMore(2);
                    Pts(3, "polygon <uid> \"label\" <p1> <p2> <p3> ..."); break;
                case "chat":
                    a.Kind = ActionKind.Chat;
                    a.Label = Arg(0, "chat \"sender\" \"message\""); a.Text = Arg(1, "chat \"sender\" \"message\""); NoMore(2);
                    a.Room = kv.TryGetValue("room", out string room) ? room : "All Chat Rooms"; break;
                case "log":
                    a.Kind = ActionKind.Log; a.Text = string.Join(" ", rest); break;
                case "laser":
                    // at T laser <aircraft uid> <position | target uid | off>: the aircraft's laser spot (SPI)
                    a.Kind = ActionKind.Laser;
                    a.Uid = Arg(0, "laser <unit uid> <position|target uid|off>");
                    if (a.Points.Count == 0) a.Text = Arg(1, "laser <unit uid> <position|target uid|off>");
                    else if (a.Points.Count > 1) throw new FormatException("laser takes one target position");
                    NoMore(a.Points.Count == 0 ? 2 : 1);
                    break;
                default:
                    throw new FormatException($"unknown action '{t[2]}' (marker, move, delete, ellipse, rect, line, polygon, chat, raw, log, laser)");
            }
            return a;
        }

        void Validate()
        {
            var uids = new HashSet<string>();
            foreach (var u in Units)
            {
                if (!uids.Add(u.Uid)) Errors.Add($"line {u.Line}: uid '{u.Uid}' is used twice");
                if (u.Points.Count > 1 && u.Speed <= 0 && u.Radius <= 0) Warnings.Add($"line {u.Line}: {u.Uid} has a route but speed=0, so it stays at the first point");
                if (u.Radius > 0 && u.Speed <= 0) Warnings.Add($"line {u.Line}: {u.Uid} orbits with speed=0, so it doesn't move");
            }
            if (Units.Count(u => u.IsSelf) > 1) Errors.Add("only one 'self' line is allowed");
            var known = new HashSet<string>();
            foreach (var a in Actions)
            {
                if (a.At < 0) Errors.Add($"line {a.Line}: time must be 0 or more");
                if (a.At >= Length) Warnings.Add($"line {a.Line}: at {a.At} is not before the loop length ({Length} s), so it never runs");
                switch (a.Kind)
                {
                    case ActionKind.Marker: case ActionKind.Ellipse: case ActionKind.Rect: case ActionKind.Line: case ActionKind.Polygon:
                        known.Add(a.Uid); break;
                    case ActionKind.Move:
                        if (!known.Contains(a.Uid)) Errors.Add($"line {a.Line}: move {a.Uid}: no marker with that uid is made before this"); break;
                    case ActionKind.Laser:
                        if (!uids.Contains(a.Uid)) Errors.Add($"line {a.Line}: laser {a.Uid}: no unit with that uid (the laser belongs to a unit line)");
                        else if (a.Text != null && !a.Text.Equals("off", StringComparison.OrdinalIgnoreCase) && !uids.Contains(a.Text) && !known.Contains(a.Text))
                            Errors.Add($"line {a.Line}: laser {a.Uid} {a.Text}: the target must be a position, 'off', or the uid of a unit or a marker made before this");
                        break;
                    case ActionKind.Delete:
                        if (!known.Contains(a.Uid) && !uids.Contains(a.Uid)) Warnings.Add($"line {a.Line}: delete {a.Uid}: nothing with that uid is made before this"); break;
                }
            }
        }
    }
}
