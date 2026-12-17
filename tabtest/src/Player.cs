using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;

namespace TabTest
{
    /// <summary>Where messages go. port is "gnss", "cot" or a port number.</summary>
    public interface ISink
    {
        void Send(string port, string payload, string what);
    }

    /// <summary>
    /// Plays one scenario. Deterministic: the caller says what scenario time it is (Runner does it in real time,
    /// the tests step it by hand).
    /// </summary>
    public class Player
    {
        public readonly Scenario Sc;
        readonly ISink _sink;
        public bool SelfAsNmea;
        public Func<DateTime> Clock = () => DateTime.UtcNow;
        public Action<string> Log = _ => { };

        int _next;                // next action index in this loop
        double _lastRefresh;
        public int Loop { get; private set; }

        class Live { public string Type; public Func<DateTime, string> Build; public string Port; public string Label; }
        readonly Dictionary<string, Live> _live = new Dictionary<string, Live>();
        readonly Dictionary<string, string> _everSent = new Dictionary<string, string>();   // uid -> type
        readonly Dictionary<string, LatLon> _markerPos = new Dictionary<string, LatLon>();
        class Laser { public PosSpec? At; public string Target; }
        readonly Dictionary<string, Laser> _lasers = new Dictionary<string, Laser>();   // aircraft uid -> target

        public Player(Scenario sc, ISink sink) { Sc = sc; _sink = sink; }

        public IReadOnlyDictionary<string, string> EverSent => _everSent;
        public int LiveCount => _live.Count;

        public void BeginLoop()
        {
            _lasers.Clear();
            Loop++;
            _next = 0;
            _lastRefresh = 0;
            Log($"Loop {Loop} starts");
        }

        /// <summary>Runs every timed action up to scenario time t.</summary>
        public void RunActions(double t)
        {
            while (_next < Sc.Actions.Count && Sc.Actions[_next].At <= t)
                Do(Sc.Actions[_next++]);
        }

        public void EndLoop()
        {
            RunActions(Sc.Length);
            if (Sc.ClearAtLoopEnd && _live.Count > 0)
            {
                Log($"Loop {Loop} ends: deleting {_live.Count} markers/drawings");
                foreach (var kv in _live.ToList()) SendDelete(kv.Key, kv.Value.Type);
                _live.Clear();
            }
            else Log($"Loop {Loop} ends");
        }

        /// <summary>Re-sends markers and drawings every 'refresh' seconds so a TABTAK started late still sees them.</summary>
        public void Refresh(double t)
        {
            if (Sc.Refresh <= 0 || t - _lastRefresh < Sc.Refresh) return;
            _lastRefresh = t;
            var now = Clock();
            foreach (var kv in _live) Send(kv.Value.Port ?? "cot", kv.Value.Build(now), "refresh " + kv.Key, kv.Key, kv.Value.Type);
        }

        void Send(string port, string xml, string what, string uid = null, string type = null)
        {
            if (uid != null) _everSent[uid] = type;
            _sink.Send(port, xml, what);
        }

        void SendDelete(string uid, string type) => _sink.Send("cot", CotBuild.Delete(uid, type, Clock()), "delete " + uid);

        /// <summary>Sends every active unit's position at scenario time t.</summary>
        public void SendUnits(double t)
        {
            var now = Clock();
            foreach (var u in Sc.Units)
            {
                if (!u.IsActive(t)) continue;
                UnitState(u, t, out LatLon p, out double course, out double speed);
                double hae = double.IsNaN(u.Hae) ? Sc.DefaultHae : u.Hae;
                string port = u.Port ?? (u.IsSelf ? "gnss" : "cot");
                if (u.IsSelf && SelfAsNmea)
                    Send(port, CotBuild.Nmea(p, hae, course, speed, now), "NMEA " + u.Callsign, u.Uid, u.Type);
                else
                    Send(port, CotBuild.Unit(u.Uid, u.Type, u.Callsign, u.Group, u.Role, p, hae, course, speed,
                        double.IsNaN(u.Stale) ? Sc.UnitStale : u.Stale, u.Remarks, now), (u.IsSelf ? "self " : "unit ") + u.Callsign, u.Uid, u.Type);
            }
            foreach (var kv in _lasers)
            {
                var owner = Sc.Units.First(x => x.Uid == kv.Key);
                if (!owner.IsActive(t)) continue;
                if (!LaserTarget(kv.Value, t, out LatLon spot, out double hae)) continue;
                Send("cot", CotBuild.Spi(owner.Uid, owner.Callsign, spot, hae, now), "SPI " + owner.Callsign, owner.Uid + ".SPI1", "b-m-p-s-p-i");
            }
        }

