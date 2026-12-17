using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net.Sockets;
using System.Security;
using System.Text;

namespace ArmaTakMap
{
    /// <summary>
    /// CoT this app sends back into Arma through ArmaTAK. ArmaTAK's "TAK chat input port" (17013 by default,
    /// UDP and TCP) accepts GeoChat, which it delivers to cTab, and shared markers, which it draws on the Arma
    /// map. It ignores anything whose remarks source starts with "ARMATAK.", anything carrying &lt;takv&gt;
    /// (device positions), and chat without text, so these messages avoid all three.
    /// </summary>
    public static class CotWriter
    {
        /// <summary>
        /// How long the marks TABTAK sends (markers, shapes, 9-lines) stay up on other TAK clients: a year, so they
        /// never go stale and only disappear when deleted (Rob, v0.9.23). Only positions go stale.
        /// </summary>
        public static readonly TimeSpan MarkLife = TimeSpan.FromDays(365);

        public const string AllChatRooms = "All Chat Rooms";

        static string T(DateTime t) => t.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ss.fffZ", CultureInfo.InvariantCulture);
        static string N(double v) => v.ToString("0.0000000", CultureInfo.InvariantCulture);
        static string X(string s) => SecurityElement.Escape(s ?? "");

        /// <summary>
        /// A GeoChat message in the ATAK/WinTAK layout. chatId is "All Chat Rooms" or the UID of the
        /// contact it is for; chatroom is the room name or that contact's callsign.
        /// </summary>
        public static string GeoChat(string senderUid, string senderCallsign, string chatId, string chatroom, string text,
            double lat, double lon, out string messageId)
        {
            var now = DateTime.UtcNow;
            messageId = Guid.NewGuid().ToString();
            string room = string.IsNullOrEmpty(chatroom) ? AllChatRooms : chatroom;
            string id = string.IsNullOrEmpty(chatId) ? AllChatRooms : chatId;
            string uid = $"GeoChat.{senderUid}.{id.Replace(' ', '_')}.{messageId}";
            return "<?xml version=\"1.0\" encoding=\"UTF-8\"?>" +
                $"<event version=\"2.0\" uid=\"{X(uid)}\" type=\"b-t-f\" time=\"{T(now)}\" start=\"{T(now)}\" stale=\"{T(now.AddDays(1))}\" how=\"h-g-i-g-o\">" +
                $"<point lat=\"{N(lat)}\" lon=\"{N(lon)}\" hae=\"9999999.0\" ce=\"9999999.0\" le=\"9999999.0\"/>" +
                "<detail>" +
                $"<__chat parent=\"RootContactGroup\" groupOwner=\"false\" messageId=\"{messageId}\" chatroom=\"{X(room)}\" id=\"{X(id)}\" senderCallsign=\"{X(senderCallsign)}\">" +
                $"<chatgrp uid0=\"{X(senderUid)}\" uid1=\"{X(id)}\" id=\"{X(id)}\"/></__chat>" +
                $"<link uid=\"{X(senderUid)}\" type=\"a-f-G-U-C\" relation=\"p-p\"/>" +
                $"<remarks source=\"TABTAK.{X(senderUid)}\" to=\"{X(id)}\" time=\"{T(now)}\">{X(text)}</remarks>" +
                "</detail></event>";
        }

