using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Security;

namespace ArmaTakMap
{
    /// <summary>
    /// Emergency alerts in ATAK's own CoT form (v0.9.32, Rob: "Add the TIC alert button"), so ATAK, WinTAK, other
    /// TABTAKs and ArmaTAK's relay all read them. As ATAK's EmergencyManager writes them:
    /// <code>
    /// &lt;event uid="&lt;self uid&gt;-9-1-1" type="b-a-o-opn" how="h-g-i-g-o" stale="+10 s"&gt;&lt;point (own position)/&gt;
    ///   &lt;detail&gt;&lt;link uid="&lt;self uid&gt;" type="&lt;own type&gt;" relation="p-p"/&gt;&lt;contact callsign="&lt;callsign&gt;-Alert"/&gt;
    ///   &lt;emergency type="In Contact"&gt;&lt;callsign&gt;&lt;/emergency&gt;&lt;/detail&gt;&lt;/event&gt;
    /// </code>
    /// and a cancel with the same uid, type b-a-o-can and &lt;emergency cancel="true"&gt;&lt;callsign&gt;&lt;/emergency&gt;.
    /// The alert goes stale after 10 s, so the sender repeats it (TABTAK every 5 s) until it is cancelled.
    /// </summary>
    public static class Emergency
    {
        public class Kind
        {
            public string Code, Label, Description, CotType, Short;
        }

        /// <summary>The alerts TABTAK sends, TIC first. Description is ATAK's (EmergencyType), what &lt;emergency type&gt; carries.</summary>
        public static readonly Kind[] Kinds =
        {
            new Kind { Code = "tic", Label = "Troops in contact (TIC)", Short = "TROOPS IN CONTACT", Description = "In Contact", CotType = "b-a-o-opn" },
            new Kind { Code = "911", Label = "911 Alert (emergency)", Short = "911 ALERT", Description = "911 Alert", CotType = "b-a-o-tbl" },
            new Kind { Code = "bell", Label = "Ring the bell", Short = "RING THE BELL", Description = "Ring The Bell", CotType = "b-a-o-pan" },
        };

        public const string CancelType = "b-a-o-can";
        /// <summary>ATAK's emergency uid: the sender's uid with this on the end.</summary>
        public const string UidSuffix = "-9-1-1";
        /// <summary>How long one alert lives on other clients (ATAK: 10 s); TABTAK repeats it every RepeatSeconds.</summary>
        public static readonly TimeSpan Life = TimeSpan.FromSeconds(10);
        public const double RepeatSeconds = 5;
        /// <summary>An incoming alert with no update for this long is taken down (the sender left without cancelling).</summary>
        public static readonly TimeSpan Forget = TimeSpan.FromMinutes(5);

        public static Kind ByCode(string code) => Kinds.FirstOrDefault(k => k.Code == code);

        /// <summary>b-a-o-* (and b-a-g, ATAK's geo-fence breach) carrying an &lt;emergency&gt; detail.</summary>
        public static bool IsEmergency(CotEvent ev) =>
            ev != null && (ev.Type.StartsWith("b-a-o-") || ev.Type == "b-a-g") && ev.Detail?.Element("emergency") != null;

        public static bool IsCancel(CotEvent ev) =>
            ev.Type == CancelType || string.Equals((string)ev.Detail?.Element("emergency")?.Attribute("cancel"), "true", StringComparison.OrdinalIgnoreCase);

        /// <summary>What to call an alert of this CoT type / &lt;emergency type&gt;.</summary>
        public static string ShortName(string cotType, string description)
        {
            var k = Kinds.FirstOrDefault(x => x.CotType == cotType);
            if (k != null) return k.Short;
            if (cotType == "b-a-g") return "GEO-FENCE BREACHED";
            return string.IsNullOrWhiteSpace(description) ? "EMERGENCY" : description.Trim().ToUpperInvariant();
        }

        static string T(DateTime t) => t.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ss.fffZ", CultureInfo.InvariantCulture);
        static string N(double v) => v.ToString("0.0000000", CultureInfo.InvariantCulture);
        static string X(string s) => SecurityElement.Escape(s ?? "");