        bool LaserTarget(Laser l, double t, out LatLon p, out double hae)
        {
            hae = Sc.DefaultHae; p = default;
            if (l.At.HasValue) { p = l.At.Value.Resolve(Sc.Origin); return true; }
            var u = Sc.Units.FirstOrDefault(x => x.Uid == l.Target);
            if (u != null)
            {
                if (!u.IsActive(t)) return false;
                UnitState(u, t, out p, out _, out _);
                if (!double.IsNaN(u.Hae)) hae = u.Hae;
                return true;
            }
            return _markerPos.TryGetValue(l.Target, out p);
        }

        /// <summary>Where a unit is at scenario time t.</summary>
        public void UnitState(UnitDef u, double t, out LatLon p, out double course, out double speed)
        {
            var pts = u.Points.Select(x => x.Resolve(Sc.Origin)).ToList();
            double tu = Math.Max(0, t - u.StartTime);
            speed = u.Speed;
            if (u.Radius > 0)
            {
                double a = u.Speed * tu / u.Radius;                      // clockwise from north
                p = GeoMath.Offset(pts[0], u.Radius * Math.Sin(a), u.Radius * Math.Cos(a));
                course = (a * 180 / Math.PI + 90) % 360;
                return;
            }
            if (pts.Count == 1 || u.Speed <= 0)
            {
                p = pts[0]; speed = 0;
                course = pts.Count > 1 ? GeoMath.Bearing(pts[0], pts[1]) : 0;
                return;
            }
            var seg = new double[pts.Count - 1];
            for (int i = 0; i < seg.Length; i++) seg[i] = GeoMath.Distance(pts[i], pts[i + 1]);
            double total = seg.Sum();
            if (total <= 0) { p = pts[0]; course = 0; speed = 0; return; }
            double d = u.Speed * tu;
            bool back = false;
            switch (u.Mode)
            {
                case RouteMode.Loop: d %= total; break;
                case RouteMode.Once: if (d >= total) { d = total; speed = 0; } break;
                default:
                    d %= 2 * total;
                    if (d > total) { d = 2 * total - d; back = true; }
                    break;
            }
            int k = 0;
            while (k < seg.Length - 1 && d > seg[k]) { d -= seg[k]; k++; }
            double f = seg[k] > 0 ? Math.Min(1, d / seg[k]) : 0;
            GeoMath.ToMetres(pts[k], pts[k + 1], out double e, out double n);
            p = GeoMath.Offset(pts[k], e * f, n * f);
            course = back ? GeoMath.Bearing(pts[k + 1], pts[k]) : GeoMath.Bearing(pts[k], pts[k + 1]);
        }