        /// <summary>A shared spot marker (or a friendly/hostile point when type starts "a-").</summary>
        public static string Marker(CotEvent m)
        {
            var now = DateTime.UtcNow;
            string colour = m.StrokeArgb.HasValue ? m.StrokeArgb.Value.ToString(CultureInfo.InvariantCulture) : "-65536";
            return "<?xml version=\"1.0\" encoding=\"UTF-8\"?>" +
                $"<event version=\"2.0\" uid=\"{X(m.Uid)}\" type=\"{X(m.Type)}\" time=\"{T(now)}\" start=\"{T(now)}\" stale=\"{T(now + CotWriter.MarkLife)}\" how=\"h-g-i-g-o\">" +
                $"<point lat=\"{N(m.Lat)}\" lon=\"{N(m.Lon)}\" hae=\"9999999.0\" ce=\"9999999.0\" le=\"9999999.0\"/>" +
                "<detail>" +
                $"<contact callsign=\"{X(m.Callsign)}\"/>" +
                $"<color argb=\"{colour}\"/><strokeColor value=\"{colour}\"/>" +
                (string.IsNullOrEmpty(m.IconsetPath) ? "" : $"<usericon iconsetpath=\"{X(m.IconsetPath)}\"/>") +
                (string.IsNullOrEmpty(m.ArmaMarker) ? "" : $"<__armatak marker=\"{X(m.ArmaMarker)}\"/>") +
                "<archive/><__tabtak/>" +
                $"<remarks>{X(m.Remarks)}</remarks>" +
                "</detail></event>";
        }

        /// <summary>A marker, or a drawing (circle, ellipse, rectangle, polyline) in ATAK's form.</summary>
        public static string For(CotEvent e) => e.IsDrawing ? CotShapes.Shape(e) : e.NineLine != null ? NineLine.TargetCot(e) : e.Medevac != null ? Medevac.Cot(e) : Marker(e);

        public static string Delete(string targetUid, string targetType)
        {
            var now = DateTime.UtcNow;
            return "<?xml version=\"1.0\" encoding=\"UTF-8\"?>" +
                $"<event version=\"2.0\" uid=\"{X(Guid.NewGuid().ToString())}\" type=\"t-x-d-d\" time=\"{T(now)}\" start=\"{T(now)}\" stale=\"{T(now.AddMinutes(1))}\" how=\"h-g-i-g-o\">" +
                "<point lat=\"0\" lon=\"0\" hae=\"9999999.0\" ce=\"9999999.0\" le=\"9999999.0\"/>" +
                $"<detail><link uid=\"{X(targetUid)}\" relation=\"none\" type=\"{X(targetType)}\"/><__forcedelete/><__tabtak/></detail></event>";
        }

        /// <summary>Sends one CoT document to ArmaTAK's chat input port over UDP. Returns null or an error.</summary>
        /// <summary>
        /// Tells ArmaTAK whether this tablet is on a TAK Server (y-a-t-l). While it is, ArmaTAK's in-Arma chat and
        /// marker relays leave out messages between two players who are both on the TAK Server: it carries them.
        /// </summary>
        public static string TakLinkStatus(bool linked, string selfUid)
        {
            var now = DateTime.UtcNow;
            return "<?xml version=\"1.0\" encoding=\"UTF-8\"?>" +
                $"<event version=\"2.0\" uid=\"TABTAK-TAKLINK\" type=\"y-a-t-l\" time=\"{T(now)}\" start=\"{T(now)}\" stale=\"{T(now.AddSeconds(90))}\" how=\"m-g\">" +
                "<point lat=\"0\" lon=\"0\" hae=\"9999999.0\" ce=\"9999999.0\" le=\"9999999.0\"/>" +
                $"<detail><__takserver linked=\"{(linked ? "true" : "false")}\" uid=\"{X(selfUid ?? "")}\"/><__tabtak/></detail></event>";
        }

        static readonly System.Text.RegularExpressions.Regex Attr = new System.Text.RegularExpressions.Regex("\\b(type|uid|callsign)=\"([^\"]{0,80})\"");

        /// <summary>"type a-h-G uid X callsign Y" for the log (first of each; never message text).</summary>
        static string Describe(string xml)
        {
            var seen = new Dictionary<string, string>();
            foreach (System.Text.RegularExpressions.Match m in Attr.Matches(xml ?? ""))
                if (!seen.ContainsKey(m.Groups[1].Value)) seen[m.Groups[1].Value] = m.Groups[2].Value;
            return seen.Count == 0 ? (xml ?? "").Length + " bytes" : string.Join(" ", seen.Select(kv => kv.Key + " " + kv.Value));
        }

