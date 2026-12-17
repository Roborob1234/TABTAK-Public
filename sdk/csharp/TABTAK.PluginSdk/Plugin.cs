// TABTAK Plugin SDK 1.0 (plugin API 1). MIT licence: see LICENSE.
// A plugin is a separate program that TABTAK starts. This class connects to TABTAK and turns its messages into
// C# calls and events. TABTAK draws everything the plugin asks for, inside its own window and the Field Tablet.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Sockets;
using System.Text;
using System.Threading;

namespace Tabtak.PluginSdk
{
    /// <summary>Your own position, from TABTAK (needs the "position" permission).</summary>
    public class Self
    {
        public string Uid, Callsign, World;
        public double Lat, Lon;
        /// <summary>Height above the ellipsoid in metres, course in degrees true, speed in m/s; NaN when unknown.</summary>
        public double Hae = double.NaN, Course = double.NaN, Speed = double.NaN;
    }

    /// <summary>A contact, marker or drawing on the player's map (needs the "contacts" permission).</summary>
    public class Contact
    {
        public string Uid, CotType, How, Callsign, Remarks, Sidc, Group, Role, Color;
        public double Lat, Lon, Hae = double.NaN, Course = double.NaN, Speed = double.NaN;
        /// <summary>Drawing = shape or route; Live = a moving user/unit (goes stale); Mine = made on this tablet; IsSelf = you.</summary>
        public bool Drawing, Live, Mine, IsSelf;
        public List<(double Lat, double Lon)> Points = new List<(double, double)>();
        /// <summary>Hostile, friendly, neutral or unknown, from the CoT type (a-h-..., a-f-...).</summary>
        public char Affiliation => CotType != null && CotType.Length >= 3 && CotType.StartsWith("a-") ? CotType[2] : '\0';
    }

    /// <summary>A chat message the player received (needs "chat.read").</summary>
    public class ChatMessage { public string Conversation, From, Text; public DateTime Time; }

    /// <summary>A side-panel page. Build it with the methods, then pass it to <see cref="Plugin.SetPage"/>.</summary>
    public class Page
    {
        internal readonly List<Dictionary<string, object>> Items = new List<Dictionary<string, object>>();
        Page Add(Dictionary<string, object> d) { Items.Add(d); return this; }
        public Page Heading(string text) => Add(new Dictionary<string, object> { ["type"] = "heading", ["text"] = text });
        /// <param name="color">"#rrggbb" or "#aarrggbb"; null = grey.</param>
        public Page Text(string text, string color = null, double size = 13) => Add(new Dictionary<string, object> { ["type"] = "text", ["text"] = text, ["color"] = color, ["size"] = size });
        /// <summary>A button. Two half-width buttons in a row sit side by side. A tap raises <see cref="Plugin.Clicked"/>.</summary>
        public Page Button(string id, string text, bool accent = false, bool half = false) => Add(new Dictionary<string, object> { ["type"] = "button", ["id"] = id, ["text"] = text, ["accent"] = accent, ["half"] = half });
        /// <summary>A tick box. A tap raises <see cref="Plugin.Checked"/>.</summary>
        public Page Check(string id, string text, bool value) => Add(new Dictionary<string, object> { ["type"] = "check", ["id"] = id, ["text"] = text, ["value"] = value });
        /// <summary>A text box. Typing raises <see cref="Plugin.FieldChanged"/> (enter = true when Enter is pressed).</summary>
        public Page Field(string id, string value = "", string label = null, bool numeric = false, bool password = false) =>
            Add(new Dictionary<string, object> { ["type"] = "field", ["id"] = id, ["value"] = value, ["label"] = label, ["numeric"] = numeric, ["password"] = password });
        /// <summary>A grid of keys (like the Harris keypad). Each key: (id, text, small text under it or null, lit).</summary>
        public Page Keys(int columns, params (string id, string text, string sub, bool on)[] keys) =>
            Add(new Dictionary<string, object> { ["type"] = "keys", ["columns"] = columns, ["keys"] = keys.Select(k => (object)new Dictionary<string, object> { ["id"] = k.id, ["text"] = k.text, ["sub"] = k.sub, ["on"] = k.on }).ToList() });
        /// <summary>A table. Rows: (row id or null, cells, "#rrggbb" or null). A tap on a row raises <see cref="Plugin.RowClicked"/>.</summary>
        public Page Table(string id, string[] columns, IEnumerable<(string rowId, string[] cells, string color)> rows, double[] weights = null, string empty = null) =>
            Add(new Dictionary<string, object>
            {
                ["type"] = "table", ["id"] = id, ["columns"] = columns.Cast<object>().ToList(), ["weights"] = (weights ?? columns.Select(_ => 1.0).ToArray()).Cast<object>().ToList(), ["empty"] = empty,
                ["rows"] = rows.Select(r => (object)new Dictionary<string, object> { ["id"] = r.rowId, ["cells"] = r.cells.Cast<object>().ToList(), ["color"] = r.color }).ToList(),
            });
        /// <summary>A dark radio-style display with monospaced lines (like Radios > Harris).</summary>
        public Page Display(bool transmitting, params string[] lines) => Add(new Dictionary<string, object> { ["type"] = "display", ["tx"] = transmitting, ["lines"] = lines.Cast<object>().ToList() });
    }