        void Do(ActionDef a)
        {
            var now = Clock();
            var o = Sc.Origin;
            double stale = double.IsNaN(a.Stale) ? Sc.MarkerStale : a.Stale;
            List<LatLon> P() => a.Points.Select(x => x.Resolve(o)).ToList();
            switch (a.Kind)
            {
                case ActionKind.Marker:
                {
                    var p = P()[0];
                    var live = new Live { Type = a.Type, Port = a.Port, Label = a.Label };
                    int? col = a.Color; string rem = a.Remarks ?? a.Label; string type = a.Type; string uid = a.Uid; string label = a.Label;
                    live.Build = n => CotBuild.Marker(uid, type, label, p, col, rem, stale, n);
                    _live[a.Uid] = live;
                    _markerPos[a.Uid] = p;
                    Log($"t={a.At:0.#}  marker {a.Uid} \"{a.Label}\" {a.Type} at {p}");
                    Send(a.Port ?? "cot", live.Build(now), "marker " + a.Uid, a.Uid, a.Type);
                    break;
                }
                case ActionKind.Move:
                {
                    if (!_live.TryGetValue(a.Uid, out var live)) { Log($"t={a.At:0.#}  move {a.Uid}: not on the map now (deleted?), skipped"); break; }
                    var prev = Sc.Actions.LastOrDefault(x => x.Kind == ActionKind.Marker && x.Uid == a.Uid && x.At <= a.At);
                    var p = P()[0];
                    string type = live.Type, label = live.Label, uid = a.Uid;
                    int? col = a.Color ?? prev?.Color; string rem = a.Remarks ?? prev?.Remarks ?? label;
                    live.Build = n => CotBuild.Marker(uid, type, label, p, col, rem, stale, n);
                    _markerPos[a.Uid] = p;
                    Log($"t={a.At:0.#}  move {a.Uid} to {p}");
                    Send(live.Port ?? "cot", live.Build(now), "move " + a.Uid, a.Uid, type);
                    break;
                }
                case ActionKind.Delete:
                {
                    string type = _live.TryGetValue(a.Uid, out var live) ? live.Type
                        : Sc.Units.FirstOrDefault(u => u.Uid == a.Uid)?.Type ?? (_everSent.TryGetValue(a.Uid, out var t2) ? t2 : "a-u-G");
                    _live.Remove(a.Uid);
                    _markerPos.Remove(a.Uid);
                    Log($"t={a.At:0.#}  delete {a.Uid}");
                    SendDelete(a.Uid, type);
                    break;
                }
                case ActionKind.Ellipse:
                {
                    var c = P()[0];
                    string uid = a.Uid, label = a.Label; double ma = a.Major, mi = a.Minor, an = a.Angle; int? s = a.Color, f = a.Fill;
                    var live = new Live { Type = "u-d-c-e", Port = a.Port, Label = label, Build = n => CotBuild.Ellipse(uid, label, c, ma, mi, an, s, f, stale, n) };
                    _live[uid] = live;
                    Log($"t={a.At:0.#}  ellipse {uid} \"{label}\" {ma:0}x{mi:0} m");
                    Send(a.Port ?? "cot", live.Build(now), "ellipse " + uid, uid, live.Type);
                    break;
                }
                case ActionKind.Rect:
                case ActionKind.Line:
                case ActionKind.Polygon:
                {
                    var pts = P();
                    string type = a.Kind == ActionKind.Rect ? "u-d-r" : "u-d-f";
                    if (a.Kind == ActionKind.Rect && pts.Count == 2)
                        pts = new List<LatLon> { pts[0], new LatLon(pts[0].Lat, pts[1].Lon), pts[1], new LatLon(pts[1].Lat, pts[0].Lon) };
                    if (a.Kind == ActionKind.Polygon) pts.Add(pts[0]);
                    string uid = a.Uid, label = a.Label; int? s = a.Color, f = a.Fill;
                    var live = new Live { Type = type, Port = a.Port, Label = label, Build = n => CotBuild.Shape(uid, type, label, pts, s, f, stale, n) };
                    _live[uid] = live;
                    Log($"t={a.At:0.#}  {a.Kind.ToString().ToLowerInvariant()} {uid} \"{label}\" ({type}, {pts.Count} points)");
                    Send(a.Port ?? "cot", live.Build(now), type + " " + uid, uid, type);
                    break;
                }
                case ActionKind.Chat:
                    Log($"t={a.At:0.#}  chat {a.Label}: {a.Text}");
                    _sink.Send(a.Port ?? "cot", CotBuild.Chat(a.Label, a.Room, a.Text, o, now), "chat " + a.Label);
                    break;
                case ActionKind.Raw:
                    Log($"t={a.At:0.#}  raw XML (line {a.Line})");
                    _sink.Send(a.Port ?? "cot", CotBuild.Expand(a.Text, now, o), "raw line " + a.Line);
                    break;
                case ActionKind.Log:
                    Log($"t={a.At:0.#}  {a.Text}");
                    break;
                case ActionKind.Laser:
                    if (a.Text != null && a.Text.Equals("off", StringComparison.OrdinalIgnoreCase))
                    {
                        // Like ArmaTAK: no delete, the SPI stops being re-sent and goes stale after 7 s.
                        _lasers.Remove(a.Uid);
                        Log($"t={a.At:0.#}  laser {a.Uid} off (SPI goes stale in 7 s)");
                    }
                    else
                    {
                        _lasers[a.Uid] = a.Points.Count > 0 ? new Laser { At = a.Points[0] } : new Laser { Target = a.Text };
                        Log($"t={a.At:0.#}  laser {a.Uid} on {(a.Points.Count > 0 ? a.Points[0].Resolve(o).ToString() : a.Text)}: SPI {a.Uid}.SPI1");
                    }
                    break;
            }
        }