        public static string Send(string host, int port, string xml)
        {
            try
            {
                using (var u = new UdpClient())
                {
                    var bytes = Encoding.UTF8.GetBytes(xml);
                    u.Send(bytes, bytes.Length, host, port);
                }
                AppLog.Info($"Sent to {host}:{port}: {Describe(xml)}");
                return null;
            }
            catch (Exception ex) { AppLog.Error($"Not sent to {host}:{port}: {Describe(xml)}", ex); return ex.Message; }
        }
    }

    public static class CotShapes
    {
        static string N(double v) => v.ToString("0.0000000", CultureInfo.InvariantCulture);
        static string M(double v) => v.ToString("0.0#", CultureInfo.InvariantCulture);
        static string T(DateTime t) => t.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ss.fffZ", CultureInfo.InvariantCulture);
        static string X(string s) => System.Security.SecurityElement.Escape(s ?? "");

        /// <summary>
        /// A drawing in ATAK's form: &lt;shape&gt;&lt;ellipse major minor angle/&gt; (semi-axes in metres, angle the
        /// bearing of the major axis) for circles and ellipses, &lt;link point="lat,lon"/&gt; per vertex for the
        /// rest, with stroke and fill colours, the name in &lt;contact callsign&gt;, &lt;archive/&gt; and labels on.
        /// </summary>
        public static string Shape(CotEvent ev)
        {
            var now = DateTime.UtcNow;
            int stroke = ev.StrokeArgb ?? unchecked((int)0xFFFF0000);
            int fill = ev.FillArgb ?? (stroke & 0x00FFFFFF);
            var sb = new StringBuilder();
            sb.Append("<?xml version=\"1.0\" encoding=\"UTF-8\"?>");
            sb.Append($"<event version=\"2.0\" uid=\"{X(ev.Uid)}\" type=\"{X(ev.Type)}\" time=\"{T(now)}\" start=\"{T(now)}\" stale=\"{T(now + CotWriter.MarkLife)}\" how=\"h-e\">");
            sb.Append($"<point lat=\"{N(ev.Lat)}\" lon=\"{N(ev.Lon)}\" hae=\"9999999.0\" ce=\"9999999.0\" le=\"9999999.0\"/>");
            sb.Append("<detail>");
            if (ev.HasEllipse)
                sb.Append($"<shape><ellipse major=\"{M(ev.EllipseMajor)}\" minor=\"{M(ev.EllipseMinor)}\" angle=\"{M(ev.EllipseAngle)}\"/></shape>");
            else
                foreach (var p in ev.Points) sb.Append($"<link point=\"{N(p.Lat)},{N(p.Lon)}\"/>");
            sb.Append($"<strokeColor value=\"{stroke.ToString(CultureInfo.InvariantCulture)}\"/><strokeWeight value=\"3.0\"/>");
            sb.Append($"<fillColor value=\"{fill.ToString(CultureInfo.InvariantCulture)}\"/>");
            sb.Append($"<contact callsign=\"{X(ev.Callsign)}\"/>");
            sb.Append($"<remarks>{X(ev.Remarks)}</remarks><archive/><labels_on value=\"true\"/><__tabtak/>");
            sb.Append("</detail></event>");
            return sb.ToString();
        }
    }

    public class ChatMessage
    {
        public string Conversation;   // "All Chat Rooms" or the other party's UID
        public string From, Text, Id;
        public DateTime Time;
        public bool Outgoing;
    }

    /// <summary>Chat history by conversation, newest last. Thread-safe.</summary>
    public class ChatLog
    {
        readonly object _lock = new object();
        readonly List<ChatMessage> _all = new List<ChatMessage>();
        readonly HashSet<string> _ids = new HashSet<string>();
        readonly Dictionary<string, string> _titles = new Dictionary<string, string>();
        readonly Dictionary<string, int> _unread = new Dictionary<string, int>();
        public int Version { get; private set; }
        public event Action<ChatMessage> Received;