    /// <summary>Things drawn on a map layer. Colours are "#rrggbb" or "#aarrggbb".</summary>
    public class MapItem
    {
        internal readonly Dictionary<string, object> D = new Dictionary<string, object>();
        MapItem(string id, string kind) { D["id"] = id; D["kind"] = kind; }
        public static MapItem Point(string id, double lat, double lon, string label = null) => new MapItem(id, "point").At(lat, lon).Label(label);
        public static MapItem Text(string id, double lat, double lon, string text, string color = "#ffffff") => new MapItem(id, "text").At(lat, lon).Label(text).Color(color);
        public static MapItem Circle(string id, double lat, double lon, double radiusMetres, string color = "#ffffff") { var m = new MapItem(id, "circle").At(lat, lon).Color(color); m.D["radius"] = radiusMetres; return m; }
        public static MapItem Line(string id, IEnumerable<(double lat, double lon)> points, string color = "#ffffff") => new MapItem(id, "line").Pts(points).Color(color);
        public static MapItem Area(string id, IEnumerable<(double lat, double lon)> points, string color = "#ffffff", string fill = null) => new MapItem(id, "area").Pts(points).Color(color).Fill(fill);
        MapItem At(double lat, double lon) { D["lat"] = lat; D["lon"] = lon; return this; }
        MapItem Pts(IEnumerable<(double lat, double lon)> p) { D["points"] = p.Select(x => (object)new List<object> { x.lat, x.lon }).ToList(); return this; }
        public MapItem Label(string text) { if (text != null) D["label"] = text; return this; }
        public MapItem Color(string c) { if (c != null) D["color"] = c; return this; }
        public MapItem Fill(string c) { if (c != null) D["fill"] = c; return this; }
        public MapItem Width(double px) { D["width"] = px; return this; }
        public MapItem Dashed(bool on = true) { D["dashed"] = on; return this; }
        /// <summary>Point drawn as a MIL-STD-2525C symbol (15-letter SIDC, e.g. SHGPUCI--------).</summary>
        public MapItem Sidc(string sidc) { D["sidc"] = sidc; return this; }
        /// <summary>Point drawn as a PNG from your plugin folder (path relative to it).</summary>
        public MapItem Icon(string relPath) { D["icon"] = relPath; return this; }
        /// <summary>Point drawn as one of TABTAK's own line icons (e.g. "marker", "radios", "puzzle").</summary>
        public MapItem Glyph(string name) { D["glyph"] = name; return this; }
        /// <summary>Size of a point's symbol or icon, in pixels at 96 dpi (default 24).</summary>
        public MapItem Size(double px) { D["size"] = px; return this; }
    }

    /// <summary>
    /// The connection to TABTAK. Create it with <see cref="Connect"/>, add your tiles, pages and layers, then call
    /// <see cref="Run"/>: it handles TABTAK's events until TABTAK closes or turns the plugin off. Events are raised on
    /// the thread that called Run, one at a time, so your handlers need no locking.
    /// </summary>
    public class Plugin : IDisposable
    {
        public const int ApiVersion = 1;
        readonly TcpClient _client;
        readonly Stream _stream;
        readonly object _writeLock = new object();
        readonly StreamReader _reader;
        int _req;

