using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;

namespace TabTest
{
    /// <summary>One entry in the scenario list: a built-in (embedded) script or a .txt file on disk.</summary>
    public class ScenarioEntry
    {
        public string Title;
        public string Path;        // null for built-in
        public string Resource;    // embedded resource name for built-in
        public bool BuiltIn => Path == null;
        public override string ToString() => BuiltIn ? Title + "  (built-in)" : Title + "  (" + System.IO.Path.GetFileName(Path) + ")";

        public string ReadText()
        {
            if (!BuiltIn) return File.ReadAllText(Path, Encoding.UTF8);
            using (var s = Assembly.GetExecutingAssembly().GetManifestResourceStream(Resource))
            using (var r = new StreamReader(s, Encoding.UTF8)) return r.ReadToEnd();
        }

        public Scenario Load() => Scenario.Parse(ReadText(), BuiltIn ? "built-in: " + Title : Path);
    }

    public static class Library
    {
        public static string ExeDir => AppDomain.CurrentDomain.BaseDirectory;
        public static string ScenarioDir => System.IO.Path.Combine(ExeDir, "scenarios");

        public static List<ScenarioEntry> BuiltIns()
        {
            var asm = Assembly.GetExecutingAssembly();
            return asm.GetManifestResourceNames().Where(n => n.EndsWith(".txt") && n.Contains("Scenarios"))
                .OrderBy(n => n)
                .Select(n => new ScenarioEntry { Resource = n, Title = TitleOf(new ScenarioEntry { Resource = n, Title = n }.ReadText(), n) })
                .ToList();
        }

        /// <summary>Built-in file name without the "TabTest.Scenarios." prefix, e.g. 01-salkhad-patrol.txt.</summary>
        public static string FileNameOf(ScenarioEntry e)
            => e.BuiltIn ? Regex.Replace(e.Resource, @"^.*Scenarios\.", "") : System.IO.Path.GetFileName(e.Path);

        public static List<ScenarioEntry> Files(IEnumerable<string> extra)
        {
            var paths = new List<string>();
            if (Directory.Exists(ScenarioDir)) paths.AddRange(Directory.GetFiles(ScenarioDir, "*.txt").OrderBy(p => p));
            foreach (var p in extra) if (File.Exists(p) && !paths.Any(x => string.Equals(x, p, StringComparison.OrdinalIgnoreCase))) paths.Add(p);
            return paths.Select(p => new ScenarioEntry { Path = p, Title = SafeTitle(p) }).ToList();
        }

        static string SafeTitle(string path)
        {
            try { return TitleOf(File.ReadAllText(path), System.IO.Path.GetFileNameWithoutExtension(path)); }
            catch { return System.IO.Path.GetFileNameWithoutExtension(path); }
        }

        static string TitleOf(string text, string fallback)
        {
            var m = Regex.Match(text, @"^\s*name\s+(.+?)\s*(#.*)?$", RegexOptions.Multiline | RegexOptions.IgnoreCase);
            return m.Success ? m.Groups[1].Value.Trim('"', ' ') : fallback;
        }
    }

    /// <summary>Saved window settings, %LOCALAPPDATA%\TABTEST\tabtest.ini (key=value).</summary>
    public class AppSettings
    {
        public string Host = "127.0.0.1";
        public int GnssPort = 4349, CotPort = 4242, ListenPort = 17013;
        public bool Listen = true, Nmea, Verbose, ShowXml, Stress;
        public int Loops = 0, StressUnits = 100;
        public double Speed = 1, Rate = 1, StressRate = 1;
        public string Scenario = "";
        public List<string> Opened = new List<string>();

        public static string Dir => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "TABTEST");
        public static string FilePath => Path.Combine(Dir, "tabtest.ini");

