using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;

namespace ArmaTakMap.Plugins
{
    /// <summary>
    /// v0.9.28 (Rob: "guys should be able to add to the UI of TABTAK just like ATAK"). Plugins are separate
    /// programs in &lt;exe&gt;\Plugins\&lt;folder&gt;\ with a plugin.json. TABTAK starts the ones the player has turned on,
    /// hands each a one-time key, and talks to it over 127.0.0.1 in JSON, one object per line (protocol v1, see
    /// sdk/PROTOCOL.md). A plugin never draws a window: it asks TABTAK for menu tiles, panel pages, map layers,
    /// right-click entries and details-page buttons, and TABTAK draws them (the Rabbit Field Tablet only shows
    /// what the one map control draws). Rob chose this over DLLs loaded into TABTAK (2026-12-16) because only a
    /// separate program can be held to its permissions and kept away from TABTAK's certificates and logins.
    ///
    /// Trust: every plugin is off until the player turns it on (Settings > Plugins), which approves the plugin's
    /// files as they are (SHA-256 fingerprint). A changed file turns it off until approved again. With
    /// PluginsApprovedOnly=true only fingerprints listed in plugins-approved.txt beside TABTAK.exe are offered.
    /// </summary>
    public static class Perm
    {
        public const string Position = "position", Contacts = "contacts", ChatRead = "chat.read", ChatSend = "chat.send",
            CotSend = "cot.send", Map = "map";
        public static readonly string[] All = { Position, Contacts, ChatRead, ChatSend, CotSend, Map };

        public static string Describe(string p)
        {
            switch (p)
            {
                case Position: return "See your own position, heading and the Arma terrain";
                case Contacts: return "See the contacts, markers and drawings on your map";
                case ChatRead: return "Read your chat messages";
                case ChatSend: return "Send chat messages as you";
                case CotSend: return "Send markers and other CoT to ArmaTAK or the TAK Server as you";
                case Map: return "Move and zoom your map";
                default: return p;
            }
        }
    }

    /// <summary>A plugin's plugin.json.</summary>
    public class PluginManifest
    {
        public string Id = "", Name = "", Version = "", Author = "", Description = "", Run = "", Args = "", Folder = "";
        public int Api = 1;
        public List<string> Permissions = new List<string>();
        /// <summary>Why the plugin can't be used (bad manifest), or null.</summary>
        public string Error;

        public const int ApiVersion = 1;
        static readonly Regex IdRx = new Regex("^[a-z0-9][a-z0-9._-]{1,63}$", RegexOptions.CultureInvariant);
        static readonly string[] RunTypes = { ".exe", ".py", ".pyw", ".cmd", ".bat" };

        public static PluginManifest Read(string folder)
        {
            var m = new PluginManifest { Folder = folder, Id = Path.GetFileName(folder).ToLowerInvariant(), Name = Path.GetFileName(folder) };
            try
            {
                var file = Path.Combine(folder, "plugin.json");
                if (new FileInfo(file).Length > 64 * 1024) { m.Error = "plugin.json is larger than 64 KB"; return m; }
                var d = Json.Parse(File.ReadAllText(file)) as Dictionary<string, object>;
                if (d == null) { m.Error = "plugin.json is not a JSON object"; return m; }
                m.Id = (d.S("id") ?? "").Trim().ToLowerInvariant();
                m.Name = Clip(d.S("name") ?? m.Id, 40);
                m.Version = Clip(d.S("version") ?? "", 20);
                m.Author = Clip(d.S("author") ?? "", 60);
                m.Description = Clip(d.S("description") ?? "", 600);
                m.Run = (d.S("run") ?? "").Trim();
                m.Args = Clip(d.S("args") ?? "", 400);
                m.Api = (int)d.D("api", 1);
                foreach (var p in d.L("permissions") ?? new List<object>())
                    if (p is string s && !m.Permissions.Contains(s)) m.Permissions.Add(s);
                if (!IdRx.IsMatch(m.Id)) m.Error = "id must be 2-64 lower-case letters, digits, '.', '_' or '-'";
                else if (m.Api < 1 || m.Api > ApiVersion) m.Error = $"needs plugin API {m.Api}; this TABTAK has API {ApiVersion} (update TABTAK)";
                else if (m.Permissions.FirstOrDefault(p => !Perm.All.Contains(p)) is string bad) m.Error = "unknown permission \"" + bad + "\"";
                else if (m.Run.Length == 0) m.Error = "\"run\" is missing (the program to start, e.g. myplugin.exe or main.py)";
                else if (Path.IsPathRooted(m.Run) || m.Run.Split('/', '\\').Contains("..")) m.Error = "\"run\" must be a file inside the plugin folder";
                else if (!RunTypes.Contains(Path.GetExtension(m.Run).ToLowerInvariant())) m.Error = "\"run\" must be a .exe, .py, .pyw, .cmd or .bat file";
                else if (!File.Exists(Path.Combine(folder, m.Run))) m.Error = "\"run\" file " + m.Run + " is not in the folder";
            }
            catch (Exception ex) { m.Error = "plugin.json can't be read: " + ex.Message; }
            return m;
        }

