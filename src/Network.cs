using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;

namespace ArmaTakMap
{
    public enum FeedRole { Self, Team }

    /// <summary>Listens on one UDP port (optionally a multicast group) and hands parsed events to the store.</summary>
    public class UdpFeed : IDisposable
    {
        public int Port { get; }
        public FeedRole Role { get; }
        public string Multicast { get; }
        public long Packets;
        public long Events;
        public long Rejected;
        public string Error { get; private set; }
        public DateTime LastPacketUtc = DateTime.MinValue;

        /// <summary>
        /// Who may send CoT to TABTAK (security review S3): this PC always; other hosts only if listed in
        /// AllowedSources= (comma separated IPs), or everyone with "any". Multicast feeds (SA, opt-in) take
        /// everyone's positions and markers but never TABTAK's control types (y-a-*).
        /// </summary>
        public static volatile string[] AllowedSources = new string[0];
        /// <summary>The last host refused, how many packets, and when (for the Network page's "Allow" button).</summary>
        public static volatile string LastRefusedSource;
        public static long RefusedPackets;
        static IPAddress[] _local = new IPAddress[0];
        static DateTime _localAt = DateTime.MinValue;

        public static bool IsLocal(IPAddress a)
        {
            if (a == null) return false;
            if (IPAddress.IsLoopback(a)) return true;
            if (DateTime.UtcNow - _localAt > TimeSpan.FromSeconds(60))
            {
                try
                {
                    _local = System.Net.NetworkInformation.NetworkInterface.GetAllNetworkInterfaces()
                        .SelectMany(n => n.GetIPProperties().UnicastAddresses.Select(u => u.Address)).ToArray();
                }
                catch { }
                _localAt = DateTime.UtcNow;
            }
            return _local.Any(l => l.Equals(a));
        }

        public static bool SourceAllowed(IPAddress a)
        {
            if (IsLocal(a)) return true;
            var list = AllowedSources;
            if (list.Any(x => x.Equals("any", StringComparison.OrdinalIgnoreCase))) return true;
            string ip = a?.ToString();
            return ip != null && list.Contains(ip);
        }

        /// <summary>At most this many events per datagram (S3).</summary>
        public const int MaxEventsPerPacket = 50;

        /// <summary>The address our own position (ArmaTAK, port 4349) last came from.</summary>
        public static volatile IPAddress SelfSource;

        /// <summary>
        /// A TAK Server account (y-a-t-s) decides where TABTAK sends the player's position, chat and markers, so it is
        /// taken only from this PC or from the ArmaTAK that sends our own position, never from anyone else on the LAN.
        /// </summary>
        public static bool TrustedForAccount(IPAddress from)
            => from != null && (IPAddress.IsLoopback(from) || from.Equals(SelfSource));

        readonly TrackStore _store;
        readonly NmeaState _nmea = new NmeaState();
        UdpClient _client;
        Thread _thread;
        volatile bool _running;

        public UdpFeed(int port, FeedRole role, TrackStore store, string multicast = null)
        {
            Port = port; Role = role; _store = store; Multicast = multicast;
        }

        /// <summary>What this feed has already logged (sources seen, refused, protobuf), so each is logged once.</summary>
        readonly HashSet<string> _seen = new HashSet<string>();
        int _badLogged;
        bool Once(string key) { lock (_seen) return _seen.Add(key); }

        public void Start()
        {
            try
            {
                var c = new UdpClient(AddressFamily.InterNetwork);
                // Share the port only for multicast. For unicast, Windows would hand each datagram to just one
                // of the sharing apps, so a clear "port in use" error is better than silently missing packets.
                if (!string.IsNullOrEmpty(Multicast))
                    c.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
                c.Client.ReceiveBufferSize = 1 << 20;
                c.Client.Bind(new IPEndPoint(IPAddress.Any, Port));
                if (!string.IsNullOrEmpty(Multicast)) c.JoinMulticastGroup(IPAddress.Parse(Multicast));
                _client = c;
                _running = true;
                _thread = new Thread(Loop) { IsBackground = true, Name = "udp" + Port };
                _thread.Start();
            }
            catch (Exception ex)
            {
                Error = ex is SocketException se && se.SocketErrorCode == SocketError.AddressAlreadyInUse
                    ? "port in use (is WinTAK or another copy running?)" : ex.Message;
            }
        }