        /// <summary>Adds a received GeoChat event. Duplicates (same message id) are dropped.</summary>
        public bool AddIncoming(CotEvent ev)
        {
            if (string.IsNullOrWhiteSpace(ev.Remarks)) return false;
            string conv = string.IsNullOrEmpty(ev.ChatId) || ev.ChatId == CotWriter.AllChatRooms ? CotWriter.AllChatRooms : ev.ChatId;
            var m = new ChatMessage
            {
                Conversation = conv, From = ev.ChatSender ?? ev.Callsign ?? "?", Text = ev.Remarks,
                Id = ev.MessageId ?? ev.Uid, Time = DateTime.Now,
            };
            lock (_lock)
            {
                if (!string.IsNullOrEmpty(m.Id)) { if (!_ids.Add(m.Id)) return false; _idOrder.Enqueue(m.Id); }
                _all.Add(m);
                if (conv != CotWriter.AllChatRooms && !_titles.ContainsKey(conv)) _titles[conv] = string.IsNullOrEmpty(ev.ChatRoom) ? m.From : ev.ChatRoom;
                _unread[conv] = (_unread.TryGetValue(conv, out int n) ? n : 0) + 1;
                Trim();
                Version++;
            }
            Received?.Invoke(m);
            return true;
        }

        public void AddOutgoing(string conv, string title, string from, string text, string id)
        {
            lock (_lock)
            {
                _all.Add(new ChatMessage { Conversation = conv, From = from, Text = text, Id = id, Time = DateTime.Now, Outgoing = true });
                if (id != null) _ids.Add(id);
                if (conv != CotWriter.AllChatRooms && title != null) _titles[conv] = title;
                Trim();
                Version++;
            }
        }

        readonly Queue<string> _idOrder = new Queue<string>();

        /// <summary>Keeps the last 500 messages and the last 2,000 message ids (security review S10: a flood of unique
        /// ids must not grow memory forever).</summary>
        void Trim()
        {
            if (_all.Count > 500) _all.RemoveRange(0, _all.Count - 500);
            while (_idOrder.Count > 2000) _ids.Remove(_idOrder.Dequeue());
            if (_titles.Count > 500)
                foreach (var k in _titles.Keys.Where(k => !_all.Any(m => m.Conversation == k)).ToList()) _titles.Remove(k);
        }

        public List<ChatMessage> Messages(string conv) { lock (_lock) return _all.Where(m => m.Conversation == conv).ToList(); }

        /// <summary>Conversations, All Chat Rooms first, then the most recent.</summary>
        public List<(string id, string title, int unread, ChatMessage last)> Conversations()
        {
            lock (_lock)
            {
                var ids = new List<string> { CotWriter.AllChatRooms };
                ids.AddRange(_all.Select(m => m.Conversation).Where(c => c != CotWriter.AllChatRooms).Distinct().Reverse());
                return ids.Distinct().Select(c => (c, Title(c), _unread.TryGetValue(c, out int n) ? n : 0, _all.LastOrDefault(m => m.Conversation == c))).ToList();
            }
        }

        public string Title(string conv)
        {
            lock (_lock) return conv == CotWriter.AllChatRooms ? CotWriter.AllChatRooms : _titles.TryGetValue(conv, out var t) ? t : conv;
        }

        public void SetTitle(string conv, string title) { lock (_lock) if (!_titles.ContainsKey(conv)) _titles[conv] = title; }

        public int Unread { get { lock (_lock) return _unread.Values.Sum(); } }

        public void MarkRead(string conv) { lock (_lock) if (_unread.Remove(conv)) Version++; }
    }

    /// <summary>One of the player's ACRE2 radios, as ArmaTAK's radio bridge reports it.</summary>
    public class RadioInfo
    {
        public string Id = "", Base = "", Name = "", Label = "", TxMhz = "", RxMhz = "", Ear = "CENTER", Source = "";
        public string[] Sources = new string[0];
        /// <summary>1 on, 0 off, -1 unknown.</summary>
        public int On = -1;
        /// <summary>Current channel (1..Channels), or -1 for a radio tuned without channel numbers (PRC-77).</summary>
        public int Channel, Channels;
        public double Volume = 1;
        /// <summary>"ACRE_PRC152_ID_12" -> 12, to tell two radios of one type apart.</summary>
        public string Number { get { int i = Id.LastIndexOf('_'); return i >= 0 ? Id.Substring(i + 1) : ""; } }
        /// <summary>A short name for a tab: "PRC-152 #12".</summary>
        public string Short
        {
            get
            {
                string b = Base.StartsWith("ACRE_") ? Base.Substring(5) : Base;
                if (b.StartsWith("PRC")) b = "PRC-" + b.Substring(3);
                return b + " #" + Number;
            }
        }
    }