        static string Clip(string s, int n) => s.Length <= n ? s : s.Substring(0, n);
    }

    /// <summary>One map item a plugin drew.</summary>
    public class PluginMapItem
    {
        public string Id = "", Kind = "point", Label = "", Sidc, Icon, Glyph;
        public double Lat, Lon, RadiusM;
        public List<GeoPoint> Points = new List<GeoPoint>();
        public System.Drawing.Color Color = System.Drawing.Color.White, Fill = System.Drawing.Color.Empty;
        public float Width = 2, Size = 24;
        public bool Dashed;
    }

    public class PluginLayer
    {
        public string Id = "", Name = "";
        public bool Visible = true;
        public readonly Dictionary<string, PluginMapItem> Items = new Dictionary<string, PluginMapItem>();
        public int Order;
    }

    public class PluginTile { public string Id = "", Name = "", Glyph = "puzzle", Icon; }
    public class PluginPage { public string Id = "", Title = ""; public List<Dictionary<string, object>> Items = new List<Dictionary<string, object>>(); }
    public class PluginAction { public string Id = "", Label = "", Target = "contact", Types = ""; }

    /// <summary>A plugin found in the Plugins folder, and its state while TABTAK runs.</summary>
    public class Plugin
    {
        public PluginManifest Manifest;
        public string Fingerprint = "";
        /// <summary>The fingerprint the player approved, or null.</summary>
        public string Approved;
        public bool OnUnitList;
        public string Status = "Off";
        public string LastError;
        public readonly List<string> Log = new List<string>();
        public Process Process;
        internal TcpClient Client;
        internal string Key;
        internal BlockingCollection<string> Outbox;
        internal DateTime StartedUtc;
        internal int Restarts;
        // What it added to the UI
        public readonly List<PluginTile> Tiles = new List<PluginTile>();
        public readonly Dictionary<string, PluginPage> Pages = new Dictionary<string, PluginPage>();
        public readonly Dictionary<string, PluginLayer> Layers = new Dictionary<string, PluginLayer>();
        public readonly List<PluginAction> ContextActions = new List<PluginAction>();
        public readonly List<PluginAction> DetailActions = new List<PluginAction>();
        public readonly HashSet<string> SentUids = new HashSet<string>();
        internal bool WantsContacts;
        internal string[] ContactTypes = new string[0];
        // Message rate limit (per second)
        internal int RateCount; internal DateTime RateSecond;

        public string Id => Manifest.Id;
        public bool Enabled => Approved != null && Approved == Fingerprint && Manifest.Error == null;
        public bool Connected => Client != null;
        public bool Has(string perm) => Manifest.Permissions.Contains(perm);
        public string ShortPrint => Fingerprint.Length >= 12 ? Fingerprint.Substring(0, 12) : Fingerprint;

        internal void Note(string line)
        {
            lock (Log) { Log.Add(DateTime.Now.ToString("HH:mm:ss ") + line); if (Log.Count > 40) Log.RemoveAt(0); }
        }

        internal void ClearUi() { Tiles.Clear(); Pages.Clear(); Layers.Clear(); ContextActions.Clear(); DetailActions.Clear(); WantsContacts = false; }
    }