        static string Point(double lat, double lon, double hae)
            => $"<point lat=\"{N(lat)}\" lon=\"{N(lon)}\" hae=\"{(double.IsNaN(hae) ? "9999999.0" : hae.ToString("0.0", CultureInfo.InvariantCulture))}\" ce=\"9999999.0\" le=\"9999999.0\"/>";

        /// <summary>The alert, as ATAK sends it, at the sender's position.</summary>
        public static string AlertCot(Kind kind, string selfUid, string selfType, string callsign, double lat, double lon, double hae)
        {
            var now = DateTime.UtcNow;
            return "<?xml version=\"1.0\" encoding=\"UTF-8\"?>" +
                $"<event version=\"2.0\" uid=\"{X(selfUid + UidSuffix)}\" type=\"{kind.CotType}\" time=\"{T(now)}\" start=\"{T(now)}\" stale=\"{T(now + Life)}\" how=\"h-g-i-g-o\">" +
                Point(lat, lon, hae) +
                "<detail>" +
                $"<link uid=\"{X(selfUid)}\" type=\"{X(string.IsNullOrEmpty(selfType) ? "a-f-G-U-C" : selfType)}\" relation=\"p-p\"/>" +
                $"<contact callsign=\"{X(callsign)}-Alert\"/>" +
                $"<emergency type=\"{X(kind.Description)}\">{X(callsign)}</emergency>" +
                "<__tabtak/>" +
                "</detail></event>";
        }

        /// <summary>The cancel, as ATAK sends it (same uid, b-a-o-can, cancel="true").</summary>
        public static string CancelCot(string selfUid, string selfType, string callsign, double lat, double lon, double hae)
        {
            var now = DateTime.UtcNow;
            return "<?xml version=\"1.0\" encoding=\"UTF-8\"?>" +
                $"<event version=\"2.0\" uid=\"{X(selfUid + UidSuffix)}\" type=\"{CancelType}\" time=\"{T(now)}\" start=\"{T(now)}\" stale=\"{T(now + Life)}\" how=\"h-g-i-g-o\">" +
                Point(lat, lon, hae) +
                "<detail>" +
                $"<link uid=\"{X(selfUid)}\" type=\"{X(string.IsNullOrEmpty(selfType) ? "a-f-G-U-C" : selfType)}\" relation=\"p-p\"/>" +
                $"<emergency cancel=\"true\">{X(callsign)}</emergency>" +
                "<__tabtak/>" +
                "</detail></event>";
        }
    }

    /// <summary>An emergency someone else raised, shown until they cancel it (or stop sending for 5 minutes).</summary>
    public class EmergencyAlert
    {
        public string Uid, CotType, Description, Callsign, ParentUid;
        public double Lat, Lon;
        public DateTime FirstUtc, LastUtc;
        /// <summary>The user took the banner down here; the map highlight stays until it is cancelled.</summary>
        public bool Dismissed;
        public string Name => Emergency.ShortName(CotType, Description);
    }

    /// <summary>The emergencies on the air (thread-safe). Kept apart from the map's tracks: they are not markers.</summary>
    public class EmergencyBoard
    {
        readonly object _lock = new object();
        readonly Dictionary<string, EmergencyAlert> _alerts = new Dictionary<string, EmergencyAlert>();
        /// <summary>Our own alert's uid: copies of it coming back are not shown as someone else's.</summary>
        public Func<string> OwnUid = () => null;
        public int Version { get; private set; }
        /// <summary>A new alert arrived (not a repeat of one already up).</summary>
        public event Action<EmergencyAlert> Raised;
        /// <summary>An alert was cancelled by its sender.</summary>
        public event Action<EmergencyAlert> Cancelled;
        public const int MaxAlerts = 200;