        /// <summary>TABTAK's version, the permissions the player granted, and your plugin's own data folder.</summary>
        public string TabtakVersion { get; private set; }
        public IReadOnlyList<string> Permissions { get; private set; } = new string[0];
        public string DataDir { get; private set; } = "";
        public string PlayerCallsign { get; private set; } = "";
        /// <summary>The latest own position (null until TABTAK sends one; needs "position").</summary>
        public Self Self { get; private set; }
        /// <summary>The map's centre and zoom (sent when the view moves).</summary>
        public double ViewLat { get; private set; }
        public double ViewLon { get; private set; }
        public double ViewZoom { get; private set; }
        /// <summary>The contacts on the map, by uid, after <see cref="SubscribeContacts"/>.</summary>
        public readonly Dictionary<string, Contact> Contacts = new Dictionary<string, Contact>();

        public event Action<Self> SelfChanged;
        public event Action ViewChanged;
        public event Action<Contact> ContactChanged;
        public event Action<string> ContactRemoved;
        public event Action<ChatMessage> ChatReceived;
        /// <summary>A menu tile was tapped (tile id).</summary>
        public event Action<string> TileTapped;
        /// <summary>A button or key was tapped (page, item id).</summary>
        public event Action<string, string> Clicked;
        public event Action<string, string, bool> Checked;
        /// <summary>A text box changed (page, id, text, Enter pressed).</summary>
        public event Action<string, string, string, bool> FieldChanged;
        /// <summary>A table row was tapped (page, table id, row id).</summary>
        public event Action<string, string, string> RowClicked;
        /// <summary>One of your right-click entries was chosen (entry id, contact uid or null for an empty spot, lat, lon, callsign or null).</summary>
        public event Action<string, string, double, double, string> ContextChosen;
        /// <summary>One of your details-page buttons was tapped (button id, contact uid, its lat, lon and callsign).</summary>
        public event Action<string, string, double, double, string> DetailsButton;
        /// <summary>One of your map items was tapped (layer id, item id).</summary>
        public event Action<string, string> ItemTapped;
        /// <summary>TABTAK refused a request (the request type and why).</summary>
        public event Action<string, string> Error;
        /// <summary>Anything else TABTAK sends (for message types newer than this SDK).</summary>
        public event Action<Dictionary<string, object>> Message;

        Plugin(TcpClient c) { _client = c; _client.NoDelay = true; _stream = c.GetStream(); _reader = new StreamReader(_stream, new UTF8Encoding(false)); }

        /// <summary>
        /// Connects to the TABTAK that started this program (it passes TABTAK_PLUGIN_PORT and TABTAK_PLUGIN_KEY).
        /// Throws when the program was not started by TABTAK.
        /// </summary>
        public static Plugin Connect()
        {
            string port = Environment.GetEnvironmentVariable("TABTAK_PLUGIN_PORT"), key = Environment.GetEnvironmentVariable("TABTAK_PLUGIN_KEY");
            if (string.IsNullOrEmpty(port) || string.IsNullOrEmpty(key))
                throw new InvalidOperationException("Not started by TABTAK: put this plugin in TABTAK's Plugins folder and turn it on under Settings > Plugins.");
            var c = new TcpClient();
            c.Connect("127.0.0.1", int.Parse(port, CultureInfo.InvariantCulture));
            var p = new Plugin(c);
            p.Send(new Dictionary<string, object> { ["type"] = "hello", ["key"] = key, ["api"] = ApiVersion });
            // Wait for the welcome.
            while (true)
            {
                var m = p.ReadMessage() ?? throw new IOException("TABTAK closed the connection (was the plugin turned off?)");
                if (m.S("type") == "welcome") { p.Welcome(m); return p; }
                if (m.S("type") == "error") throw new IOException("TABTAK refused the plugin: " + m.S("text"));
            }
        }