    /// <summary>What the host needs from the window: running code on the UI thread and handling a plugin's request.</summary>
    public interface IPluginUi
    {
        void Post(Action a);
        /// <summary>Handles one message from a plugin (on the UI thread). Returns null or an error to send back.</summary>
        string Handle(Plugin p, string type, Dictionary<string, object> msg);
        void Changed();
        Dictionary<string, object> Welcome(Plugin p);
    }

    public class PluginHost : IDisposable
    {
        public readonly List<Plugin> Plugins = new List<Plugin>();
        public string Folder { get; private set; }
        public bool ApprovedOnly, DevMode;
        public string Python = "";
        readonly IPluginUi _ui;
        TcpListener _listener;
        Thread _accept;
        volatile bool _closing;
        public int Port { get; private set; }

        /// <summary>Most messages a plugin may send a second, longest line, most map items per plugin.</summary>
        public const int MaxRate = 400, MaxLine = 1 << 20, MaxItems = 5000;

        public static string StoreFile => Path.Combine(Settings.UserDir, "plugins", "enabled.txt");
        public static string DataDir(string id) => Path.Combine(Settings.UserDir, "plugins", id);
        public static string UnitListFile => Path.Combine(Settings.ExeDir, "plugins-approved.txt");

        public PluginHost(IPluginUi ui) { _ui = ui; }

        public static string DefaultFolder(Settings s) =>
            s == null || string.IsNullOrWhiteSpace(s.PluginFolder) ? Path.Combine(Settings.ExeDir, "Plugins") : s.PluginFolder.Trim();

        // ---------- finding plugins ----------

        /// <summary>Reads the Plugins folder (stops running plugins first) and starts the ones that are on.</summary>
        public void Load(string folder)
        {
            StopAll();
            Folder = folder;
            Plugins.Clear();
            var approved = ReadStore();
            var unit = ReadUnitList();
            try
            {
                if (Directory.Exists(folder))
                    foreach (var dir in Directory.GetDirectories(folder).OrderBy(d => d, StringComparer.OrdinalIgnoreCase))
                    {
                        if (!File.Exists(Path.Combine(dir, "plugin.json"))) continue;
                        var p = new Plugin { Manifest = PluginManifest.Read(dir) };
                        if (Plugins.Any(x => x.Id == p.Id)) { p.Manifest.Error = "another plugin already uses the id " + p.Id; }
                        try { p.Fingerprint = Fingerprint(dir); } catch (Exception ex) { p.Manifest.Error = p.Manifest.Error ?? ("files can't be read: " + ex.Message); }
                        p.OnUnitList = unit.Contains(p.Fingerprint);
                        if (approved.TryGetValue(p.Id, out var a)) p.Approved = a;
                        if (DevMode && p.Approved != null) p.Approved = p.Fingerprint;   // developer mode: rebuilt files stay on
                        Plugins.Add(p);
                    }
            }
            catch (Exception ex) { AppLog.Error("Plugins folder " + folder + " can't be read", ex); }
            foreach (var p in Plugins) p.Status = StatusOf(p);
            AppLog.Info($"Plugins: {Plugins.Count} found in {folder}" + (Plugins.Count > 0 ? ": " + string.Join(", ", Plugins.Select(p => p.Id + (p.Enabled ? " (on)" : ""))) : ""));
            foreach (var p in Plugins.Where(CanRun)) Start(p);
        }

        public bool CanRun(Plugin p) => p.Enabled && (!ApprovedOnly || p.OnUnitList || DevMode);

        string StatusOf(Plugin p)
        {
            if (p.Manifest.Error != null) return "Can't be used: " + p.Manifest.Error;
            if (ApprovedOnly && !p.OnUnitList && !DevMode) return "Not on the unit's approved list";
            if (p.Approved == null) return "Off";
            if (p.Approved != p.Fingerprint) return "Off: its files changed since you turned it on";
            return p.Connected ? "On" : p.LastError != null ? "On, stopped: " + p.LastError : "On, starting";
        }