        void Loop()
        {
            var any = new IPEndPoint(IPAddress.Any, 0);
            while (_running)
            {
                byte[] data;
                try { data = _client.Receive(ref any); }
                catch (ObjectDisposedException) { return; }
                catch (SocketException) { if (!_running) return; continue; }
                Interlocked.Increment(ref Packets);
                LastPacketUtc = DateTime.UtcNow;
                bool multicast = !string.IsNullOrEmpty(Multicast);
                if (!multicast && !SourceAllowed(any.Address))
                {
                    Interlocked.Increment(ref Rejected); Interlocked.Increment(ref RefusedPackets);
                    LastRefusedSource = any.Address.ToString();
                    if (Once("refused " + LastRefusedSource))
                        AppLog.Warn($"UDP {Port}: refused CoT from {LastRefusedSource} (another computer; allow it on the Network page if it is yours)");
                    continue;
                }
                if (Once(any.Address.ToString())) AppLog.Info($"UDP {Port}: first packet from {any.Address}");
                if (Role == FeedRole.Self) SelfSource = any.Address;
                Handle(data, any.Address, multicast);
            }
        }

        void Handle(byte[] data, IPAddress from, bool multicast = false)
        {
            if (data.Length == 0) return;
            // TAK Protocol (protobuf) packets start with 0xBF. ArmaTAK sends XML, so these are counted and skipped.
            if (data[0] == 0xBF) { Interlocked.Increment(ref Rejected); if (Once("protobuf")) AppLog.Warn($"UDP {Port}: TAK protobuf packet from {from} skipped (TABTAK reads XML CoT)"); return; }
            string text = Encoding.UTF8.GetString(data);
            if (text.TrimStart().StartsWith("$"))
            {
                var ev = _nmea.Feed(text);
                if (ev != null) { _store.Apply(ev, Role); Interlocked.Increment(ref Events); }
                return;
            }
            var events = CotParser.Parse(text);
            if (events.Count == 0)
            {
                Interlocked.Increment(ref Rejected);
                if (Interlocked.Increment(ref _badLogged) <= 5) AppLog.Warn($"UDP {Port}: unreadable packet from {from} ({data.Length} bytes): " + (text.Length > 200 ? text.Substring(0, 200) + "…" : text));
                return;
            }
            if (events.Count > MaxEventsPerPacket) { Interlocked.Increment(ref Rejected); events = events.Take(MaxEventsPerPacket).ToList(); }
            foreach (var ev in events)
            {
                if (multicast && ev.Type.StartsWith("y-a-")) { Interlocked.Increment(ref Rejected); continue; }
                if (ev.Type == "y-a-t-s" && !TrustedForAccount(from)) { Interlocked.Increment(ref Rejected); continue; }
                _store.Apply(ev, Role); Interlocked.Increment(ref Events);
            }
        }

        public string Describe()
        {
            string name = Role == FeedRole.Self ? "own position" : "team/markers";
            string mc = string.IsNullOrEmpty(Multicast) ? "" : " " + Multicast;
            if (Error != null) return $"UDP {Port}{mc} ({name}): {Error}";
            return $"UDP {Port}{mc} ({name}): {Packets} pkts";
        }

        public void Dispose()
        {
            _running = false;
            try { _client?.Close(); } catch { }
        }
    }

    public class Track
    {
        public CotEvent Event;
        public DateTime ReceivedUtc;
        public DateTime ExpiresUtc;
        public FeedRole Source;
        /// <summary>The data package this came from, or null for live CoT.</summary>
        public string Package;
        public readonly List<GeoPoint> Trail = new List<GeoPoint>();
    }

    /// <summary>Thread-safe set of live CoT tracks keyed by uid.</summary>
    public class TrackStore
    {
        readonly object _lock = new object();
        readonly Dictionary<string, Track> _tracks = new Dictionary<string, Track>();
        public string SelfUid { get; private set; }
        /// <summary>The terrain ArmaTAK says is loaded (Arma's worldName, lower case), or null until it says.</summary>
        public string World { get; private set; }
        public int Version { get; private set; }
        public int TrailLength = 60;
        /// <summary>Most live contacts kept (security review S10).</summary>
        public const int MaxTracks = 5000;

        public event Action Changed;

        /// <summary>
        /// Package id of the markers and shapes made on this tablet. ArmaTAK's marker relay sends shared markers to
        /// all of a player's devices, so a copy of one of ours can come back: it must not overwrite ours (and drop
        /// it from "mine"). A delete of one of ours (deleted on another device) removes it and raises OwnDeleted.
        /// </summary>
        public string OwnPackage;
        public event Action<string> OwnDeleted;

        /// <summary>GeoChat received on any port (cTab messages ArmaTAK forwards).</summary>
        public readonly ChatLog Chat = new ChatLog();

        /// <summary>The player's ACRE2 radios, from ArmaTAK's radio bridge.</summary>
        public readonly RadioState Radio = new RadioState();

        /// <summary>The player's MPU-5 / Wave Relay, from ArmaTAK (Radios > WaveRelay).</summary>
        public readonly WaveRelayState WaveRelay = new WaveRelayState();