        public void Apply(CotEvent ev)
        {
            if (ev == null || string.IsNullOrEmpty(ev.Uid) || ev.Uid == OwnUid()) return;
            var det = ev.Detail?.Element("emergency");
            string callsign = (det?.Value ?? "").Trim();
            if (callsign.Length == 0) callsign = (ev.Callsign ?? "").Replace("-Alert", "").Trim();
            if (callsign.Length == 0) callsign = ev.ParentUid ?? ev.Uid;
            if (callsign.Length > 60) callsign = callsign.Substring(0, 60);
            EmergencyAlert raised = null, cancelled = null;
            lock (_lock)
            {
                if (Emergency.IsCancel(ev))
                {
                    if (_alerts.TryGetValue(ev.Uid, out cancelled)) { _alerts.Remove(ev.Uid); Version++; }
                }
                else
                {
                    var now = DateTime.UtcNow;
                    if (!_alerts.TryGetValue(ev.Uid, out var a))
                    {
                        if (_alerts.Count >= MaxAlerts) return;   // a flood of made-up alerts can't grow without end
                        a = new EmergencyAlert { Uid = ev.Uid, FirstUtc = now };
                        _alerts[ev.Uid] = a;
                        raised = a;
                    }
                    else if (a.CotType != ev.Type) { raised = a; a.Dismissed = false; }   // changed kind (911 -> TIC): show again
                    a.CotType = ev.Type;
                    string d = ((string)det?.Attribute("type") ?? "").Trim();
                    a.Description = d.Length > 40 ? d.Substring(0, 40) : d;
                    a.Callsign = callsign;
                    a.ParentUid = ev.ParentUid;
                    if (!double.IsNaN(ev.Lat) && !double.IsNaN(ev.Lon) && Math.Abs(ev.Lat) <= 90 && Math.Abs(ev.Lon) <= 180) { a.Lat = ev.Lat; a.Lon = ev.Lon; }
                    a.LastUtc = now;
                    Version++;
                }
            }
            if (raised != null) { AppLog.Warn($"Emergency from {raised.Callsign}: {raised.Name} ({raised.CotType}, uid {raised.Uid})"); Raised?.Invoke(raised); }
            if (cancelled != null) { AppLog.Info($"Emergency cancelled by {cancelled.Callsign} (uid {cancelled.Uid})"); Cancelled?.Invoke(cancelled); }
        }

        /// <summary>A delete (t-x-d-d) for an alert's uid takes it down too.</summary>
        public bool Remove(string uid)
        {
            lock (_lock) { if (uid == null || !_alerts.Remove(uid)) return false; Version++; return true; }
        }

        public void Dismiss(string uid)
        {
            lock (_lock) if (uid != null && _alerts.TryGetValue(uid, out var a)) { a.Dismissed = true; Version++; }
        }

        /// <summary>Takes down alerts not heard from for Emergency.Forget. True if any went.</summary>
        public bool Expire()
        {
            lock (_lock)
            {
                var now = DateTime.UtcNow;
                var dead = _alerts.Where(kv => now - kv.Value.LastUtc > Emergency.Forget).Select(kv => kv.Key).ToList();
                foreach (var k in dead) { AppLog.Info($"Emergency from {_alerts[k].Callsign} taken down: nothing heard for {Emergency.Forget.TotalMinutes:0} min"); _alerts.Remove(k); }
                if (dead.Count > 0) Version++;
                return dead.Count > 0;
            }
        }

        public void Clear() { lock (_lock) { _alerts.Clear(); Version++; } }

        /// <summary>Copies, newest first.</summary>
        public List<EmergencyAlert> Snapshot()
        {
            lock (_lock) return _alerts.Values.OrderByDescending(a => a.FirstUtc).Select(a => (EmergencyAlert)a.MemberwiseCloneAlert()).ToList();
        }
    }

    static class EmergencyAlertExtensions
    {
        public static EmergencyAlert MemberwiseCloneAlert(this EmergencyAlert a) => new EmergencyAlert
        {
            Uid = a.Uid, CotType = a.CotType, Description = a.Description, Callsign = a.Callsign, ParentUid = a.ParentUid,
            Lat = a.Lat, Lon = a.Lon, FirstUtc = a.FirstUtc, LastUtc = a.LastUtc, Dismissed = a.Dismissed,
        };
    }
}