        /// <summary>SHA-256 over every file in the folder (path and bytes), leaving out Python's byte-code caches.</summary>
        public static string Fingerprint(string folder)
        {
            using (var sha = SHA256.Create())
            {
                var files = Directory.GetFiles(folder, "*", SearchOption.AllDirectories)
                    .Select(f => (full: f, rel: f.Substring(folder.Length).TrimStart('\\', '/').Replace('\\', '/')))
                    .Where(f => !f.rel.Split('/').Contains("__pycache__") && !f.rel.EndsWith(".pyc", StringComparison.OrdinalIgnoreCase))
                    .OrderBy(f => f.rel.ToLowerInvariant(), StringComparer.Ordinal).ToList();
                if (files.Count > 5000) throw new IOException("more than 5000 files");
                long total = 0;
                var buf = new byte[81920];
                foreach (var f in files)
                {
                    var name = Encoding.UTF8.GetBytes(f.rel.ToLowerInvariant() + "\0");
                    sha.TransformBlock(name, 0, name.Length, null, 0);
                    using (var s = File.OpenRead(f.full))
                    {
                        total += s.Length;
                        if (total > (500L << 20)) throw new IOException("more than 500 MB of files");
                        int n;
                        while ((n = s.Read(buf, 0, buf.Length)) > 0) sha.TransformBlock(buf, 0, n, null, 0);
                    }
                    var sep = new byte[] { 0 };
                    sha.TransformBlock(sep, 0, 1, null, 0);
                }
                sha.TransformFinalBlock(new byte[0], 0, 0);
                return string.Concat(sha.Hash.Select(b => b.ToString("x2")));
            }
        }

        static Dictionary<string, string> ReadStore()
        {
            var d = new Dictionary<string, string>();
            try
            {
                if (File.Exists(StoreFile))
                    foreach (var line in File.ReadAllLines(StoreFile))
                    {
                        var parts = line.Trim().Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
                        if (parts.Length >= 2 && !parts[0].StartsWith("#")) d[parts[0]] = parts[1].ToLowerInvariant();
                    }
            }
            catch (Exception ex) { AppLog.Warn("Plugin approvals can't be read: " + ex.Message); }
            return d;
        }