        /// <summary>Sends a delete for everything this player ever sent (Delete all button).</summary>
        public int DeleteEverything()
        {
            int n = 0;
            foreach (var kv in _everSent.ToList()) { SendDelete(kv.Key, kv.Value); n++; }
            _live.Clear();
            return n;
        }
    }

    /// <summary>Extra synthetic contacts for load testing: each circles its own point near the origin.</summary>
    public class Stress
    {
        public readonly int Count;
        readonly LatLon _origin;
        readonly double[] _r, _v, _phase;
        readonly LatLon[] _c;
        readonly string[] _types;
        static readonly string[] Types = { "a-f-G-U-C-I", "a-f-G-E-V-A-A", "a-h-G-U-C-I", "a-n-G", "a-u-G", "a-f-A-M-H", "a-f-A-M-F-Q", "a-h-G-E-V-A-T" };

        public Stress(LatLon origin, int count, int seed = 4242)
        {
            Count = count; _origin = origin;
            var rnd = new Random(seed);
            _r = new double[count]; _v = new double[count]; _phase = new double[count]; _c = new LatLon[count]; _types = new string[count];
            for (int i = 0; i < count; i++)
            {
                double a = rnd.NextDouble() * Math.PI * 2, d = Math.Sqrt(rnd.NextDouble()) * 4000;
                _c[i] = GeoMath.Offset(origin, d * Math.Sin(a), d * Math.Cos(a));
                _r[i] = 80 + rnd.NextDouble() * 700;
                _types[i] = Types[i % Types.Length];
                _v[i] = _types[i].Contains("-A-") ? 30 + rnd.NextDouble() * 40 : 1 + rnd.NextDouble() * 12;
                _phase[i] = rnd.NextDouble() * Math.PI * 2;
            }
        }

        public string Uid(int i) => "TABTEST-STRESS-" + (i + 1).ToString("0000", CultureInfo.InvariantCulture);
        public string TypeOf(int i) => _types[i];

        public string Build(int i, double t, DateTime now, double hae)
        {
            double a = _phase[i] + _v[i] * t / _r[i];
            var p = GeoMath.Offset(_c[i], _r[i] * Math.Sin(a), _r[i] * Math.Cos(a));
            double course = (a * 180 / Math.PI + 90) % 360;
            return CotBuild.Unit(Uid(i), _types[i], "Stress " + (i + 1), "Red", "Team Member", p, hae + (_types[i].Contains("-A-") ? 300 : 0),
                course, _v[i], 30, "ARMATAK | TABTEST stress", now);
        }
    }

    /// <summary>Sends over UDP to the target. Counts what went where.</summary>
    public class UdpSink : ISink, IDisposable
    {
        readonly UdpClient _udp = new UdpClient(AddressFamily.InterNetwork);
        readonly IPAddress _host;
        public int GnssPort, CotPort;
        public long Sent, Bytes, Errors;
        public readonly Dictionary<int, long> PerPort = new Dictionary<int, long>();
        public Action<int, string, string> OnSent;     // port, what, payload
        public string LastError;

        public UdpSink(string host, int gnss, int cot)
        {
            if (!IPAddress.TryParse(host, out _host))
            {
                var addrs = Dns.GetHostAddresses(host).Where(a => a.AddressFamily == AddressFamily.InterNetwork).ToArray();
                if (addrs.Length == 0) throw new ArgumentException("can't find address " + host);
                _host = addrs[0];
            }
            if (_host.Equals(IPAddress.Broadcast) || _host.ToString().EndsWith(".255")) _udp.EnableBroadcast = true;
            GnssPort = gnss; CotPort = cot;
        }

        public int Resolve(string port)
        {
            if (port == null || port.Equals("cot", StringComparison.OrdinalIgnoreCase)) return CotPort;
            if (port.Equals("gnss", StringComparison.OrdinalIgnoreCase) || port.Equals("self", StringComparison.OrdinalIgnoreCase)) return GnssPort;
            return int.TryParse(port, NumberStyles.Integer, CultureInfo.InvariantCulture, out int p) ? p : CotPort;
        }

        public void Send(string port, string payload, string what)
        {
            int p = Resolve(port);
            var bytes = Encoding.UTF8.GetBytes(payload);
            try
            {
                _udp.Send(bytes, bytes.Length, new IPEndPoint(_host, p));
                Interlocked.Increment(ref Sent);
                Interlocked.Add(ref Bytes, bytes.Length);
                lock (PerPort) PerPort[p] = (PerPort.TryGetValue(p, out long c) ? c : 0) + 1;
                OnSent?.Invoke(p, what, payload);
            }
            catch (Exception ex)
            {
                // On Windows a UDP send to a closed local port can report "connection reset" on the next call. Count it, keep going.
                Interlocked.Increment(ref Errors);
                LastError = ex.Message;
            }
        }