        void Welcome(Dictionary<string, object> m)
        {
            TabtakVersion = m.S("tabtak");
            Permissions = (m.L("permissions") ?? new List<object>()).OfType<string>().ToList();
            DataDir = m.S("data_dir") ?? "";
            PlayerCallsign = m.S("callsign") ?? "";
        }

        public bool Has(string permission) => Permissions.Contains(permission);

        // ---------- sending ----------

        /// <summary>Sends a raw protocol message (see PROTOCOL.md). Safe from any thread.</summary>
        public void Send(Dictionary<string, object> msg)
        {
            var b = Encoding.UTF8.GetBytes(Json.Write(msg) + "\n");
            lock (_writeLock) _stream.Write(b, 0, b.Length);
        }

        Dictionary<string, object> M(string type, params (string k, object v)[] kv)
        {
            var d = new Dictionary<string, object> { ["type"] = type };
            foreach (var (k, v) in kv) if (v != null) d[k] = v;
            return d;
        }

        /// <summary>Adds (or replaces) a tile in TABTAK's ≡ menu (at most 4). glyph = a TABTAK icon name; icon = a PNG in your folder.</summary>
        public void AddTile(string id, string name, string glyph = "puzzle", string icon = null) => Send(M("tile.add", ("id", id), ("name", name), ("glyph", glyph), ("icon", icon)));
        public void RemoveTile(string id) => Send(M("tile.remove", ("id", id)));
        /// <summary>Sets a side-panel page's contents. If the page is showing it is redrawn at once.</summary>
        public void SetPage(string page, string title, Page content) => Send(M("page.set", ("page", page), ("title", title), ("items", content.Items.Cast<object>().ToList())));
        public void OpenPage(string page) => Send(M("page.open", ("page", page)));
        public void ClosePage() => Send(M("page.close"));
        /// <summary>Replaces everything on a map layer.</summary>
        public void SetLayer(string layer, string name, IEnumerable<MapItem> items, bool visible = true) =>
            Send(M("layer.set", ("layer", layer), ("name", name), ("visible", visible), ("items", items.Select(i => (object)i.D).ToList())));
        /// <summary>Adds or replaces some items on a layer and removes others by id, leaving the rest.</summary>
        public void UpdateLayer(string layer, IEnumerable<MapItem> upsert, IEnumerable<string> remove = null) =>
            Send(M("layer.update", ("layer", layer), ("items", (upsert ?? new MapItem[0]).Select(i => (object)i.D).ToList()), ("remove", (remove ?? new string[0]).Cast<object>().ToList())));
        public void ShowLayer(string layer, bool visible) => Send(M("layer.update", ("layer", layer), ("visible", visible)));
        public void RemoveLayer(string layer) => Send(M("layer.remove", ("layer", layer)));
        /// <summary>Adds a right-click / long-press entry. target: "contact", "map" (an empty spot) or "any"; types: CoT type prefixes, e.g. "a-h" (contacts only).</summary>
        public void AddContextEntry(string id, string label, string target = "contact", string types = null) => Send(M("context.add", ("id", id), ("label", label), ("target", target), ("types", types)));
        public void RemoveContextEntry(string id) => Send(M("context.remove", ("id", id)));
        /// <summary>Adds a button to the details page of contacts whose CoT type starts with one of types (null = all).</summary>
        public void AddDetailsButton(string id, string label, string types = null) => Send(M("details.add", ("id", id), ("label", label), ("types", types)));
        public void RemoveDetailsButton(string id) => Send(M("details.remove", ("id", id)));
        /// <summary>Shows a notice at the top of the map (2-30 s). Tapping it opens your first page.</summary>
        public void Banner(string text, double seconds = 6) => Send(M("banner", ("text", text), ("seconds", seconds)));
        /// <summary>Writes a line to your plugin's log on its Settings > Plugins page.</summary>
        public void Log(string text) => Send(M("log", ("text", text)));
        /// <summary>Starts contact events (needs "contacts"). types: CoT type prefixes to receive, e.g. "a-h", "b-m-p"; none = all.</summary>
        public void SubscribeContacts(params string[] types) => Send(M("subscribe", ("contacts", true), ("types", types.Cast<object>().ToList())));
        /// <summary>Moves the map (needs "map"). zoom 1-22, or NaN to keep it.</summary>
        public void GoTo(double lat, double lon, double zoom = double.NaN) => Send(M("map.goto", ("lat", lat), ("lon", lon), ("zoom", double.IsNaN(zoom) ? null : (object)zoom)));
        /// <summary>Sends chat as the player (needs "chat.send"). to = "All Chat Rooms" or a contact's uid.</summary>
        public void SendChat(string text, string to = "All Chat Rooms") => Send(M("chat.send", ("to", to), ("text", text)));
        /// <summary>
        /// Shares a marker with everyone (ArmaTAK or the TAK Server) and shows it here (needs "cot.send").
        /// Returns its uid. type default b-m-p-s-m (spot marker); color "#rrggbb".
        /// </summary>
        public string SendMarker(double lat, double lon, string callsign, string type = "b-m-p-s-m", string remarks = null, string color = null, string uid = null)
        {
            uid = uid ?? Environment.GetEnvironmentVariable("TABTAK_PLUGIN_ID") + "." + Guid.NewGuid().ToString("N").Substring(0, 12);
            Send(M("cot.send", ("req", "r" + Interlocked.Increment(ref _req)), ("marker", new Dictionary<string, object> { ["uid"] = uid, ["type"] = type, ["lat"] = lat, ["lon"] = lon, ["callsign"] = callsign, ["remarks"] = remarks, ["color"] = color })));
            return uid;
        }
        /// <summary>Sends one CoT &lt;event&gt; as it is (needs "cot.send"). Chat, deletes and y- control types are refused.</summary>
        public void SendCot(string xml) => Send(M("cot.send", ("xml", xml)));
        /// <summary>Deletes something this plugin sent, everywhere (needs "cot.send").</summary>
        public void DeleteSent(string uid) => Send(M("cot.delete", ("uid", uid)));