        void WriteStore()
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(StoreFile));
                var lines = new List<string> { "# TABTAK plugins the player turned on: id and the SHA-256 of the plugin's files when approved." };
                lines.AddRange(Plugins.Where(p => p.Approved != null).Select(p => p.Id + " " + p.Approved));
                File.WriteAllLines(StoreFile, lines);
            }
            catch (Exception ex) { AppLog.Error("Plugin approvals can't be saved", ex); }
        }

        /// <summary>plugins-approved.txt beside TABTAK.exe: one SHA-256 per line (anything after it is a comment).</summary>
        static HashSet<string> ReadUnitList()
        {
            var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            try
            {
                if (File.Exists(UnitListFile))
                    foreach (var line in File.ReadAllLines(UnitListFile))
                    {
                        var w = line.Trim().Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();
                        if (w != null && Regex.IsMatch(w, "^[0-9a-fA-F]{64}$")) set.Add(w.ToLowerInvariant());
                    }
            }
            catch { }
            return set;
        }

        // ---------- turning plugins on and off ----------

        /// <summary>The player turns a plugin on: its files as they are now are approved, and it starts.</summary>
        public void Enable(Plugin p)
        {
            if (p.Manifest.Error != null) return;
            p.Approved = p.Fingerprint;
            p.LastError = null; p.Restarts = 0;
            WriteStore();
            AppLog.Info($"Plugin {p.Id} {p.Manifest.Version} turned on (files {p.ShortPrint}…, permissions: {string.Join(", ", p.Manifest.Permissions.DefaultIfEmpty("none"))})");
            if (CanRun(p)) Start(p);
            p.Status = StatusOf(p);
            _ui.Changed();
        }

        public void Disable(Plugin p)
        {
            p.Approved = null;
            WriteStore();
            Stop(p, "turned off");
            AppLog.Info($"Plugin {p.Id} turned off");
            p.Status = StatusOf(p);
            _ui.Changed();
        }

        public void Restart(Plugin p)
        {
            Stop(p, "restarted");
            try { p.Fingerprint = Fingerprint(p.Manifest.Folder); } catch { }
            if (DevMode && p.Approved != null) p.Approved = p.Fingerprint;
            p.LastError = null; p.Restarts = 0;
            if (CanRun(p)) Start(p);
            p.Status = StatusOf(p);
            _ui.Changed();
        }

        void EnsureListener()
        {
            if (_listener != null) return;
            _listener = new TcpListener(IPAddress.Loopback, 0);
            _listener.Start();
            Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
            _accept = new Thread(AcceptLoop) { IsBackground = true, Name = "Plugin listener" };
            _accept.Start();
        }

        /// <summary>The program and arguments that start a plugin (Python files run with the Python launcher).</summary>
        public ProcessStartInfo StartInfo(Plugin p)
        {
            string run = Path.Combine(p.Manifest.Folder, p.Manifest.Run);
            string ext = Path.GetExtension(run).ToLowerInvariant();
            var psi = new ProcessStartInfo { UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = p.Manifest.Folder };
            if (ext == ".py" || ext == ".pyw")
            {
                bool windows = Environment.OSVersion.Platform == PlatformID.Win32NT;
                string py = !string.IsNullOrWhiteSpace(Python) ? Python.Trim() : windows ? "py" : "python3";
                psi.FileName = py;
                psi.Arguments = (py == "py" ? "-3 " : "") + "-u \"" + run + "\" " + p.Manifest.Args;
            }
            else if (ext == ".cmd" || ext == ".bat")
            {
                psi.FileName = Environment.GetEnvironmentVariable("ComSpec") ?? "cmd.exe";
                psi.Arguments = "/c \"\"" + run + "\" " + p.Manifest.Args + "\"";
            }
            else { psi.FileName = run; psi.Arguments = p.Manifest.Args; }
            return psi;
        }

        void Start(Plugin p)
        {
            if (_closing || p.Process != null) return;
            try
            {
                EnsureListener();
                p.Key = NewKey();
                p.ClearUi();
                Directory.CreateDirectory(DataDir(p.Id));
                var psi = StartInfo(p);
                psi.RedirectStandardError = true; psi.RedirectStandardOutput = true;
                // Only what the plugin needs; never TABTAK's own settings, accounts or certificate paths.
                psi.EnvironmentVariables["TABTAK_PLUGIN_PORT"] = Port.ToString(CultureInfo.InvariantCulture);
                psi.EnvironmentVariables["TABTAK_PLUGIN_KEY"] = p.Key;
                psi.EnvironmentVariables["TABTAK_PLUGIN_ID"] = p.Id;
                psi.EnvironmentVariables.Remove("TABTAK_LOCALAPPDATA");   // the release check's data-folder override is TABTAK's own
                psi.EnvironmentVariables["TABTAK_PLUGIN_DATA"] = DataDir(p.Id);
                psi.EnvironmentVariables["PYTHONDONTWRITEBYTECODE"] = "1";
                psi.EnvironmentVariables["PYTHONIOENCODING"] = "utf-8";
                var proc = new Process { StartInfo = psi, EnableRaisingEvents = true };
                proc.OutputDataReceived += (s, e) => { if (e.Data != null) p.Note("out: " + Trim(e.Data)); };
                proc.ErrorDataReceived += (s, e) => { if (e.Data != null) p.Note("err: " + Trim(e.Data)); };
                proc.Exited += (s, e) => _ui.Post(() => Exited(p, proc));
                proc.Start();
                proc.BeginOutputReadLine(); proc.BeginErrorReadLine();
                p.Process = proc;
                p.StartedUtc = DateTime.UtcNow;
                p.Status = StatusOf(p);
                p.Note("started " + psi.FileName + " " + psi.Arguments);
                AppLog.Info($"Plugin {p.Id} started ({psi.FileName}, pid {proc.Id})");
            }
            catch (Exception ex)
            {
                p.Process = null;
                p.LastError = "can't start " + p.Manifest.Run + ": " + ex.Message;
                p.Note(p.LastError);
                AppLog.Warn($"Plugin {p.Id}: {p.LastError}");
                p.Status = StatusOf(p);
            }
            _ui.Changed();
        }

        static string Trim(string s) => s.Length > 300 ? s.Substring(0, 300) + "…" : s;

        static string NewKey()
        {
            var b = new byte[24];
            using (var r = RandomNumberGenerator.Create()) r.GetBytes(b);
            return Convert.ToBase64String(b).Replace('+', '-').Replace('/', '_').TrimEnd('=');
        }

        void Exited(Plugin p, Process proc)
        {
            if (p.Process != proc) return;
            int code = -1;
            try { code = proc.ExitCode; } catch { }
            p.Process = null;
            Disconnect(p);
            p.ClearUi();
            if (_closing) return;
            p.LastError = "the plugin closed (exit code " + code + ")";
            p.Note(p.LastError);
            AppLog.Warn($"Plugin {p.Id}: {p.LastError}");
            // A plugin that ran a while is started again (at most 3 times); one that dies at once stays stopped.
            if (CanRun(p) && p.Restarts < 3 && (DateTime.UtcNow - p.StartedUtc).TotalSeconds > 20)
            {
                p.Restarts++;
                Start(p);
            }
            p.Status = StatusOf(p);
            _ui.Changed();
        }

        void Stop(Plugin p, string why)
        {
            Send(p, new Dictionary<string, object> { ["type"] = "shutdown" });
            var proc = p.Process;
            p.Process = null;
            Thread.Sleep(proc != null && p.Connected ? 150 : 0);
            Disconnect(p);
            if (proc != null)
            {
                try { if (!proc.WaitForExit(800)) proc.Kill(); } catch { }
                try { proc.Dispose(); } catch { }
                p.Note("stopped (" + why + ")");
            }
            p.ClearUi();
            p.Status = StatusOf(p);
        }

        public void StopAll()
        {
            foreach (var p in Plugins.Where(x => x.Process != null || x.Connected).ToList()) Stop(p, "TABTAK closing or reloading");
            _ui.Changed();
        }

        static void Disconnect(Plugin p)
        {
            var c = p.Client; p.Client = null;
            p.Outbox?.CompleteAdding(); p.Outbox = null;
            try { c?.Close(); } catch { }
        }

        public void Dispose()
        {
            _closing = true;
            StopAll();
            try { _listener?.Stop(); } catch { }
        }

        // ---------- the connection ----------

        void AcceptLoop()
        {
            while (!_closing)
            {
                TcpClient c;
                try { c = _listener.AcceptTcpClient(); }
                catch { if (_closing) return; Thread.Sleep(200); continue; }
                new Thread(() => Session(c)) { IsBackground = true, Name = "Plugin session" }.Start();
            }
        }

        void Session(TcpClient c)
        {
            Plugin p = null;
            try
            {
                c.NoDelay = true;
                var stream = c.GetStream();
                stream.ReadTimeout = 5000;   // the hello must come at once
                var reader = new LineReader(stream);
                var first = reader.ReadLine();
                var hello = first == null ? null : Json.Parse(first) as Dictionary<string, object>;
                string key = hello.S("key");
                if (hello.S("type") != "hello" || string.IsNullOrEmpty(key)) { c.Close(); return; }
                var wait = new ManualResetEventSlim();
                _ui.Post(() =>
                {
                    p = Plugins.FirstOrDefault(x => x.Key != null && x.Key == key && x.Process != null && x.Client == null && CanRun(x));
                    if (p != null) { p.Client = c; p.Outbox = new BlockingCollection<string>(2000); }
                    wait.Set();
                });
                if (!wait.Wait(5000) || p == null) { AppLog.Warn("Plugin connection refused: unknown or used key"); c.Close(); return; }
                var box = p.Outbox;
                var plugin = p;
                new Thread(() => Writer(plugin, c, box)) { IsBackground = true, Name = "Plugin writer " + p.Id }.Start();
                _ui.Post(() =>
                {
                    if (plugin.Client != c) return;
                    var welcome = _ui.Welcome(plugin);
                    welcome["type"] = "welcome";
                    Send(plugin, welcome);
                    plugin.LastError = null;
                    plugin.Status = StatusOf(plugin);
                    plugin.Note("connected");
                    AppLog.Info($"Plugin {plugin.Id} connected");
                    _ui.Changed();
                });
                stream.ReadTimeout = Timeout.Infinite;
                string line;
                while ((line = reader.ReadLine()) != null)
                {
                    if (line.Length == 0) continue;
                    Dictionary<string, object> msg;
                    try { msg = Json.Parse(line) as Dictionary<string, object>; }
                    catch (Exception ex) { Send(plugin, Error(null, "bad JSON: " + ex.Message)); continue; }
                    if (msg == null) continue;
                    var now = DateTime.UtcNow;
                    if ((now - plugin.RateSecond).TotalSeconds >= 1) { plugin.RateSecond = now; plugin.RateCount = 0; }
                    if (++plugin.RateCount > MaxRate) { if (plugin.RateCount == MaxRate + 1) Send(plugin, Error(null, "more than " + MaxRate + " messages a second: some were dropped")); continue; }
                    string type = msg.S("type") ?? "";
                    _ui.Post(() =>
                    {
                        if (plugin.Client != c) return;
                        string err;
                        try { err = _ui.Handle(plugin, type, msg); }
                        catch (Exception ex) { err = "TABTAK could not do that: " + ex.Message; }
                        if (err != null) { Send(plugin, Error(msg, err)); plugin.Note("refused " + type + ": " + err); }
                    });
                }
            }
            catch (Exception ex) { if (p != null) p.Note("connection: " + ex.Message); }
            finally
            {
                var gone = p;
                try { c.Close(); } catch { }
                if (gone != null)
                    _ui.Post(() =>
                    {
                        if (gone.Client != c) return;
                        Disconnect(gone);
                        gone.ClearUi();
                        gone.Note("disconnected");
                        AppLog.Info($"Plugin {gone.Id} disconnected");
                        gone.Status = StatusOf(gone);
                        _ui.Changed();
                    });
            }
        }

        static Dictionary<string, object> Error(Dictionary<string, object> msg, string text)
        {
            var e = new Dictionary<string, object> { ["type"] = "error", ["text"] = text };
            if (msg != null) { e["for"] = msg.S("type"); if (msg.S("req") is string r) e["req"] = r; }
            return e;
        }

        void Writer(Plugin p, TcpClient c, BlockingCollection<string> box)
        {
            try
            {
                var s = c.GetStream();
                foreach (var line in box.GetConsumingEnumerable())
                {
                    var b = Encoding.UTF8.GetBytes(line + "\n");
                    s.Write(b, 0, b.Length);
                }
            }
            catch { try { c.Close(); } catch { } }
        }

        /// <summary>Queues a message for a plugin (dropped, with a note, if the plugin has stopped reading).</summary>
        public void Send(Plugin p, Dictionary<string, object> msg)
        {
            var box = p.Outbox;
            if (box == null || box.IsAddingCompleted) return;
            try { if (!box.TryAdd(Json.Write(msg))) p.Note("not reading its messages: one dropped"); } catch (InvalidOperationException) { }
        }

        public void Broadcast(Func<Plugin, bool> who, Dictionary<string, object> msg)
        {
            foreach (var p in Plugins.Where(x => x.Connected && who(x))) Send(p, msg);
        }

        /// <summary>Reads UTF-8 lines of at most MaxLine bytes.</summary>
        class LineReader
        {
            readonly Stream _s; readonly byte[] _buf = new byte[8192]; int _len, _pos;
            readonly MemoryStream _line = new MemoryStream();
            public LineReader(Stream s) { _s = s; }
            public string ReadLine()
            {
                _line.SetLength(0);
                while (true)
                {
                    if (_pos >= _len) { _len = _s.Read(_buf, 0, _buf.Length); _pos = 0; if (_len <= 0) return null; }
                    int nl = Array.IndexOf(_buf, (byte)'\n', _pos, _len - _pos);
                    int end = nl < 0 ? _len : nl;
                    _line.Write(_buf, _pos, end - _pos);
                    _pos = nl < 0 ? _len : nl + 1;
                    if (_line.Length > MaxLine) throw new IOException("message longer than " + MaxLine + " bytes");
                    if (nl >= 0) return Encoding.UTF8.GetString(_line.GetBuffer(), 0, (int)_line.Length).TrimEnd('\r');
                }
            }
        }
    }
}