        public void Dispose() { try { _udp.Close(); } catch { } }
    }

    public class RunOptions
    {
        public int Loops;               // 0 = forever
        public double Speed = 1;        // scenario seconds per real second
        public double Rate = 1;         // unit updates per real second
        public bool SelfAsNmea;
        public int StressUnits;         // 0 = off
        public double StressRate = 1;   // updates per second per stress unit
    }

    /// <summary>Drives a Player in real time on a background thread.</summary>
    public class Runner
    {
        public readonly Player Player;
        readonly ISink _sink;
        readonly RunOptions _o;
        Thread _thread;
        volatile bool _stop;
        public volatile bool Running;
        public double ScenarioTime;      // read by the UI
        public long StressSent;
        public Action<string> Log = _ => { };
        public Action Finished;

        public Runner(Scenario sc, ISink sink, RunOptions o)
        {
            _sink = sink; _o = o;
            Player = new Player(sc, sink) { SelfAsNmea = o.SelfAsNmea };
        }

        public void Start()
        {
            Player.Log = s => Log(s);
            _stop = false; Running = true;
            _thread = new Thread(Run) { IsBackground = true, Name = "tabtest-player" };
            _thread.Start();
        }

        public void Stop() { _stop = true; _thread?.Join(2000); }

        void Run()
        {
            var sc = Player.Sc;
            var sw = System.Diagnostics.Stopwatch.StartNew();
            double speed = Math.Max(0.01, _o.Speed), rate = Math.Max(0.01, _o.Rate);
            double loopStart = 0, nextUnits = 0;
            int loopsDone = 0;
            Stress stress = _o.StressUnits > 0 ? new Stress(sc.Origin, _o.StressUnits) : null;
            long stressDue = 0;
            if (stress != null) Log($"Stress: {stress.Count} extra units at {_o.StressRate:0.##}/s each = {stress.Count * _o.StressRate:0} messages/s");
            try
            {
                Player.BeginLoop();
                while (!_stop)
                {
                    double now = sw.Elapsed.TotalSeconds;
                    double t = (now - loopStart) * speed;
                    if (t >= sc.Length)
                    {
                        Player.EndLoop();
                        loopsDone++;
                        if (_o.Loops > 0 && loopsDone >= _o.Loops) { Log($"Done: {loopsDone} loop(s) played"); break; }
                        loopStart = now; t = 0; nextUnits = now;
                        Player.BeginLoop();
                    }
                    ScenarioTime = t;
                    Player.RunActions(t);
                    if (now >= nextUnits)
                    {
                        Player.SendUnits(t);
                        nextUnits += 1 / rate;
                        if (nextUnits < now) nextUnits = now + 1 / rate;
                    }
                    Player.Refresh(t);
                    if (stress != null)
                    {
                        long due = (long)(now * stress.Count * _o.StressRate);
                        int burst = 0;
                        var utc = DateTime.UtcNow;
                        while (stressDue < due && burst < 5000 && !_stop)
                        {
                            int i = (int)(stressDue % stress.Count);
                            _sink.Send("cot", stress.Build(i, now, utc, sc.DefaultHae), "stress " + (i + 1));
                            stressDue++; burst++; Interlocked.Increment(ref StressSent);
                        }
                        if (stressDue < due - stress.Count * _o.StressRate * 2) stressDue = due;   // too slow: drop the backlog
                    }
                    Thread.Sleep(stress != null && _o.StressRate * stress.Count > 200 ? 2 : 10);
                }
            }
            catch (Exception ex) { Log("ERROR: " + ex.Message); }
            finally
            {
                if (stress != null && StressSent > 0)
                {
                    // Take the stress contacts off the map again.
                    var utc = DateTime.UtcNow;
                    for (int i = 0; i < stress.Count; i++) _sink.Send("cot", CotBuild.Delete(stress.Uid(i), stress.TypeOf(i), utc), "delete stress " + (i + 1));
                    Log($"Stress: deleted {stress.Count} stress units");
                }
                Running = false;
                Finished?.Invoke();
            }
        }
    }
}