        /// <summary>Emergency alerts (911, troops in contact ...) other users raised (v0.9.32).</summary>
        public readonly EmergencyBoard Emergencies = new EmergencyBoard();

        /// <summary>ArmaTAK's TAK Server account for this player's side or Zeus slot (y-a-t-s).</summary>
        public event Action<CotEvent> TakServerAccount;

        DateTime _newMinute = DateTime.MinValue; int _newCount;

        public void Apply(CotEvent ev, FeedRole source)
        {
            if (ev.Type == "y-a-t-s") { AppLog.Info("TAK Server account offered by ArmaTAK (" + source + ")"); TakServerAccount?.Invoke(ev); return; }
            if (ev.IsChat) { AppLog.Info($"Chat in: from {ev.Callsign ?? ev.Uid}"); Chat.AddIncoming(ev); return; }
            if (ev.Type == "y-a-r-w" || ev.Type == "y-a-r-m") { WaveRelay.Apply(ev); return; } // Radios > WaveRelay (MPU-5)
            if (ev.Type.StartsWith("y-a-r-")) { Radio.Apply(ev); return; }   // ArmaTAK radio bridge (Radios > Harris)
            // Emergencies (ATAK b-a-o-*): a banner and a map highlight, not a marker.
            if (Emergency.IsEmergency(ev) || ev.Type == Emergency.CancelType) { Emergencies.Apply(ev); Changed?.Invoke(); return; }
            if (ev.IsDelete && Emergencies.Remove(ev.DeleteTarget)) { Changed?.Invoke(); return; }
            string ownDeleted = null, logLine = null;
            lock (_lock)
            {
                if (ev.IsDelete)
                {
                    if (ev.DeleteTarget != null && _tracks.TryGetValue(ev.DeleteTarget, out var gone))
                    {
                        _tracks.Remove(ev.DeleteTarget);
                        if (OwnPackage != null && gone.Package == OwnPackage) ownDeleted = ev.DeleteTarget;
                        logLine = $"Deleted by sender: {gone.Event?.Callsign} ({gone.Event?.Type}, uid {ev.DeleteTarget})";
                    }
                    else logLine = $"Delete for something not on the map: uid {ev.DeleteTarget}";
                    Version++;
                }
                else if (OwnPackage != null && _tracks.TryGetValue(ev.Uid, out var mine) && mine.Package == OwnPackage)
                {
                    return; // an echo of a marker made here: ours stays as it is
                }
                else
                {
                    var now = DateTime.UtcNow;
                    // Use the sender's intended lifetime (stale - time) from the moment of receipt, so a
                    // clock difference between Arma's PC and this one doesn't expire contacts early.
                    TimeSpan life = TimeSpan.FromMinutes(5);
                    if (ev.Stale > DateTime.MinValue && ev.Time > DateTime.MinValue && ev.Stale > ev.Time)
                        life = ev.Stale - ev.Time;
                    if (life > TimeSpan.FromHours(24)) life = TimeSpan.FromHours(24);

                    if (!_tracks.TryGetValue(ev.Uid, out var t))
                    {
                        // Security review S10: at most MaxTracks live contacts; a flood of new uids pushes out the
                        // oldest live ones (never our own position or data-package items).
                        if (_tracks.Count >= MaxTracks)
                        {
                            var oldest = _tracks.Where(kv => kv.Key != SelfUid && kv.Value.Package == null)
                                .OrderBy(kv => kv.Value.ReceivedUtc).Take(_tracks.Count - MaxTracks + MaxTracks / 10).Select(kv => kv.Key).ToList();
                            foreach (var k in oldest) _tracks.Remove(k);
                        }
                        t = new Track();
                        _tracks[ev.Uid] = t;
                        // At most 100 new items a minute are listed one by one (a flood or a big mission would fill the log).
                        if (DateTime.UtcNow - _newMinute > TimeSpan.FromMinutes(1))
                        {
                            if (_newCount > 100) logLine = $"… and {_newCount - 100} more new items in that minute (not listed). ";
                            _newMinute = DateTime.UtcNow; _newCount = 0;
                        }
                        if (++_newCount <= 100) logLine += $"New on the map: {ev.Callsign} ({ev.Type}, uid {ev.Uid}, {(source == FeedRole.Self ? "own position" : "team feed")})";
                    }
                    bool moved = t.Event == null || Math.Abs(t.Event.Lat - ev.Lat) > 1e-7 || Math.Abs(t.Event.Lon - ev.Lon) > 1e-7;
                    t.Event = ev;
                    t.ReceivedUtc = now;
                    // Rob (v0.9.23): marks never go stale, only users/units whose source stops sending do.
                    // A mark stays until it is deleted (t-x-d-d), cleared, or its data package/mission is removed.
                    t.ExpiresUtc = source == FeedRole.Self || ev.IsLive ? now + life : DateTime.MaxValue;
                    t.Source = source;
                    t.Package = null;
                    if (moved && !ev.IsDrawing && ev.Type.StartsWith("a-"))
                    {
                        t.Trail.Add(new GeoPoint(ev.Lat, ev.Lon));
                        if (t.Trail.Count > TrailLength) t.Trail.RemoveAt(0);
                    }
                    if (source == FeedRole.Self) SelfUid = ev.Uid;
                    if (source == FeedRole.Self && !string.IsNullOrEmpty(ev.World)) World = ev.World;
                    Version++;
                }
            }
            if (logLine != null) AppLog.Info(logLine);
            if (ownDeleted != null) OwnDeleted?.Invoke(ownDeleted);
            Changed?.Invoke();
        }