        public static AppSettings Load()
        {
            var s = new AppSettings();
            try
            {
                if (!File.Exists(FilePath)) return s;
                foreach (var line in File.ReadAllLines(FilePath))
                {
                    int eq = line.IndexOf('=');
                    if (eq <= 0 || line.TrimStart().StartsWith("#")) continue;
                    string k = line.Substring(0, eq).Trim(), v = line.Substring(eq + 1).Trim();
                    int i; double d;
                    bool I() => int.TryParse(v, NumberStyles.Integer, CultureInfo.InvariantCulture, out i);
                    bool Dbl() => double.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out d);
                    bool B() => v.Equals("true", StringComparison.OrdinalIgnoreCase);
                    switch (k)
                    {
                        case "Host": s.Host = v; break;
                        case "GnssPort": if (I()) s.GnssPort = i; break;
                        case "CotPort": if (I()) s.CotPort = i; break;
                        case "ListenPort": if (I()) s.ListenPort = i; break;
                        case "Listen": s.Listen = B(); break;
                        case "Nmea": s.Nmea = B(); break;
                        case "Verbose": s.Verbose = B(); break;
                        case "ShowXml": s.ShowXml = B(); break;
                        case "Stress": s.Stress = B(); break;
                        case "Loops": if (I()) s.Loops = i; break;
                        case "StressUnits": if (I()) s.StressUnits = i; break;
                        case "Speed": if (Dbl()) s.Speed = d; break;
                        case "Rate": if (Dbl()) s.Rate = d; break;
                        case "StressRate": if (Dbl()) s.StressRate = d; break;
                        case "Scenario": s.Scenario = v; break;
                        case "Opened": s.Opened = v.Split('|').Where(x => x.Length > 0).ToList(); break;
                    }
                }
            }
            catch { }
            return s;
        }

        public void Save()
        {
            try
            {
                Directory.CreateDirectory(Dir);
                string F(double d) => d.ToString(CultureInfo.InvariantCulture);
                File.WriteAllLines(FilePath, new[]
                {
                    "# TABTEST settings (written by the app)",
                    "Host=" + Host, "GnssPort=" + GnssPort, "CotPort=" + CotPort, "ListenPort=" + ListenPort,
                    "Listen=" + Listen, "Nmea=" + Nmea, "Verbose=" + Verbose, "ShowXml=" + ShowXml,
                    "Loops=" + Loops, "Speed=" + F(Speed), "Rate=" + F(Rate),
                    "Stress=" + Stress, "StressUnits=" + StressUnits, "StressRate=" + F(StressRate),
                    "Scenario=" + Scenario, "Opened=" + string.Join("|", Opened.Distinct().Take(20)),
                });
            }
            catch { }
        }
    }

    /// <summary>Listens where ArmaTAK's TAK chat input would (17013) and reports what TABTAK sends back.</summary>
    public class ReturnListener : IDisposable
    {
        UdpClient _udp;
        Thread _t;
        volatile bool _run;
        public long Received;
        public Action<string, string> OnMessage;   // summary, raw text
        public string Error;

        public void Start(int port)
        {
            try
            {
                _udp = new UdpClient(new IPEndPoint(IPAddress.Any, port));
                _run = true;
                _t = new Thread(Loop) { IsBackground = true, Name = "listen" + port };
                _t.Start();
            }
            catch (SocketException ex)
            {
                Error = ex.SocketErrorCode == SocketError.AddressAlreadyInUse ? $"port {port} is in use (Arma with ArmaTAK running?)" : ex.Message;
            }
        }

        void Loop()
        {
            var any = new IPEndPoint(IPAddress.Any, 0);
            while (_run)
            {
                byte[] d;
                try { d = _udp.Receive(ref any); }
                catch { if (!_run) return; continue; }
                Interlocked.Increment(ref Received);
                string text = Encoding.UTF8.GetString(d);
                OnMessage?.Invoke(Summarise(text), text);
            }
        }

        public static string Summarise(string xml)
        {
            string A(string name) { var m = Regex.Match(xml, "\\b" + name + "=\"([^\"]*)\""); return m.Success ? m.Groups[1].Value : ""; }
            string type = A("type"), cs = A("callsign");
            if (type.StartsWith("b-t-f"))
            {
                var r = Regex.Match(xml, "<remarks[^>]*>(.*?)</remarks>", RegexOptions.Singleline);
                return $"chat from {A("senderCallsign")} to {A("chatroom")}: {(r.Success ? WebUtility.HtmlDecode(r.Groups[1].Value) : "")}";
            }
            if (type == "t-x-d-d") { var m = Regex.Match(xml, "<link[^>]*uid=\"([^\"]*)\""); return "delete " + (m.Success ? m.Groups[1].Value : "?"); }
            return $"{type} \"{WebUtility.HtmlDecode(cs)}\" at {A("lat")},{A("lon")} uid={A("uid")}";
        }

        public void Dispose() { _run = false; try { _udp?.Close(); } catch { } }
    }
}