    public class RadioChannel { public int N; public string Label = "", TxMhz = "", RxMhz = ""; }

    /// <summary>
    /// The player's ACRE2 radios (Radios > Harris), from ArmaTAK's radio bridge: y-a-r-s carries the state,
    /// y-a-r-l one radio's channel list. Commands go back as y-a-r-c to ArmaTAK's chat input port. Thread-safe.
    /// </summary>
    public class RadioState
    {
        readonly object _lock = new object();
        readonly Dictionary<string, List<RadioChannel>> _channels = new Dictionary<string, List<RadioChannel>>();
        public bool Received { get; private set; }
        public bool Acre { get; private set; }
        public bool Transmitting { get; private set; }
        public string Active { get; private set; } = "";
        public string[] Ptt { get; private set; } = new string[0];
        public string Ack { get; private set; } = "";
        public string Error { get; private set; } = "";
        public DateTime ReceivedUtc { get; private set; }
        public List<RadioInfo> Radios { get; private set; } = new List<RadioInfo>();
        public int Version { get; private set; }
        public event Action Changed;
        int _seq;

        public void Apply(CotEvent ev)
        {
            var d = ev.Detail;
            if (d == null) return;
            lock (_lock)
            {
                var st = d.Element("__tabtak_radio");
                if (ev.Type == "y-a-r-s" && st != null)
                {
                    Received = true; ReceivedUtc = DateTime.UtcNow;
                    Acre = (string)st.Attribute("acre") == "1";
                    Transmitting = (string)st.Attribute("tx") == "1";
                    Active = (string)st.Attribute("active") ?? "";
                    Ptt = ((string)st.Attribute("ptt") ?? "").Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries);
                    Ack = (string)st.Attribute("ack") ?? "";
                    Error = (string)st.Attribute("error") ?? "";
                    Radios = st.Elements("radio").Select(r => new RadioInfo
                    {
                        Id = (string)r.Attribute("id") ?? "", Base = (string)r.Attribute("base") ?? "", Name = (string)r.Attribute("name") ?? "",
                        On = I(r, "on", -1), Channel = I(r, "ch", 0), Channels = I(r, "chs", 0),
                        Label = (string)r.Attribute("label") ?? "", TxMhz = (string)r.Attribute("txf") ?? "", RxMhz = (string)r.Attribute("rxf") ?? "",
                        Volume = D(r, "vol", 1), Ear = (string)r.Attribute("ear") ?? "CENTER", Source = (string)r.Attribute("src") ?? "",
                        Sources = ((string)r.Attribute("srcs") ?? "").Split(new[] { '|' }, StringSplitOptions.RemoveEmptyEntries),
                    }).Where(r => r.Id.Length > 0 && r.Base.IndexOf("MPU5", StringComparison.OrdinalIgnoreCase) < 0).ToList(); // MPU-5 has its own WaveRelay page
                    Version++;
                }
                var cl = d.Element("__tabtak_radio_channels");
                if (ev.Type == "y-a-r-l" && cl != null)
                {
                    _channels[(string)cl.Attribute("radio") ?? ""] = cl.Elements("ch").Select(c => new RadioChannel
                    {
                        N = I(c, "n", 0), Label = (string)c.Attribute("label") ?? "", TxMhz = (string)c.Attribute("txf") ?? "", RxMhz = (string)c.Attribute("rxf") ?? "",
                    }).Where(c => c.N > 0).ToList();
                    Version++;
                }
            }
            Changed?.Invoke();
        }