        /// <summary>Removes expired tracks; returns true if anything changed.</summary>
        public bool Expire()
        {
            lock (_lock)
            {
                var now = DateTime.UtcNow;
                var dead = _tracks.Where(kv => kv.Value.ExpiresUtc < now).Select(kv => kv.Key).ToList();
                if (dead.Count > 0)
                    AppLog.Info($"Went stale ({dead.Count}): " + string.Join(", ", dead.Take(10).Select(k => _tracks[k].Event?.Callsign ?? k)) + (dead.Count > 10 ? ", …" : ""));
                foreach (var k in dead) _tracks.Remove(k);
                if (dead.Count > 0) Version++;
                return dead.Count > 0;
            }
        }

        /// <summary>Removes live tracks; imported data package items stay.</summary>
        public void Clear()
        {
            lock (_lock)
            {
                foreach (var k in _tracks.Where(kv => kv.Value.Package == null).Select(kv => kv.Key).ToList()) _tracks.Remove(k);
                SelfUid = null; Version++;
            }
            Changed?.Invoke();
        }

        /// <summary>Adds a data package's items. They don't go stale; they stay until the package is removed.</summary>
        public void ApplyPackage(string packageUid, IEnumerable<CotEvent> events)
        {
            lock (_lock)
            {
                var now = DateTime.UtcNow;
                foreach (var ev in events)
                    _tracks[ev.Uid] = new Track { Event = ev, ReceivedUtc = now, ExpiresUtc = DateTime.MaxValue, Source = FeedRole.Team, Package = packageUid };
                Version++;
            }
            Changed?.Invoke();
        }

        /// <summary>
        /// The contents of a TAK Server Data Sync mission: kept until removed from the mission (no expiry), replacing
        /// what the mission held before. Markers made on this tablet stay ours.
        /// </summary>
        public void ApplyMission(string mission, IEnumerable<CotEvent> events)
        {
            string pkg = "mission:" + mission;
            lock (_lock)
            {
                var now = DateTime.UtcNow;
                var keep = new HashSet<string>();
                foreach (var ev in events)
                {
                    if (string.IsNullOrEmpty(ev.Uid) || ev.Uid == SelfUid) continue;
                    if (_tracks.TryGetValue(ev.Uid, out var t) && OwnPackage != null && t.Package == OwnPackage) continue;
                    keep.Add(ev.Uid);
                    _tracks[ev.Uid] = new Track { Event = ev, ReceivedUtc = now, ExpiresUtc = DateTime.MaxValue, Source = FeedRole.Team, Package = pkg };
                }
                foreach (var k in _tracks.Where(kv => kv.Value.Package == pkg && !keep.Contains(kv.Key)).Select(kv => kv.Key).ToList()) _tracks.Remove(k);
                Version++;
            }
            Changed?.Invoke();
        }

        public void Remove(string uid)
        {
            lock (_lock) { _tracks.Remove(uid); Version++; }
            Changed?.Invoke();
        }

        public void RemovePackage(string packageUid)
        {
            lock (_lock)
            {
                foreach (var k in _tracks.Where(kv => kv.Value.Package == packageUid).Select(kv => kv.Key).ToList()) _tracks.Remove(k);
                Version++;
            }
            Changed?.Invoke();
        }

        public List<Track> Snapshot()
        {
            lock (_lock) return _tracks.Values.Select(t => new Track
            {
                Event = t.Event, ReceivedUtc = t.ReceivedUtc, ExpiresUtc = t.ExpiresUtc, Source = t.Source, Package = t.Package,
            }.WithTrail(t.Trail)).ToList();
        }

        public Track Self
        {
            get
            {
                lock (_lock)
                    return SelfUid != null && _tracks.TryGetValue(SelfUid, out var t) ? t : null;
            }
        }
    }

    static class TrackExtensions
    {
        public static Track WithTrail(this Track t, List<GeoPoint> trail) { t.Trail.AddRange(trail); return t; }
    }
}