        // ---------- receiving ----------

        Dictionary<string, object> ReadMessage()
        {
            while (true)
            {
                string line = _reader.ReadLine();
                if (line == null) return null;
                if (line.Length == 0) continue;
                try { if (Json.Parse(line) is Dictionary<string, object> d) return d; } catch { }
            }
        }

        /// <summary>Handles TABTAK's events until TABTAK closes or turns the plugin off. Returns then.</summary>
        public void Run()
        {
            Dictionary<string, object> m;
            while ((m = ReadMessageSafe()) != null)
            {
                if (m.S("type") == "shutdown") return;
                try { Dispatch(m); }
                catch (Exception ex) { try { Log("handler error: " + ex.Message); } catch { } }
            }
        }

        Dictionary<string, object> ReadMessageSafe() { try { return ReadMessage(); } catch (IOException) { return null; } catch (ObjectDisposedException) { return null; } }

        static double N(Dictionary<string, object> m, string k) => m.D(k);

        void Dispatch(Dictionary<string, object> m)
        {
            string page = m.S("page"), id = m.S("id");
            switch (m.S("type"))
            {
                case "self":
                    Self = new Self { Uid = m.S("uid"), Callsign = m.S("callsign"), World = m.S("world"), Lat = N(m, "lat"), Lon = N(m, "lon"), Hae = N(m, "hae"), Course = N(m, "course"), Speed = N(m, "speed") };
                    SelfChanged?.Invoke(Self); break;
                case "view": ViewLat = N(m, "lat"); ViewLon = N(m, "lon"); ViewZoom = N(m, "zoom"); ViewChanged?.Invoke(); break;
                case "contact":
                {
                    var c = new Contact
                    {
                        Uid = m.S("uid"), CotType = m.S("cot_type"), How = m.S("how"), Callsign = m.S("callsign"), Remarks = m.S("remarks"), Sidc = m.S("sidc"),
                        Group = m.S("group"), Role = m.S("role"), Color = m.S("color"), Lat = N(m, "lat"), Lon = N(m, "lon"), Hae = N(m, "hae"), Course = N(m, "course"), Speed = N(m, "speed"),
                        Drawing = m.B("drawing"), Live = m.B("live"), Mine = m.B("mine"), IsSelf = m.B("self"),
                    };
                    foreach (var q in (m.L("points") ?? new List<object>()).OfType<List<object>>())
                        if (q.Count >= 2 && q[0] is double a && q[1] is double b) c.Points.Add((a, b));
                    Contacts[c.Uid] = c;
                    ContactChanged?.Invoke(c); break;
                }
                case "contact.removed": Contacts.Remove(m.S("uid") ?? ""); ContactRemoved?.Invoke(m.S("uid")); break;
                case "chat":
                    DateTime.TryParse(m.S("time"), CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal, out var t);
                    ChatReceived?.Invoke(new ChatMessage { Conversation = m.S("conversation"), From = m.S("from"), Text = m.S("text"), Time = t }); break;
                case "tile": TileTapped?.Invoke(id); break;
                case "click": Clicked?.Invoke(page, id); break;
                case "check": Checked?.Invoke(page, id, m.B("value")); break;
                case "field": FieldChanged?.Invoke(page, id, m.S("value") ?? "", m.B("enter")); break;
                case "row": RowClicked?.Invoke(page, id, m.S("row")); break;
                case "context": ContextChosen?.Invoke(id, m.S("uid"), N(m, "lat"), N(m, "lon"), m.S("callsign")); break;
                case "details": DetailsButton?.Invoke(id, m.S("uid"), N(m, "lat"), N(m, "lon"), m.S("callsign")); break;
                case "item": ItemTapped?.Invoke(m.S("layer"), id); break;
                case "error": Error?.Invoke(m.S("for"), m.S("text")); break;
                default: Message?.Invoke(m); break;
            }
        }