        static int I(System.Xml.Linq.XElement e, string a, int def) => int.TryParse((string)e.Attribute(a), NumberStyles.Integer, CultureInfo.InvariantCulture, out int v) ? v : def;
        static double D(System.Xml.Linq.XElement e, string a, double def) => double.TryParse((string)e.Attribute(a), NumberStyles.Float, CultureInfo.InvariantCulture, out double v) ? v : def;

        public List<RadioChannel> Channels(string radio) { lock (_lock) return _channels.TryGetValue(radio, out var l) ? l : null; }
        /// <summary>Alternate PTT key (1-3) the radio is on, or 0.</summary>
        public int PttSlot(string radio) { int i = Array.IndexOf(Ptt, radio); return i >= 0 && i < 3 ? i + 1 : 0; }

        /// <summary>A command for ArmaTAK (see the bridge's fnc_onRadioCommand). Returns the CoT to send.</summary>
        public string Command(string cmd, string radio, string value)
        {
            int seq = System.Threading.Interlocked.Increment(ref _seq);
            var now = DateTime.UtcNow;
            string T(DateTime t) => t.ToString("yyyy-MM-ddTHH:mm:ss.fffZ", CultureInfo.InvariantCulture);
            string X(string v) => SecurityElement.Escape(v ?? "");
            return $"<?xml version=\"1.0\" encoding=\"UTF-8\"?><event version=\"2.0\" uid=\"TABTAK.radio.{seq}\" type=\"y-a-r-c\" how=\"h-e\" time=\"{T(now)}\" start=\"{T(now)}\" stale=\"{T(now.AddSeconds(30))}\">" +
                   "<point lat=\"0\" lon=\"0\" hae=\"9999999.0\" ce=\"9999999.0\" le=\"9999999.0\"/>" +
                   $"<detail><__tabtak_radio_cmd cmd=\"{X(cmd)}\" radio=\"{X(radio)}\" value=\"{X(value)}\" seq=\"{seq}\"/></detail></event>";
        }
    }

    public class WaveRelayMonitor { public int Tg; public string Ear = "BOTH"; public double Volume = 1; }

    public class WaveRelayNode
    {
        public string Id = "", Name = "", Kind = "player", Status = "";
        public double Lat, Lon, Mbps, DistanceM;
        public int Hops = -1, Quality, Tg;
        public bool Gateway;
        public bool Reachable => Hops >= 0;
    }

    /// <summary>
    /// The player's MPU-5 / Wave Relay (Radios > WaveRelay), from ArmaTAK: y-a-r-w carries the state (bank, TX1-TX4
    /// talkgroups, monitored talkgroups with ear and volume, gateway), y-a-r-m the simulated mesh. Commands go back
    /// as y-a-r-c "wr*" commands (see ArmaTAK's fnc_wr_command). The Wave Relay itself is Cole's (Iceman ATAK
    /// Enhancements): his when his mod's Wave Relay is loaded, ArmaTAK's fork of it otherwise. Thread-safe.
    /// </summary>
    public class WaveRelayState
    {
        readonly object _lock = new object();
        public bool Received { get; private set; }
        public DateTime ReceivedUtc { get; private set; }
        /// <summary>"iceman" (Cole's Wave Relay drives the radio), "armatak" (ArmaTAK's fork), "" (no MPU-5 radio mod).</summary>
        public string Mode { get; private set; } = "";
        public string Build { get; private set; } = "";
        public bool HasRadio { get; private set; }
        public string RadioId { get; private set; } = "";
        public string Bank { get; private set; } = "32.0";
        public int ActiveTg { get; private set; } = 1;
        /// <summary>The TX slot (1-4) being keyed, or -1.</summary>
        public int ActiveSlot { get; private set; } = -1;
        /// <summary>Talkgroup on TX1..TX4 (0 = empty).</summary>
        public int[] Tx { get; private set; } = new int[4];
        public bool Gateway { get; private set; }
        public bool Transmitting { get; private set; }
        public int Nodes { get; private set; }
        public string[] Banks { get; private set; } = new string[0];
        public List<WaveRelayMonitor> Monitors { get; private set; } = new List<WaveRelayMonitor>();
        public string Ack { get; private set; } = "";
        public string Error { get; private set; } = "";
        public List<WaveRelayNode> Mesh { get; private set; } = new List<WaveRelayNode>();
        public DateTime MeshUtc { get; private set; }
        public int Version { get; private set; }
        public event Action Changed;

        public void Apply(CotEvent ev)
        {
            var d = ev.Detail;
            if (d == null) return;
            lock (_lock)
            {
                var st = d.Element("__tabtak_wr");
                if (ev.Type == "y-a-r-w" && st != null)
                {
                    Received = true; ReceivedUtc = DateTime.UtcNow;
                    Mode = (string)st.Attribute("mode") ?? "";
                    Build = (string)st.Attribute("build") ?? "";
                    HasRadio = (string)st.Attribute("radio") == "1";
                    RadioId = (string)st.Attribute("id") ?? "";
                    Bank = (string)st.Attribute("bank") ?? "32.0";
                    ActiveTg = I(st, "active", 1);
                    ActiveSlot = I(st, "slot", -1);
                    var tx = ((string)st.Attribute("tx") ?? "").Split(',');
                    var slots = new int[4];
                    for (int s = 0; s < 4 && s < tx.Length; s++)
                        if (int.TryParse(tx[s], NumberStyles.Integer, CultureInfo.InvariantCulture, out int tg) && tg >= 1 && tg <= 16) slots[s] = tg;
                    Tx = slots;
                    Gateway = (string)st.Attribute("gw") == "1";
                    Transmitting = (string)st.Attribute("txing") == "1";
                    Nodes = I(st, "nodes", 0);
                    Banks = ((string)st.Attribute("banks") ?? "").Split(new[] { '|' }, StringSplitOptions.RemoveEmptyEntries);
                    Ack = (string)st.Attribute("ack") ?? "";
                    Error = (string)st.Attribute("error") ?? "";
                    Monitors = st.Elements("mon").Select(m => new WaveRelayMonitor
                    {
                        Tg = I(m, "tg", 0), Ear = (string)m.Attribute("ear") ?? "BOTH", Volume = Math.Max(0, Math.Min(1, D(m, "vol", 1))),
                    }).Where(m => m.Tg >= 1 && m.Tg <= 16).Take(16).ToList();
                    Version++;
                }
                var mesh = d.Element("__tabtak_wr_mesh");
                if (ev.Type == "y-a-r-m" && mesh != null)
                {
                    Mesh = mesh.Elements("node").Take(128).Select(n => new WaveRelayNode
                    {
                        Id = (string)n.Attribute("id") ?? "", Name = (string)n.Attribute("name") ?? "", Kind = (string)n.Attribute("kind") ?? "player",
                        Status = (string)n.Attribute("status") ?? "", Lat = D(n, "lat", 0), Lon = D(n, "lon", 0), Mbps = D(n, "mbps", 0),
                        DistanceM = D(n, "dist", 0), Hops = I(n, "hops", -1), Quality = I(n, "q", 0), Tg = I(n, "tg", 0), Gateway = (string)n.Attribute("gw") == "1",
                    }).ToList();
                    MeshUtc = DateTime.UtcNow;
                    Version++;
                }
            }
            Changed?.Invoke();
        }

        static int I(System.Xml.Linq.XElement e, string a, int def) => int.TryParse((string)e.Attribute(a), NumberStyles.Integer, CultureInfo.InvariantCulture, out int v) ? v : def;
        static double D(System.Xml.Linq.XElement e, string a, double def) => double.TryParse((string)e.Attribute(a), NumberStyles.Float, CultureInfo.InvariantCulture, out double v) && !double.IsNaN(v) && !double.IsInfinity(v) ? v : def;

        public WaveRelayMonitor Monitor(int tg) { lock (_lock) return Monitors.FirstOrDefault(m => m.Tg == tg); }
        /// <summary>The TX slot (1-4) a talkgroup is on, or 0.</summary>
        public int SlotOf(int tg) { int i = Array.IndexOf(Tx, tg); return tg > 0 && i >= 0 ? i + 1 : 0; }
    }
}