        public void Dispose() { try { _client.Close(); } catch { } }
    }

    /// <summary>Permission names for plugin.json.</summary>
    public static class Permissions
    {
        public const string Position = "position", Contacts = "contacts", ChatRead = "chat.read", ChatSend = "chat.send", CotSend = "cot.send", Map = "map";
    }

    /// <summary>Distances on the map (great circle, metres) for drawing rings, offsets and so on.</summary>
    public static class Geo
    {
        const double R = 6371008.8;
        /// <summary>The point a distance (m) along a bearing (degrees true) from lat/lon.</summary>
        public static (double lat, double lon) Offset(double lat, double lon, double bearingDeg, double metres)
        {
            double d = metres / R, b = bearingDeg * Math.PI / 180, f1 = lat * Math.PI / 180, l1 = lon * Math.PI / 180;
            double f2 = Math.Asin(Math.Sin(f1) * Math.Cos(d) + Math.Cos(f1) * Math.Sin(d) * Math.Cos(b));
            double l2 = l1 + Math.Atan2(Math.Sin(b) * Math.Sin(d) * Math.Cos(f1), Math.Cos(d) - Math.Sin(f1) * Math.Sin(f2));
            return (f2 * 180 / Math.PI, ((l2 * 180 / Math.PI) + 540) % 360 - 180);
        }
        public static double Distance(double lat1, double lon1, double lat2, double lon2)
        {
            double f1 = lat1 * Math.PI / 180, f2 = lat2 * Math.PI / 180, df = f2 - f1, dl = (lon2 - lon1) * Math.PI / 180;
            double a = Math.Sin(df / 2) * Math.Sin(df / 2) + Math.Cos(f1) * Math.Cos(f2) * Math.Sin(dl / 2) * Math.Sin(dl / 2);
            return 2 * R * Math.Atan2(Math.Sqrt(a), Math.Sqrt(1 - a));
        }
        public static double Bearing(double lat1, double lon1, double lat2, double lon2)
        {
            double f1 = lat1 * Math.PI / 180, f2 = lat2 * Math.PI / 180, dl = (lon2 - lon1) * Math.PI / 180;
            double y = Math.Sin(dl) * Math.Cos(f2), x = Math.Cos(f1) * Math.Sin(f2) - Math.Sin(f1) * Math.Cos(f2) * Math.Cos(dl);
            return (Math.Atan2(y, x) * 180 / Math.PI + 360) % 360;
        }
    }
}
