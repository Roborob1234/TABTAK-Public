using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Text;
using System.Threading;
using System.Windows.Forms;
using ArmaTakMap;

/// <summary>
/// Release gate: opens the real app window, feeds it CoT over UDP, taps every button through the map's own
/// mouse handlers and captures every page the way a window-capturing host would (WM_PRINT / DrawToBitmap).
///   ReleaseCheck.exe &lt;out dir&gt; &lt;repo dir&gt;
/// Writes &lt;out dir&gt;/results.txt and one PNG per page. Exit code = number of failed checks.
/// </summary>
static partial class Program
{
    static readonly List<string> Results = new List<string>();
    static int _fail;
    static string Out, Repo;
    static MainForm Form;
    static MapView Map;
    static TrackStore Store;
    static Settings Cfg;
    static readonly List<string> Notes = new List<string>();
    const int SelfPort = 24349, TeamPort = 24242, ArmaTakChatPort = 27013;

    // ---------- stand-in for ArmaTAK's "TAK chat input port": records what the app sends ----------
    static readonly List<string> Sent = new List<string>();
    static UdpClient _stub;
    static void StartArmaTakStub()
    {
        _stub = new UdpClient(new IPEndPoint(IPAddress.Loopback, ArmaTakChatPort));
        new Thread(() =>
        {
            var ep = new IPEndPoint(IPAddress.Any, 0);
            while (true)
            {
                try { var b = _stub.Receive(ref ep); lock (Sent) Sent.Add(Encoding.UTF8.GetString(b)); }
                catch { return; }
            }
        }) { IsBackground = true }.Start();
    }
    static string LastSent(string type)
    {
        WaitFor(() => { lock (Sent) return Sent.Any(x => x.Contains("type=\"" + type)); }, 2000);
        lock (Sent) return Sent.LastOrDefault(x => x.Contains("type=\"" + type));
    }
    static int _saved;
    /// <summary>Keeps a copy of each message sent to ArmaTAK, for the ArmaTAK parser conformance check.</summary>
    static void Keep(string kind, string xml)
    {
        if (xml == null) return;
        Directory.CreateDirectory(Path.Combine(Out, "sent"));
        File.WriteAllText(Path.Combine(Out, "sent", $"{++_saved:00}-{kind}.xml"), xml);
    }
    static string Attr(string xml, string tag, string name)
    {
        var m = System.Text.RegularExpressions.Regex.Match(xml ?? "", "<" + tag + "\\b[^>]*\\s" + name + "=\"([^\"]*)\"");
        return m.Success ? m.Groups[1].Value : null;
    }

    [STAThread]
    static int Main(string[] args)
    {
        Console.OutputEncoding = Encoding.UTF8;
        Out = Path.GetFullPath(args[0]); Repo = Path.GetFullPath(args[1]); Ver = args.Length > 2 ? args[2] : "";
        Directory.CreateDirectory(Out);
        MainForm.Notifier = (o, text, title) => Notes.Add(title + ": " + text);
        Application.EnableVisualStyles();
        try { Run(); }
        catch (Exception ex) { Record(false, "harness", ex.ToString()); }
        try { Form?.Close(); } catch { }
        File.WriteAllLines(Path.Combine(Out, "results.txt"), Results);
        Console.WriteLine(string.Join(Environment.NewLine, Results));
        Console.WriteLine(_fail == 0 ? "ALL CHECKS PASSED" : _fail + " CHECK(S) FAILED");
        return _fail;
    }

    static void Record(bool ok, string area, string what)
    {
        if (!ok) _fail++;
        Results.Add((ok ? "PASS  " : "FAIL  ") + area.PadRight(14) + what);
    }

    /// <summary>Tester build: the EXE carries the tester add-on (built-in TAK account, DCS cert, map sources, Salkhad
    /// DTED). A public build has none of it, and the checks of that content are skipped there (SKIP lines).</summary>
    static bool? _tester;
    static bool Tester => (_tester ?? (_tester = typeof(Settings).Assembly.GetManifestResourceInfo("ArmaTakMap.tabtak-tak.p12") != null)).Value;
    static readonly string[] TesterOnlyAreas = { "dcs maps", "builtinmaps" };
    static readonly string[] TesterOnlyWords = { "built-in Salkhad DTED", "built-in BLUFOR", "Built-in account", "built-in account", "Salkhad DTED" };
    static bool TesterOnly(string area, string what) => TesterOnlyAreas.Contains(area) || TesterOnlyWords.Any(w => what.Contains(w));

    static void Check(string area, string what, Func<bool> test)
    {
        if (!Tester && TesterOnly(area, what)) { Results.Add("SKIP  " + area.PadRight(14) + what + " (tester add-on only)"); return; }
        bool ok;
        string err = "";
        try { ok = test(); } catch (Exception ex) { ok = false; err = " (" + ex.GetType().Name + ": " + ex.Message + ")"; }
        Record(ok, area, what + err);
    }

    // ---------- plumbing ----------

    static void Pump(int ms)
    {
        var end = DateTime.UtcNow.AddMilliseconds(ms);
        while (DateTime.UtcNow < end) { Application.DoEvents(); Thread.Sleep(10); }
    }

    static object Field(object o, string name) =>
        o.GetType().GetField(name, BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Instance).GetValue(o);

    static object Call(object o, string name, params object[] a)
    {
        var m = o.GetType().GetMethods(BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Instance)
            .First(x => x.Name == name && x.GetParameters().Length == a.Length);
        return m.Invoke(o, a);
    }

    static string Page => (string)Field(Form, "_page");

    static void Repaint() { Map.Refresh(); Application.DoEvents(); }

    static Point _lastInput;

    static void Tap(Point p)
    {
        _lastInput = p;
        var e = new MouseEventArgs(MouseButtons.Left, 1, p.X, p.Y, 0);
        typeof(Control).GetMethod("OnMouseDown", BindingFlags.NonPublic | BindingFlags.Instance).Invoke(Map, new object[] { e });
        typeof(Control).GetMethod("OnMouseUp", BindingFlags.NonPublic | BindingFlags.Instance).Invoke(Map, new object[] { e });
        Pump(200); Repaint();
    }

    static void Tap(RectangleF r) => Tap(new Point((int)(r.X + r.Width / 2), (int)(r.Y + r.Height / 2)));

    static void Type(string text)
    {
        foreach (char c in text)
            typeof(Control).GetMethod("OnKeyPress", BindingFlags.NonPublic | BindingFlags.Instance).Invoke(Map, new object[] { new KeyPressEventArgs(c) });
        Repaint();
    }

    /// <summary>The on-map buttons the map drew last, by id ("menu", "in", "tool:labels" ...).</summary>
    static Dictionary<string, Rectangle> Buttons()
    {
        Repaint();
        var d = new Dictionary<string, Rectangle>();
        foreach (var item in (IEnumerable)Field(Map, "_buttons"))
        {
            var t = item.GetType();
            d[(string)t.GetField("Item2").GetValue(item)] = (Rectangle)t.GetField("Item1").GetValue(item);
        }
        return d;
    }

    static void TapButton(string id) => Tap(Buttons()[id]);
    /// <summary>A menu tile, scrolled into view first (the menu scrolls: the last rows are below the fold at 760 px).</summary>
    static Tile TileNamed(string name)
    {
        Repaint();
        var t = Map.Side.Items.OfType<TilesItem>().First().Tiles.First(x => x.Name == name);
        if (t.Rect.Bottom > Map.Height - 10 || t.Rect.Top < 54)
        {
            Map.Side.Scroll = Math.Max(0, Map.Side.Scroll + t.Rect.Top - Map.Height / 2);
            Repaint();
            t = Map.Side.Items.OfType<TilesItem>().First().Tiles.First(x => x.Name == name);
        }
        return t;
    }
    /// <summary>A panel button, scrolled into view first (as a user would).</summary>
    static ButtonItem PanelButton(string startsWith)
    {
        Repaint();
        var b = Map.Side.Items.OfType<ButtonItem>().First(x => x.Text.StartsWith(startsWith));
        if (b.Rect.Bottom > Map.Height - 10 || b.Rect.Top < 54)
        {
            Map.Side.Scroll += b.Rect.Top - Map.Height / 2;
            Repaint();
            b = Map.Side.Items.OfType<ButtonItem>().First(x => x.Text.StartsWith(startsWith));
        }
        return b;
    }

    static void OpenMenu()
    {
        if (Page != null) { Call(Form, "ClosePanel"); Pump(100); }
        TapButton("menu"); Pump(200);
    }

    static void OpenTile(string name) { OpenMenu(); Tap(TileNamed(name).Rect); Pump(200); }

    static void Send(int port, string payload)
    {
        using (var u = new UdpClient()) { var b = Encoding.UTF8.GetBytes(payload); u.Send(b, b.Length, "127.0.0.1", port); }
    }

    static string T(DateTime t) => t.ToString("yyyy-MM-ddTHH:mm:ss.fffZ");

    static string Ev(string uid, string type, double lat, double lon, string callsign, string detail = "", int staleSec = 300)
    {
        var now = DateTime.UtcNow;
        return $"<?xml version=\"1.0\"?><event version=\"2.0\" uid=\"{uid}\" type=\"{type}\" how=\"m-g\" time=\"{T(now)}\" start=\"{T(now)}\" stale=\"{T(now.AddSeconds(staleSec))}\">" +
               $"<point lat=\"{lat:0.000000}\" lon=\"{lon:0.000000}\" hae=\"100\" ce=\"5\" le=\"5\"/><detail><contact callsign=\"{callsign}\"/>{detail}</detail></event>";
    }

    static Track Get(string uid) => Store.Snapshot().FirstOrDefault(t => t.Event.Uid == uid);

    static bool WaitFor(Func<bool> cond, int ms = 3000)
    {
        var end = DateTime.UtcNow.AddMilliseconds(ms);
        while (DateTime.UtcNow < end) { if (cond()) return true; Pump(50); }
        return cond();
    }

    // ---------- capture analysis ----------

    /// <summary>Renders the window through WM_PRINT (DrawToBitmap), the path a window-capturing host uses.</summary>
    static Bitmap Capture(string name)
    {
        Repaint();
        var bmp = new Bitmap(Form.ClientSize.Width, Form.ClientSize.Height);
        using (var g = Graphics.FromImage(bmp)) g.Clear(Color.Magenta); // anything left magenta was never drawn
        foreach (Control c in Form.Controls) c.DrawToBitmap(bmp, c.Bounds);
        bmp.Save(Path.Combine(Out, name + ".png"), ImageFormat.Png);
        return bmp;
    }

    static double Fraction(Bitmap b, Rectangle r, Func<Color, bool> pred)
    {
        int n = 0, hit = 0;
        for (int y = r.Top; y < r.Bottom; y += 2)
            for (int x = r.Left; x < r.Right; x += 2) { n++; if (pred(b.GetPixel(x, y))) hit++; }
        return n == 0 ? 0 : (double)hit / n;
    }

    static bool Same(Color a, Color b) => Math.Abs(a.R - b.R) < 6 && Math.Abs(a.G - b.G) < 6 && Math.Abs(a.B - b.B) < 6;

    /// <summary>The page shows: nothing undrawn, the header has its title, and the body has real content.</summary>
    // Security review S2 (v0.9.7): a map's tileType becomes the cached tile's file extension, so it must not leave the cache.
    /// <summary>Number of RT_ICON images in a PE file's resources (Mono's ExtractAssociatedIcon does not read them).</summary>
    static int PeIconImages(string exe)
    {
        var b = File.ReadAllBytes(exe);
        int pe = BitConverter.ToInt32(b, 0x3C), nSec = BitConverter.ToUInt16(b, pe + 6), optSize = BitConverter.ToUInt16(b, pe + 20);
        int opt = pe + 24, dd = opt + (BitConverter.ToUInt16(b, opt) == 0x20b ? 112 : 96);
        int rsrcRva = BitConverter.ToInt32(b, dd + 2 * 8), sec = opt + optSize;
        for (int i = 0; i < nSec; i++, sec += 40)
        {
            int va = BitConverter.ToInt32(b, sec + 12), raw = BitConverter.ToInt32(b, sec + 20), size = BitConverter.ToInt32(b, sec + 16);
            if (rsrcRva < va || rsrcRva >= va + size) continue;
            int root = raw + (rsrcRva - va), n = BitConverter.ToUInt16(b, root + 12) + BitConverter.ToUInt16(b, root + 14);
            for (int e = 0; e < n; e++)
            {
                int ent = root + 16 + e * 8;
                if (BitConverter.ToInt32(b, ent) != 3) continue;                     // RT_ICON
                int sub = root + (BitConverter.ToInt32(b, ent + 4) & 0x7FFFFFFF);
                return BitConverter.ToUInt16(b, sub + 12) + BitConverter.ToUInt16(b, sub + 14);
            }
        }
        return 0;
    }

    static void SecurityInputChecks()
    {
        var xml = Path.Combine(Path.GetTempPath(), "tabtak-s2-" + Guid.NewGuid().ToString("N") + ".xml");
        File.WriteAllText(xml, "<customMapSource><name>x</name><tileType>png/../../../evil</tileType><url>https://example.invalid/{$z}/{$x}/{$y}.png</url></customMapSource>");
        try { Check("security", "map tileType with a path falls back to png", () => CustomMapSource.Load(xml).TileType == "png"); }
        finally { File.Delete(xml); }
        File.WriteAllText(xml, "<customMapSource><name>x</name><tileType>.JPG</tileType><url>https://example.invalid/{$z}/{$x}/{$y}.jpg</url></customMapSource>");
        try { Check("security", "plain map tileType kept (.JPG -> jpg)", () => CustomMapSource.Load(xml).TileType == "jpg"); }
        finally { File.Delete(xml); }
        // App icon: one .ico with every size Windows asks for, embedded for the window and set as the EXE's
        // Win32 icon, which is what Explorer and Rabbit Field Tablet (ExtractAssociatedIcon) show.
        var asm = typeof(ClientCert).Assembly;
        byte[] ico;
        using (var st = asm.GetManifestResourceStream("ArmaTakMap.tabtak.ico")) { ico = new byte[st.Length]; st.Read(ico, 0, ico.Length); }
        var icoSizes = Enumerable.Range(0, BitConverter.ToUInt16(ico, 4)).Select(i => ico[6 + 16 * i] == 0 ? 256 : ico[6 + 16 * i]).ToList();
        foreach (int px in new[] { 16, 24, 32, 48, 256 })
            Check("icon", "app icon has a " + px + " px image", () => icoSizes.Contains(px));
        // Opens as an Icon (Mono can't load the 256 px entry, Windows can, so check the sizes Mono reads).
        foreach (int px in new[] { 16, 32, 48 })
            Check("icon", "app icon opens at " + px + " px", () =>
            {
                using (var ic = new System.Drawing.Icon(new MemoryStream(ico), px, px)) return ic.Width == px;
            });
        Check("icon", "EXE carries the app icon as its Win32 icon (Explorer, Field Tablet desktop)",
            () => PeIconImages(asm.Location) >= 9);
        // v0.9.10: client certificate for the DCS maps on tiles.clearedhot.ca:8448, built into the EXE.
        var cert = ClientCert.Get();
        Check("dcs maps", "client certificate built in and readable (" + ClientCert.Source + ")", () => cert != null && cert.HasPrivateKey);
        Check("dcs maps", "client certificate is TABTAK client, for client auth, not expired",
            () => cert != null && cert.Subject.Contains("CN=TABTAK client") && cert.NotAfter > DateTime.Now.AddDays(30)
                  && cert.Extensions.OfType<System.Security.Cryptography.X509Certificates.X509EnhancedKeyUsageExtension>()
                         .Any(e => e.EnhancedKeyUsages.Cast<System.Security.Cryptography.Oid>().Any(o => o.Value == "1.3.6.1.5.5.7.3.2")));
        var req = (System.Net.HttpWebRequest)System.Net.WebRequest.Create("https://tiles.clearedhot.ca:8448/armatak-dcs/DCS_Syria_Map/5/19/12.jpg");
        ClientCert.Attach(req);
        Check("dcs maps", "certificate offered on https tile requests", () => req.ClientCertificates.Count == 1);
        var plain = (System.Net.HttpWebRequest)System.Net.WebRequest.Create("http://example.invalid/1/1/1.png");
        ClientCert.Attach(plain);
        Check("dcs maps", "certificate never offered over plain http", () => plain.ClientCertificates.Count == 0);
        string ms = Path.Combine(Repo, "mapsources");
        foreach (var n in new[] { "DCS_Syria_Sat", "DCS_Syria_Map", "Salkhad_SatDCS", "Salkhad_TopoDCS" })
            Check("dcs maps", n + ".xml ships, points at the certificate-only port", () =>
            {
                var m = CustomMapSource.Load(Path.Combine(ms, n + ".xml"));
                return m.Url.StartsWith("https://tiles.clearedhot.ca:8448/armatak-dcs/" + n + "/") && m.TileType == "jpg";
            });
        Check("dcs maps", "Salkhad + DCS maps follow the Salkhad terrain", () => Terrain.WorldOf("Salkhad_SatDCS.xml") == "salkhad" && Terrain.WorldOf("Salkhad_TopoDCS.xml") == "salkhad");
    }


    static void CheckPageRender(string name)
    {
        var bmp = Capture("page-" + name);
        int sw = Map.SideWidth, w = bmp.Width, h = bmp.Height;
        Check("render", $"{name}: whole window drawn (no undrawn areas)", () => Fraction(bmp, new Rectangle(0, 0, w, h), c => Same(c, Color.Magenta)) < 0.001);
        Check("render", $"{name}: side panel open and {sw}px wide", () => sw > 200 && sw < w);
        var header = new Rectangle(w - sw + 50, 4, sw - 100, 36);
        Check("render", $"{name}: panel title text visible", () => Fraction(bmp, header, c => c.R > 200 && c.G > 200 && c.B > 200) > 0.01);
        var body = new Rectangle(w - sw + 4, 50, sw - 8, h - 54);
        Check("render", $"{name}: panel body has buttons or text", () => Fraction(bmp, body, c => !Same(c, SidePanel.PanelBg)) > 0.03);
        var mapStrip = new Rectangle(0, 60, w - sw, h - 120);
        Check("render", $"{name}: map still drawn left of the panel", () => Fraction(bmp, mapStrip, c => !Same(c, SidePanel.PanelBg)) > 0.9);
    }


    // ---------- screenshots for the PDF guide (same window, a realistic picture) ----------

    static void Shot(string name) { Pump(400); Repaint(); var b = Capture("guide-" + name); b.Dispose(); File.Move(Path.Combine(Out, "guide-" + name + ".png"), Path.Combine(Out, "guide", name + ".png")); }

    /// <summary>Moving an install from the old name "ArmaTAK Map" (folder "ArmaTAK CoT Map") to TABTAK.</summary>
    static void RenameChecks()
    {
        Check("rename", "window title and EXE are TABTAK", () => Form.Text.StartsWith("TABTAK ") && Path.GetFileName(typeof(Settings).Assembly.Location) == "TABTAK.exe");
        string oldDir = Settings.OldUserDir, newDir = Settings.UserDir;
        foreach (var f in new[] { "settings.ini", "migrated.txt" }) File.Delete(Path.Combine(newDir, f));
        if (Directory.Exists(Path.Combine(newDir, "tilecache"))) Directory.Delete(Path.Combine(newDir, "tilecache"), true);
        Directory.CreateDirectory(Path.Combine(oldDir, "mapsources"));
        Directory.CreateDirectory(Path.Combine(oldDir, "tilecache", "Old_Sat", "16"));
        string oldXml = Path.Combine(oldDir, "mapsources", "Old_Sat.xml");
        File.WriteAllText(oldXml, "<customMapSource><name>Old Sat</name><url>http://127.0.0.1:1/{$z}/{$x}/{$y}.png</url></customMapSource>");
        File.WriteAllText(Path.Combine(oldDir, "tilecache", "Old_Sat", "16", "1.png"), "x");
        File.WriteAllText(Path.Combine(oldDir, "settings.ini"), "# ArmaTAK CoT Map settings\nTeamPort=4242\nImagery=" + oldXml + "\n");
        // A tablet folder like Rob's: the tablet's own entries (Add Windows app) for TABTAK at C:\TABTAK and for the
        // old ArmaTAK CoT Map, the hyphenated entry v0.6 wrote, v0.8's tabtak.json, and another app.
        string dir = FieldTablet.ManifestDir; Directory.CreateDirectory(dir);
        foreach (var f in Directory.GetFiles(dir, "*.json")) File.Delete(f);
        string fx = Path.Combine(Repo, "tests", "data", "field-tablet");
        File.Copy(Path.Combine(fx, "tablet-added-tabtak.json"), Path.Combine(dir, "custom_ab79261df66215cd1ac559c2.json"));
        File.Copy(Path.Combine(fx, "tablet-added-armatakmap.json"), Path.Combine(dir, "custom_556722569aa990bee244d1f8.json"));
        File.WriteAllText(Path.Combine(dir, "armatak-cot-map.json"), "{ \"name\": \"ArmaTAK Map\", \"executable\": \"ArmaTakMap.exe\" }");
        File.WriteAllText(Path.Combine(dir, "tabtak.json"), "{\n  \"name\": \"TABTAK\",\n  \"executable\": \"TABTAK.exe\",\n  \"reuseExisting\": true,\n  \"locations\": [\"C:\\\\TABTAK\\\\TABTAK.exe\"]\n}\n");
        File.WriteAllText(Path.Combine(dir, "firefox.json"), "{\"name\":\"Firefox\",\"executable\":\"firefox.exe\",\"locations\":[\"x\"]}");
        var before = Snapshot(dir);
        string note = Startup.BeforeWindow();   // what every start runs before the window
        Check("tablet", "starting TABTAK (first start with a migration) leaves every Field Tablet entry untouched", () => Same(before, Snapshot(dir)));
        string ini = File.Exists(Path.Combine(newDir, "settings.ini")) ? File.ReadAllText(Path.Combine(newDir, "settings.ini")) : "";
        Check("rename", "old settings are copied, with paths into the old folder pointed at the new one",
            () => ini.Contains("Imagery=" + Path.Combine(newDir, "mapsources", "Old_Sat.xml")) && !ini.Contains(oldDir) && ini.StartsWith("# TABTAK settings"));
        Check("rename", "map sources are copied", () => File.Exists(Path.Combine(newDir, "mapsources", "Old_Sat.xml")) && File.Exists(oldXml));
        Check("rename", "tile cache is moved", () => File.Exists(Path.Combine(newDir, "tilecache", "Old_Sat", "16", "1.png")) && !Directory.Exists(Path.Combine(oldDir, "tilecache")));
        Check("rename", "the user is told what moved", () => note != null && note.Contains("settings") && note.Contains("tile cache"));
        Check("rename", "it runs only once", () => Settings.MigrateFromOldName() == null);
        // The move can run in a launch with no window (TABTAK.exe --register), so the note must wait for one.
        string waiting = Settings.TakeStartupNote();
        Check("rename", "the note waits in a file for the first window", () => waiting != null && waiting.Contains("tile cache"));
        Check("rename", "the note is shown once", () => Settings.TakeStartupNote() == null);
        Form.StartupNote = waiting; Form.ShowStartupNote(); Pump(300); Repaint();
        var shot = Capture("rename-banner");
        var tr = (RectangleF)Field(Map, "_toastRect");
        Check("rename", "the note shows as a banner on the map", () => Map.Toast == waiting && tr.Width > 50 && IsBannerBlue(shot.GetPixel((int)(tr.X + 6), (int)(tr.Y + tr.Height / 2))));
        Check("rename", "the banner stays up for at least 20 seconds", () => (Map.ToastUntil - DateTime.UtcNow).TotalSeconds > 20);
        shot.Dispose();
        Tap(tr); Pump(200);
        Check("rename", "tapping the banner closes it", () => Map.Toast == null);
        Check("rename", "migrated settings load", () => { var s = Settings.Load(); return s.Path.StartsWith(newDir) || File.Exists(Path.Combine(Settings.ExeDir, "settings.ini")); });
        // v0.9.21: every start writes the built-in map sources (Salkhad Sat/Topo + the four DCS layers) into mapsources,
        // so testers who copy only TABTAK.exe still list the DCS maps. Then they are removed again for the terrain checks below.
        {
            string ms = Path.Combine(newDir, "mapsources");
            var want = new[] { "DCS_Syria_Map.xml", "DCS_Syria_Sat.xml", "Salkhad_Sat.xml", "Salkhad_SatDCS.xml", "Salkhad_Topo.xml", "Salkhad_TopoDCS.xml" };
            Check("builtinmaps", "the EXE carries the six map sources from the repo's mapsources folder",
                () => BuiltInMaps.Names.OrderBy(x => x).SequenceEqual(want.OrderBy(x => x))
                   && want.All(n => BuiltInMaps.Read(n).SequenceEqual(File.ReadAllBytes(Path.Combine(Repo, "mapsources", n)))));
            Check("builtinmaps", "a start writes all six into UserDir\\mapsources", () => want.All(n => File.Exists(Path.Combine(ms, n))));
            Check("builtinmaps", "they load as map sources (all of Salkhad's layers together, plus DCS Syria)", () =>
            {
                var maps = Terrain.All(new[] { ms }, new string[0]);
                // Earlier checks left salkhad_Sat.xml / salkhad_Topo.xml (lower case) here; on Windows they are the same files.
                return want.All(n => maps.Any(m => string.Equals(Path.GetFileName(m.Path), n, StringComparison.OrdinalIgnoreCase)))
                    && maps.Count(m => string.Equals(m.World, "salkhad", StringComparison.OrdinalIgnoreCase)) >= 4
                    && maps.Any(m => m.Name == "Salkhad Satellite + DCS") && maps.Any(m => m.Name == "DCS Syria Satellite");
            });
            File.WriteAllText(Path.Combine(ms, "Salkhad_SatDCS.xml"), "stale");
            File.Delete(Path.Combine(ms, "DCS_Syria_Map.xml"));
            int rewrote = BuiltInMaps.Install();
            Check("builtinmaps", "the next start puts back a changed or deleted one (and leaves the rest alone)",
                () => rewrote == 2 && BuiltInMaps.Read("Salkhad_SatDCS.xml").SequenceEqual(File.ReadAllBytes(Path.Combine(ms, "Salkhad_SatDCS.xml"))) && File.Exists(Path.Combine(ms, "DCS_Syria_Map.xml")));
            Check("builtinmaps", "your own map sources stay", () => File.Exists(Path.Combine(ms, "Old_Sat.xml")));
            foreach (var n in want) File.Delete(Path.Combine(ms, n));
        }

        TabletRegisterChecks(dir, before);
    }

    static Dictionary<string, string> Snapshot(string dir) =>
        Directory.GetFiles(dir, "*.json").ToDictionary(Path.GetFileName, File.ReadAllText);
    static bool Same(Dictionary<string, string> a, Dictionary<string, string> b) =>
        a.Count == b.Count && a.All(kv => b.TryGetValue(kv.Key, out var v) && v == kv.Value);
    static readonly System.Text.RegularExpressions.Regex TabletFile = new System.Text.RegularExpressions.Regex("^custom_[0-9a-f]{24}\\.json$");

    /// <summary>
    /// Add to Field Tablet / --register. Found on Rob's PC: the tablet launches only the entries its own
    /// "Add Windows app" writes (custom_ + 24 lowercase hex, id matching ^[a-z0-9_]{1,44}$, one-line JSON with
    /// every key, UTF-8 without BOM). tabtak.json is listed but "Unknown Windows application"; ids with a
    /// hyphen are ignored; two entries for one EXE give "Executable not found on this PC".
    /// </summary>
    static void TabletRegisterChecks(string dir, Dictionary<string, string> before)
    {
        string fx = Path.Combine(Repo, "tests", "data", "field-tablet");
        string exe = typeof(Settings).Assembly.Location;
        Check("tablet", "the entry format is byte-for-byte what the tablet's Add Windows app wrote on Rob's PC",
            () => FieldTablet.ManifestJson("C:\\TABTAK\\TABTAK.exe") == File.ReadAllText(Path.Combine(fx, "tablet-added-tabtak.json")));
        Check("tablet", "the EXE can live anywhere (D:\\Games\\TABTAK, C:\\TABTAK, a Unix path)",
            () => FieldTablet.ManifestJson("D:\\Games\\TABTAK\\TABTAK.exe").Contains("\"locations\":[\"D:\\\\Games\\\\TABTAK\\\\TABTAK.exe\"]")
               && FieldTablet.ManifestJson(exe).Contains("\"executable\":\"TABTAK.exe\""));

        // Upgrade: Rob's folder as seeded before the first start.
        string entry = FieldTablet.Register();
        var after = Snapshot(dir);
        Check("tablet", "Add to Field Tablet reuses the tablet's existing TABTAK entry and its id (" + Path.GetFileName(entry) + ")",
            () => Path.GetFileName(entry) == "custom_ab79261df66215cd1ac559c2.json");
        Check("tablet", "that entry now points at this TABTAK.exe, in the tablet's format", () => File.ReadAllText(entry) == FieldTablet.ManifestJson(exe));
        Check("tablet", "the entry is UTF-8 without a BOM", () => File.ReadAllBytes(entry)[0] == (byte)'{');
        Check("tablet", "v0.8's tabtak.json (same EXE, never launched) is removed, so TABTAK has one entry",
            () => !after.ContainsKey("tabtak.json") && after.Count(kv => kv.Value.Contains("\"executable\":\"TABTAK.exe\"") || kv.Value.Contains("\"TABTAK.exe\"")) == 1);
        Check("tablet", "entries for other EXEs are untouched (ArmaTAK CoT Map, the old hyphenated entry, Firefox)",
            () => new[] { "custom_556722569aa990bee244d1f8.json", "armatak-cot-map.json", "firefox.json" }.All(n => after.TryGetValue(n, out var v) && v == before[n]));
        Check("tablet", "pressing it again changes nothing", () => FieldTablet.Register() == entry && Same(after, Snapshot(dir)));

        // Fresh tablet: no TABTAK entry yet.
        foreach (var f in Directory.GetFiles(dir, "*.json")) File.Delete(f);
        File.WriteAllText(Path.Combine(dir, "firefox.json"), before["firefox.json"]);
        string made = FieldTablet.Register();
        string id = Path.GetFileNameWithoutExtension(made);
        Check("tablet", "with no entry it creates one named like the tablet's own (" + Path.GetFileName(made) + ")",
            () => TabletFile.IsMatch(Path.GetFileName(made)) && System.Text.RegularExpressions.Regex.IsMatch(id, "^[a-z0-9_]{1,44}$") && !id.Contains("-"));
        Check("tablet", "exactly one new file, for this TABTAK.exe", () => Directory.GetFiles(dir, "*.json").Length == 2 && File.ReadAllText(made) == FieldTablet.ManifestJson(exe));

        // Two tablet entries for TABTAK.exe (added twice): keep the newest, drop the other.
        string older = Path.Combine(dir, "custom_000000000000000000000001.json");
        File.WriteAllText(older, FieldTablet.ManifestJson("C:\\Old\\TABTAK.exe"));
        File.SetLastWriteTimeUtc(older, DateTime.UtcNow.AddDays(-1));
        Check("tablet", "a second TABTAK entry is reduced to one, keeping the newer id",
            () => FieldTablet.Register() == made && !File.Exists(older) && File.Exists(Path.Combine(dir, "firefox.json")));
    }

    /// <summary>
    /// The Field Tablet tile writes an entry the tablet launches (see TabletRegisterChecks).
    /// </summary>
    static void TabletEntryChecks()
    {
        string dir = FieldTablet.ManifestDir;
        var mine = Directory.Exists(dir) ? Directory.GetFiles(dir, "*.json").Where(f => File.ReadAllText(f).Contains("\"TABTAK.exe\"")).ToList() : new List<string>();
        Check("tablet", "Field Tablet tile writes exactly one entry for TABTAK.exe", () => mine.Count == 1 && Notes.Any(n => n.StartsWith("Field Tablet")));
        Check("tablet", "it is named like the tablet's own entries: custom_ and 24 lowercase hex digits, no hyphen",
            () => mine.Count == 1 && TabletFile.IsMatch(Path.GetFileName(mine[0])));
        Check("tablet", "it is in the tablet's Add Windows app format for this EXE",
            () => mine.Count == 1 && File.ReadAllText(mine[0]) == FieldTablet.ManifestJson(typeof(Settings).Assembly.Location));
    }

    static void Hover(Point p)
    {
        var e = new MouseEventArgs(MouseButtons.None, 0, p.X, p.Y, 0);
        typeof(Control).GetMethod("OnMouseMove", BindingFlags.NonPublic | BindingFlags.Instance).Invoke(Map, new object[] { e });
        Pump(100); Repaint();
    }

    /// <summary>
    /// Rob, in game: the tablet's own pointer draws behind TABTAK. With the mission bridge Arma keeps focus and the
    /// tablet passes mouse input to the hosted app without moving the Windows cursor, so the map draws a pointer.
    /// </summary>
    static string Ver = "";

    /// <summary>Rob (v0.8.8): Move… and Publish are the first buttons on a marker's page, half width, side by side.</summary>
    static void TopButtonsCheck(string area)
    {
        Repaint();
        var items = Map.Side.Items.ToList();
        var btns = items.OfType<ButtonItem>().ToList();
        var mv = btns.FirstOrDefault(b => b.Text == "Move…"); var add = btns.FirstOrDefault(b => b.Text == "Publish");
        Check(area, "Move… and Publish are the top buttons on its page, half width and side by side",
            () => mv != null && add != null && items.IndexOf(mv) == 0 && items.IndexOf(add) == 1 && mv.Half && add.Half
                  && Math.Abs(mv.Rect.Top - add.Rect.Top) < 1 && add.Rect.Left > mv.Rect.Right - 1 && mv.Rect.Width < Map.SideWidth * 0.6);
    }

    static Point Scr(double lat, double lon) { var p = Map.View.ToScreen(lat, lon); return new Point((int)Math.Round(p.X), (int)Math.Round(p.Y)); }
    static void TapAt(double lat, double lon) => Tap(Scr(lat, lon));
    static double Dv(string v) => double.Parse(v, System.Globalization.CultureInfo.InvariantCulture);
    static List<string> LinkPoints(string xml) => System.Text.RegularExpressions.Regex.Matches(xml ?? "", "<link point=\"([^\"]*)\"").Cast<System.Text.RegularExpressions.Match>().Select(m => m.Groups[1].Value).ToList();
    static void MouseEv(string name, MouseButtons b, Point p)
        => typeof(Control).GetMethod(name, BindingFlags.NonPublic | BindingFlags.Instance).Invoke(Map, new object[] { new MouseEventArgs(b, 1, p.X, p.Y, 0) });

    /// <summary>Rob (v0.8.8): circle, rectangle, ellipse, polyline and free draw from a Shapes tool on the top bar.</summary>
    static void SpiChecks()
    {
        // SPIs as ArmaTAK sends them: b-m-p-s-p-i linked to the lasing platform (<link uid relation="p-p">),
        // label hidden. ATAK draws a line from the platform to the spot; TABTAK does the same.
        const double lat0 = 39.86, lon0 = 25.23;
        double mLon = 1 / (111320.0 * Math.Cos(lat0 * Math.PI / 180)), mLat = 1 / 111320.0;
        Call(Form, "ClosePanel"); Pump(100);
        Map.FollowSelf = false; Map.CenterOn(lat0, lon0); Map.View.Zoom = 15; Repaint();
        double uLat = lat0 + 300 * mLat, uLon = lon0 - 400 * mLon, sLat = lat0 - 200 * mLat, sLon = lon0 + 400 * mLon;
        Send(TeamPort, Ev("SPI-UAV-1", "a-f-A-M-F-Q", uLat, uLon, "Reaper 1"));
        // ArmaTAK 0.9 format (this release's ArmaTAK change): platform type and callsign on the link.
        Send(TeamPort, Ev("SPI-UAV-1.SPI1", "b-m-p-s-p-i", sLat, sLon, "Reaper 1 SPI",
            "<precisionlocation altsrc=\"DTED0\" /><link uid=\"SPI-UAV-1\" type=\"a-f-A-M-F-Q\" relation=\"p-p\" parent_callsign=\"Reaper 1\" /><hideLabel />", 7));
        Check("spi", "an SPI from ArmaTAK arrives with its platform and a hidden label",
            () => WaitFor(() => Get("SPI-UAV-1.SPI1") != null && Get("SPI-UAV-1") != null)
                  && Get("SPI-UAV-1.SPI1").Event.IsSpi && Get("SPI-UAV-1.SPI1").Event.ParentUid == "SPI-UAV-1" && Get("SPI-UAV-1.SPI1").Event.HideLabel);
        var parsed = CotParser.Parse(Ev("X.SPI1", "b-m-p-s-p-i", 1, 2, "X.DP1", "<precisionlocation altsrc=\"DTED0\" /><link uid=\"X\" type=\"a-f-G-U-C\" relation=\"p-p\" /><hideLabel />"))[0];
        Check("spi", "the older ArmaTAK SPI format (TABTEST, TAK Server router) reads the same way", () => parsed.IsSpi && parsed.ParentUid == "X" && parsed.HideLabel);
        Check("spi", "a shape's corner links are not taken as a platform", () => CotParser.Parse(Ev("R", "u-d-r", 1, 2, "R", "<link point=\"1,2\"/><link point=\"1,3\"/>"))[0].ParentUid == null);
        Map.ShowLabels = true; Repaint();
        var bmp = Capture("spi");
        var sp = Scr(sLat, sLon); var up = Scr(uLat, uLon);
        Func<Color, bool> white = c => c.R > 225 && c.G > 225 && c.B > 225;
        bool centre = white(bmp.GetPixel(sp.X, sp.Y));
        bool ring = false;
        for (int r = 6; r <= 20 && !ring; r++) ring = white(bmp.GetPixel(sp.X - r, sp.Y + r / 3)) || white(bmp.GetPixel(sp.X + r, sp.Y - r / 3));
        // Along the line from the platform to the SPI, away from both symbols.
        int onLine = 0;
        for (int i = 3; i <= 7; i++)
        {
            float f = i / 10f; int x = (int)(up.X + (sp.X - up.X) * f), y = (int)(up.Y + (sp.Y - up.Y) * f);
            bool hit = false;
            for (int dx = -2; dx <= 2 && !hit; dx++) for (int dy = -2; dy <= 2 && !hit; dy++) hit = white(bmp.GetPixel(x + dx, y + dy));
            if (hit) onLine++;
        }
        bmp.Dispose();
        Check("spi", "the SPI is drawn with the SPI symbol (white reticle with a centre dot)", () => centre && ring);
        Check("spi", $"a white line runs from the lasing platform to the SPI ({onLine}/5 points on it)", () => onLine == 5);
        Check("spi", "the SPI's label is hidden, as ArmaTAK asks; the platform keeps its label",
            () => !Map.LastLabels.Contains("Reaper 1 SPI") && Map.LastLabels.Contains("Reaper 1"));
        Shot("spi");
        // Rob (v0.8.11): tap the SPI, Drop marker here.
        Tap(Scr(sLat, sLon)); Pump(300);
        Check("spi", "tapping the SPI opens its page with Drop marker here at the top",
            () => Page == "details" && Map.SelectedUid == "SPI-UAV-1.SPI1" && Map.Side.Items.OfType<ButtonItem>().FirstOrDefault()?.Text == "Drop marker here");
        Check("spi", "its page says it is an SPI and which platform is lasing it",
            () => Map.Side.Items.OfType<TextItem>().Any(x => x.Text.StartsWith("SPI (laser spot)") && x.Text.Contains("Lased by Reaper 1:")));
        Shot("spi-details");
        lock (Sent) Sent.Clear();
        Tap(PanelButton("Drop marker here").Rect); Pump(300);
        string spiMark = LastSent("b-m-p-s-m"); Keep("marker-from-spi", spiMark);
        string smUid = Attr(spiMark, "event", "uid");
        Check("spi", "Drop marker here sends a spot marker at the SPI to the Arma map, like Drop marker",
            () => spiMark != null && Math.Abs(Dv(Attr(spiMark, "point", "lat")) - sLat) < 1e-5 && Math.Abs(Dv(Attr(spiMark, "point", "lon")) - sLon) < 1e-5
                  && Attr(spiMark, "contact", "callsign").StartsWith("Marker "));
        Check("spi", "the new marker is kept as yours and its page opens (Move, Publish, colours, delete)",
            () => Get(smUid)?.Package != null && Map.SelectedUid == smUid && Page == "details" && PanelButton("Publish") != null);
        Tap(PanelButton("Delete from both maps").Rect); Pump(300);
        Call(Form, "ClosePanel"); Pump(100);
        Send(TeamPort, Ev("SPI-UAV-1.SPI1", "b-m-p-s-p-i", sLat, sLon, "Reaper 1 SPI",
            "<link uid=\"SPI-UAV-1\" type=\"a-f-A-M-F-Q\" relation=\"p-p\" /><hideLabel />", 7));
        // No platform on the map: the SPI shows alone, no line.
        Send(TeamPort, Ev("SPI-NOWHERE.SPI1", "b-m-p-s-p-i", sLat - 300 * mLat, sLon, "Lost SPI", "<link uid=\"SPI-NOWHERE\" type=\"a-f-G-U-C\" relation=\"p-p\" /><hideLabel />", 7));
        Check("spi", "an SPI whose platform isn't on the map is still shown, without a line", () => WaitFor(() => Get("SPI-NOWHERE.SPI1") != null) && Repaint2());
        // The SPI goes stale after 7 s (ArmaTAK resends it while the laser is on), taking its line with it.
        Send(TeamPort, Ev("SPI-UAV-1.SPI1", "b-m-p-s-p-i", sLat, sLon, "Reaper 1 SPI", "<link uid=\"SPI-UAV-1\" type=\"a-f-A-M-F-Q\" relation=\"p-p\" /><hideLabel />", 2));
        Check("spi", "when the laser goes off, the SPI disappears once it is stale", () => WaitFor(() => { Store.Expire(); return Get("SPI-UAV-1.SPI1") == null; }, 6000));
        Send(TeamPort, Ev("SPI-UAV-1", "t-x-d-d", uLat, uLon, "", "<link uid=\"SPI-UAV-1\" relation=\"none\" type=\"a-f-A-M-F-Q\"/>", 5));
        Send(TeamPort, Ev("SPI-NOWHERE.SPI1", "t-x-d-d", 0, 0, "", "<link uid=\"SPI-NOWHERE.SPI1\" relation=\"none\" type=\"b-m-p-s-p-i\"/>", 5));
        Pump(300);
    }

    // v0.9.31 (Rob, feature report item 4): the layer filter.
    static void LayerFilterChecks()
    {
        Call(Form, "ClosePanel"); Pump(100);
        const double lat0 = 39.8700, lon0 = 25.2400;
        double mLon = 1 / (111320.0 * Math.Cos(lat0 * Math.PI / 180)), mLat = 1 / 111320.0;
        Map.FollowSelf = false; Map.CenterOn(lat0, lon0); Map.View.Zoom = 16; Map.ShowLabels = true; Map.ShowTrails = true; Repaint();
        int hostileBefore = LayerFilter.Count(Store.Snapshot(), Store.SelfUid, Store.OwnPackage).TryGetValue("hostile", out int hb) ? hb : 0;
        double La(double n) => lat0 + n * mLat; double Lo(double e) => lon0 + e * mLon;
        const string track = "<track course=\"90\" speed=\"2\"/>";
        Send(TeamPort, Ev("LF-PLAYER", "a-f-G-U-C", La(300), Lo(-500), "LF Player", track).Replace("<contact callsign=\"LF Player\"/>", "<contact callsign=\"LF Player\" endpoint=\"10.0.0.21:4242:tcp\"/>"));
        Send(TeamPort, Ev("LF-AI", "a-f-G-U-C-I", La(300), Lo(-200), "LF Rifleman", track));
        Send(TeamPort, Ev("LF-HOST", "a-h-G-U-C", La(300), Lo(200), "LF Hostile", track));
        Send(TeamPort, Ev("LF-NEU", "a-n-G", La(300), Lo(500), "LF Neutral mark"));
        Send(TeamPort, Ev("LF-SPOT", "b-m-p-s-m", La(0), Lo(-500), "LF Spot"));
        Send(TeamPort, Ev("LF-ARMA", "b-m-p-s-m", La(0), Lo(-200), "LF Arma flag", "<__armatak marker=\"hd_flag\"/>"));
        Send(TeamPort, Ev("LF-API", "a-h-G", La(0), Lo(200), "LF Jammer", "<__armatak origin=\"srv1\" api=\"myew\" marker=\"hd_warning\"/>"));
        Send(TeamPort, Ev("LF-API2", "b-m-p-s-m", La(0), Lo(500), "LF Medic call", "<__armatak api=\"medsys\"/>"));
        Send(TeamPort, Ev("LF-DRAW", "u-d-r", La(-300), Lo(-500), "LF Box",
            $"<link point=\"{La(-250):0.000000},{Lo(-550):0.000000}\"/><link point=\"{La(-250):0.000000},{Lo(-450):0.000000}\"/><link point=\"{La(-350):0.000000},{Lo(-450):0.000000}\"/><link point=\"{La(-350):0.000000},{Lo(-550):0.000000}\"/>"));
        Send(TeamPort, Ev("LF-SPI", "b-m-p-s-p-i", La(-300), Lo(200), "LF SPI", "<link uid=\"LF-AI\" type=\"a-f-G-U-C-I\" relation=\"p-p\"/>"));
        string[] uids = { "LF-PLAYER", "LF-AI", "LF-HOST", "LF-NEU", "LF-SPOT", "LF-ARMA", "LF-API", "LF-API2", "LF-DRAW", "LF-SPI" };
        Check("layer filter", "test items arrive (players, AI, hostile, neutral, markers, Arma marker, 2 mods' API markers, drawing, SPI)", () => WaitFor(() => uids.All(u => Get(u) != null)));
        int myBefore = Store.Snapshot().Count(t => t.Package == Store.OwnPackage);
        Call(Form, "DropMarker", La(-300), Lo(500), 0.0); Pump(200);
        var mine = Store.Snapshot().FirstOrDefault(t => t.Package == Store.OwnPackage && Math.Abs(t.Event.Lat - La(-300)) < 1e-6);
        Check("layer filter", "a marker of my own is on the map too", () => mine != null);
        string own = Store.OwnPackage;
        string K(string uid) => LayerFilter.KindOf(Get(uid), own);
        Check("layer filter", "each item gets its kind: " + string.Join(", ", uids.Select(u => u + "=" + K(u))),
            () => K("LF-PLAYER") == "players" && K("LF-AI") == "units" && K("LF-HOST") == "units" && K("LF-NEU") == "markers" && K("LF-SPOT") == "markers"
                  && K("LF-ARMA") == "arma" && K("LF-API") == "api" && K("LF-API2") == "api" && K("LF-DRAW") == "drawings" && K("LF-SPI") == "spi"
                  && LayerFilter.KindOf(mine, own) == "mine");
        Check("layer filter", "<__armatak api=\"myew\"/> is read as the mod's tag, whatever else is in the element",
            () => Get("LF-API").Event.ApiSource == "myew" && Get("LF-API").Event.ArmaMarker == "hd_warning" && Get("LF-API2").Event.ApiSource == "medsys");
        Check("layer filter", "sides come from the CoT type or the 2525C symbol",
            () => LayerFilter.SideOf(Get("LF-PLAYER").Event) == "friendly" && LayerFilter.SideOf(Get("LF-HOST").Event) == "hostile" && LayerFilter.SideOf(Get("LF-NEU").Event) == "neutral"
                  && LayerFilter.SideOf(Get("LF-SPOT").Event) == null && LayerFilter.SideOf(new CotEvent { Type = "u-d-f", Sidc = "GHGPGLB--------" }) == "hostile");

        // The page.
        OpenTile("Layer filter");
        Check("layer filter", "the Layer filter tile opens its page, with everything shown", () => Page == "layers" && Map.Side.Title == "Layer filter" && PanelButton("Everything is shown") != null && Map.FilterHiddenCount == 0);
        SwitchItem Sw(string start) { Repaint(); return Map.Side.Items.OfType<SwitchItem>().FirstOrDefault(i => i.Text.TrimStart().StartsWith(start)); }
        Check("layer filter", "it has a switch for every side and kind, trails, labels and each mod's API markers, with counts (" + Sw("Hostile")?.Text + ", " + Sw("Other mods")?.Text + ")",
            () => new[] { "Friendly", "Hostile", "Neutral", "Unknown", "Players", "AI units", "My markers", "Others' markers", "Others' drawings", "Arma map markers", "Other mods", "SPIs", "Trails", "Labels", "myew", "medsys" }.All(n => Sw(n) != null)
                  && Sw("Other mods").Text.EndsWith("(2)") && Sw("myew").Text.EndsWith("(1)") && Sw("Hostile").Text.EndsWith("(" + (hostileBefore + 2) + ")"));
        CheckPageRender("layers");

        // Hide hostiles: units and markers on that side go; the pill says how many.
        Sw("Hostile").Click(Point.Empty, Map.Side)(); Pump(300); Repaint();
        bool HiddenNow(string uid) => !Map.Visible(Store.Snapshot()).Any(t => t.Event.Uid == uid);
        Check("layer filter", "unticking Hostile hides the hostile unit and the hostile API marker, nothing else",
            () => HiddenNow("LF-HOST") && HiddenNow("LF-API") && !HiddenNow("LF-AI") && !HiddenNow("LF-NEU") && !HiddenNow("LF-SPOT") && !LayerFilter.IsHidden("friendly"));
        Check("layer filter", "it is saved at once (HiddenLayers=hostile)", () => Settings.LoadFrom(Cfg.Path).HiddenLayers == "hostile");
        int nh = hostileBefore + 2;
        Check("layer filter", $"the page now offers Show everything and says {nh} items are hidden",
            () => PanelButton("Show everything") != null && Map.Side.Items.OfType<TextItem>().Any(t => t.Text.StartsWith(nh + " items are hidden")));
        Call(Form, "ClosePanel"); Pump(200); Map.CenterOn(lat0, lon0); Repaint();
        Check("layer filter", "hidden items are not drawn (no label) and can't be tapped",
            () => !Map.LastLabels.Contains("LF Hostile") && Map.LastLabels.Contains("LF Rifleman") && Call(Map, "NearestAt", Scr(La(300), Lo(200))) == null);
        Check("layer filter", $"a pill under the zoom buttons says \"{nh} hidden\"", () => Map.FilterHiddenCount == nh && !Map.FilterPillRect.IsEmpty && Buttons().ContainsKey("filter"));
        Capture("layer-filter-pill").Dispose();
        TapButton("filter"); Pump(300);
        Check("layer filter", "tapping the pill opens the Layer filter page", () => Page == "layers");

        // One mod's markers, drawings, and the selected item.
        Sw("medsys").Click(Point.Empty, Map.Side)(); Pump(300);
        Check("layer filter", "a mod's own switch hides only that mod's markers", () => HiddenNow("LF-API2") && !HiddenNow("LF-SPOT") && LayerFilter.IsHidden("api:medsys"));
        Sw("Others' drawings").Click(Point.Empty, Map.Side)(); Pump(300);
        Sw("My markers").Click(Point.Empty, Map.Side)(); Pump(300);
        Check("layer filter", "drawings and my own markers can be hidden too", () => HiddenNow("LF-DRAW") && HiddenNow(mine.Event.Uid));
        Sw("SPIs").Click(Point.Empty, Map.Side)(); Pump(300);
        Check("layer filter", "hiding SPIs hides the laser spot", () => HiddenNow("LF-SPI") && !HiddenNow("LF-AI"));
        Map.SelectedUid = "LF-HOST";
        Check("layer filter", "a selected item is always shown (opened from a list or a details page)", () => !HiddenNow("LF-HOST"));
        Map.SelectedUid = null;
        Check("layer filter", "you are always shown", () => Store.Self == null || !HiddenNow(Store.SelfUid));
        Sw("Trails").Click(Point.Empty, Map.Side)(); Pump(300);
        Sw("Labels").Click(Point.Empty, Map.Side)(); Pump(300);
        Check("layer filter", "the Trails and Labels switches are the same as the Trails and Labels tools", () => !Map.ShowTrails && !Map.ShowLabels && !Settings.LoadFrom(Cfg.Path).Trails && !Settings.LoadFrom(Cfg.Path).Labels);
        Sw("Labels").Click(Point.Empty, Map.Side)(); Pump(300);
        Map.Side.Scroll = 0; Shot("layer-filter");

        // Remembered between sessions.
        string saved = Settings.LoadFrom(Cfg.Path).HiddenLayers;
        LayerFilter.ShowAll();
        var f5 = new MainForm(Settings.LoadFrom(Cfg.Path)); f5.Dispose();
        Check("layer filter", "what is hidden is back after a restart (" + saved + ")",
            () => saved == "api:medsys,drawings,hostile,mine,spi" && LayerFilter.IsHidden("hostile") && LayerFilter.IsHidden("api:medsys") && LayerFilter.Hidden.Count == 5);
        string lfIni = Path.Combine(Out, "layers.ini");
        File.WriteAllText(lfIni, "HiddenLayers=Hostile, plugin:range-rings/rings ,bad value!,trails\n");
        var probe = new HashSet<string>(LayerFilter.Hidden); LayerFilter.Load(Settings.LoadFrom(lfIni).HiddenLayers);
        bool parsed = LayerFilter.IsHidden("hostile") && LayerFilter.IsHidden("plugin:range-rings/rings") && LayerFilter.Hidden.Count == 2;
        LayerFilter.Hidden.Clear(); foreach (var h in probe) LayerFilter.Hidden.Add(h);
        Check("layer filter", "HiddenLayers= is read leniently (case, spaces); odd values are dropped", () => parsed);

        // Show everything.
        Call(Form, "ShowPageNow", "layers"); Pump(200);
        PanelButton("Show everything").OnClick(); Pump(300); Repaint();
        Check("layer filter", "Show everything brings it all back and the pill goes",
            () => LayerFilter.Hidden.Count == 0 && Map.ShowTrails && Map.ShowLabels && uids.All(u => !HiddenNow(u)) && Map.FilterHiddenCount == 0 && !Buttons().ContainsKey("filter")
                  && Settings.LoadFrom(Cfg.Path).HiddenLayers == "");
        Call(Form, "ClosePanel"); Pump(100);
        foreach (var u in uids) Store.Remove(u);
        Map.Select(mine.Event.Uid); Pump(200); Tap(PanelButton("Delete from both maps").Rect); Pump(300);
        Call(Form, "ClosePanel"); Pump(100);
    }

    // v0.9.23 (Rob: "marks on the map should not stale out, only users who disconnect").
    static void MarkStaleChecks()
    {
        Call(Form, "ClosePanel"); Pump(100);
        double lat = 39.8545, lon = 25.2155;
        string Mark(string uid, string type, string callsign, string how, string detail, int staleSec) =>
            Ev(uid, type, lat, lon, callsign, detail, staleSec).Replace("how=\"m-g\"", "how=\"" + how + "\"");
        // All with a 1 s stale; only the users/units may go.
        Send(TeamPort, Mark("ST-MARK", "b-m-p-s-m", "Stale spot", "h-g-i-g-o", "<archive/>", 1));
        Send(TeamPort, Mark("ST-HOSTILE", "a-h-G", "Stale hostile", "h-e", "", 1));
        Send(TeamPort, Mark("ST-ARMA-OLD", "b-m-p-s-m", "Old ArmaTAK marker", "m-g", "<takv platform=\"ARMATAK\"/><color argb=\"-65536\"/>", 1));   // ArmaTAK before the fix: m-g, no track
        Send(TeamPort, Mark("ST-SYMBOL", "a-f-G-U-C-I", "Arma unit marker", "h-g-i-g-o", "<track course=\"90.0\" speed=\"0\"/>", 1));   // Arma NATO marker with a direction
        Send(TeamPort, Mark("ST-SHAPE", "u-d-c-c", "Stale circle", "h-e", "<shape><ellipse major=\"100\" minor=\"100\" angle=\"360\"/></shape>", 1));
        Send(TeamPort, Mark("ST-ROUTE", "b-m-r", "Stale route", "h-e", "<link uid=\"w1\" point=\"39.854,25.215\"/><link uid=\"w2\" point=\"39.855,25.216\"/>", 1));
        Send(TeamPort, Mark("ST-UNIT", "a-f-G-U-C-I", "Gone unit", "m-g", "<takv platform=\"ARMATAK\"/><track course=\"10\" speed=\"0\"/><__group name=\"Cyan\" role=\"Team Member\"/>", 1));
        Send(TeamPort, Mark("ST-USER", "a-f-G-U-C", "Gone ATAK user", "h-e", "<takv platform=\"ATAK-CIV\"/>", 1)
            .Replace("<contact callsign=\"Gone ATAK user\"/>", "<contact callsign=\"Gone ATAK user\" endpoint=\"*:-1:stcp\"/>"));
        var marks = new[] { "ST-MARK", "ST-HOSTILE", "ST-ARMA-OLD", "ST-SYMBOL", "ST-SHAPE", "ST-ROUTE" };
        Check("stale", "marks, a unit and a user all arrive with a 1 s stale time",
            () => WaitFor(() => marks.Concat(new[] { "ST-UNIT", "ST-USER" }).All(u => Get(u) != null)));
        Pump(2500);
        Check("stale", "a unit (ArmaTAK, with track) and a TAK user (contact endpoint) whose sender stops go stale and disappear",
            () => WaitFor(() => { Store.Expire(); return Get("ST-UNIT") == null && Get("ST-USER") == null; }, 4000));
        Store.Expire(); Pump(100);
        Check("stale", "markers, a hostile, an old-style ArmaTAK marker, an Arma unit marker, a circle and a route never go stale",
            () => marks.All(u => Get(u) != null && Get(u).ExpiresUtc == DateTime.MaxValue));
        // Taking a leftover mark off this map.
        Map.Select("ST-MARK"); Call(Form, "ShowPage", "details"); Pump(300);
        Check("stale", "a received mark's page has Remove from this map", () => Page == "details" && PanelButton("Remove from this map") != null);
        Shot("mark-remove");
        Tap(PanelButton("Remove from this map").Rect); Pump(300);
        Check("stale", "Remove from this map takes it off this map only (nothing sent)", () => Get("ST-MARK") == null && Get("ST-HOSTILE") != null);
        Send(TeamPort, Mark("ST-LIVE", "a-f-G-U-C-I", "Live unit", "m-g", "<takv platform=\"ARMATAK\"/><track course=\"10\" speed=\"0\"/>", 300));
        WaitFor(() => Get("ST-LIVE") != null);
        Map.Select("ST-LIVE"); Call(Form, "ShowPage", "details"); Pump(300);
        Check("stale", $"a live unit's page has no Remove from this map (page {Page}, selected {Map.SelectedUid})", () => Page == "details" && Map.SelectedUid == "ST-LIVE" && !Map.Side.Items.OfType<ButtonItem>().Any(b => b.Text.StartsWith("Remove from this map")));
        Call(Form, "ClosePanel"); Pump(100);
        // Marks TABTAK sends say a year, so ATAK/WinTAK keep them too.
        var now = DateTime.UtcNow;
        string mk = CotWriter.For(new CotEvent { Uid = "x", Type = "b-m-p-s-m", Lat = lat, Lon = lon, Callsign = "x", Time = now, Stale = now });
        string sh = CotShapes.Shape(new CotEvent { Uid = "s", Type = "u-d-f", Points = { new GeoPoint(1, 1), new GeoPoint(2, 2) } });
        Check("stale", "markers and shapes TABTAK sends carry a stale time a year ahead",
            () => DateTime.Parse(Attr(mk, "event", "stale")).ToUniversalTime() > now.AddDays(360) && DateTime.Parse(Attr(sh, "event", "stale")).ToUniversalTime() > now.AddDays(360));
        Send(TeamPort, Ev("DEL-ST-LIVE", "t-x-d-d", 0, 0, "", "<link uid=\"ST-LIVE\" relation=\"none\" type=\"a-f-G-U-C-I\"/>"));
        foreach (var u in marks) Send(TeamPort, Ev("DEL-" + u, "t-x-d-d", 0, 0, "", "<link uid=\"" + u + "\" relation=\"none\" type=\"b-m-p-s-m\"/>"));
        Check("stale", "a delete still removes a mark", () => WaitFor(() => marks.All(u => Get(u) == null)));
    }

    // ArmaTAK radio bridge messages (see armatak-private src/radio.rs).
    static string RadioState(bool tx, string active, string ptt, params (string id, string bas, string name, int ch, int chs, string label, string f, double vol, string ear, string src, string srcs)[] radios)
    {
        var now = DateTime.UtcNow;
        var sb = new StringBuilder();
        sb.Append($"<?xml version=\"1.0\" encoding=\"UTF-8\" ?><event type=\"y-a-r-s\" version=\"2.0\" how=\"h-e\" uid=\"T-SELF.radio\" time=\"{T(now)}\" start=\"{T(now)}\" stale=\"{T(now.AddSeconds(15))}\"><point ce=\"9999999\" le=\"9999999\" hae=\"0\" lat=\"0\" lon=\"0\" /><detail>");
        sb.Append($"<__tabtak_radio acre=\"1\" tx=\"{(tx ? 1 : 0)}\" active=\"{active}\" ptt=\"{ptt}\" ack=\"\" error=\"\">");
        foreach (var r in radios)
            sb.Append($"<radio id=\"{r.id}\" base=\"{r.bas}\" name=\"{r.name}\" on=\"1\" ch=\"{r.ch}\" chs=\"{r.chs}\" label=\"{r.label}\" txf=\"{r.f}\" rxf=\"{r.f}\" vol=\"{r.vol.ToString(System.Globalization.CultureInfo.InvariantCulture)}\" ear=\"{r.ear}\" src=\"{r.src}\" srcs=\"{r.srcs}\" />");
        sb.Append("</__tabtak_radio></detail></event>");
        return sb.ToString();
    }

    static (string, string, string, int, int, string, string, double, string, string, string)[] FiveRadios(int ch152 = 5, double vol = 0.6, string ear = "LEFT") => new[]
    {
        ("ACRE_PRC152_ID_1", "ACRE_PRC152", "AN/PRC-152", ch152, 99, "PLT NET", "60.1500", vol, ear, "TOPAUDIO", "INTAUDIO|TOPAUDIO"),
        ("ACRE_PRC117F_ID_1", "ACRE_PRC117F", "AN/PRC-117F", 2, 99, "COY NET", "45.0000", 1.0, "RIGHT", "", ""),
        ("ACRE_PRC343_ID_4", "ACRE_PRC343", "AN/PRC-343", 1, 256, "", "2400.0000", 1.0, "CENTER", "", ""),
        ("ACRE_PRC148_ID_2", "ACRE_PRC148", "AN/PRC-148", 3, 16, "FIRES", "50.2500", 0.8, "CENTER", "INTAUDIO", "INTAUDIO|TOPAUDIO|TOPSIDETON|SIDEAUDIO|SIDESIDETON"),
        ("ACRE_PRC152_ID_7", "ACRE_PRC152", "AN/PRC-152", 9, 99, "AIR", "251.0000", 0.5, "RIGHT", "INTAUDIO", "INTAUDIO|TOPAUDIO"),
    };

    static GridKey KduKey(int grid, string text)
    {
        Repaint(); // the page is rebuilt when ArmaTAK's state changes; keys get their places when it is painted
        var g = Map.Side.Items.OfType<KeyGridItem>().ElementAtOrDefault(grid);
        return g?.Keys.FirstOrDefault(k => k.Text == text);
    }

    static string LastRadioCmd(Action tap)
    {
        lock (Sent) Sent.Clear();
        tap(); Pump(250);
        return LastSent("y-a-r-c");
    }

    static void TakServerPageChecks()
    {
        // TAK Server link (Rob, v0.9.3): ArmaTAK hands each player the account for their side or Zeus slot.
        Call(Form, "ClosePanel"); Pump(100);
        OpenTile("TAK Server");
        Check("takserver", "TAK Server is on the main menu with server, ports, username and password", () => Page == "takserver"
            && Map.Side.Items.OfType<FieldItem>().Count() == 5 && Map.Side.Items.OfType<FieldItem>().Count(f => f.Password) == 1
            && PanelButton("Connect") != null && PanelButton("Forget") != null);
        var link = (TakServerLink)Field(Form, "_tak");
        // v0.9.20 built-in BLUFOR account. By now ArmaTAK has fed our position (we are "in Arma"): with the default
        // "when not in Arma" it steps aside; "always" puts it back; "never" keeps it off.
        Check("takserver", "the page shows the built-in BLUFOR account and its 'Use it' switch", () => PanelButton("Use it: when not in Arma") != null
            && Map.Side.Items.OfType<TextItem>().Any(t => t.Text.StartsWith("Built-in account armatak-blufor (BLUFOR) on tak.clearedhot.ca, certificate valid to")));
        Send(SelfPort, Ev("SELF-1", "a-f-G-U-C", 39.85, 25.2, "Me")); Pump(300);
        Call(Form, "UseTakServer"); Pump(200);
        Check("takserver", "in an Arma mission that hands out no account, the built-in account steps aside", () => WaitFor(() => link.Profile != null && link.Profile.IsEmpty && !link.Connected));
        if (Tester)
        {
        Tap(PanelButton("Use it: when not in Arma").Rect); Pump(300);
        Check("takserver", "'Use it: always' keeps the built-in account in such a mission", () => Live.TakBuiltIn == "always" && WaitFor(() => link.Profile != null && link.Profile.BuiltIn)
            && WaitFor(() => { Repaint(); return Map.Side.Items.OfType<TextItem>().First().Text.Contains("built into TABTAK (BLUFOR)"); }));
        Tap(PanelButton("Use it: always").Rect); Pump(300);
        Check("takserver", "'Use it: never' turns it off", () => Live.TakBuiltIn == "off" && WaitFor(() => link.Profile != null && link.Profile.IsEmpty));
        }
        // Back to the default for the guide's screenshot (still in Arma, so it stays off the server).
        Live.TakBuiltIn = "outside"; Call(Form, "UseTakServer"); ShowPageNow("takserver"); Map.Side.Scroll = 0; Repaint();
        Check("takserver", "with no account yet it is not connected", () => WaitFor(() => { Repaint(); return Map.Side.Items.OfType<TextItem>().First().Text.StartsWith("Not connected"); }));
        // For the guide: the fields as a player would fill them in (not connected).
        var tf = Map.Side.Items.OfType<FieldItem>().ToList();
        tf[0].Value = "tak.example.org"; tf[3].Value = "blue"; tf[4].Value = "password";
        Shot("takserver");
        Check("takserver", "the password is shown as dots", () => tf[4].Password);
        // A closed local port stands in for an unreachable TAK Server.
        int closed; { var l = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0); l.Start(); closed = ((System.Net.IPEndPoint)l.LocalEndpoint).Port; l.Stop(); }
        int before = Store.Snapshot().Count;
        Send(TeamPort, $"<event version=\"2.0\" uid=\"ARMATAK-TAKSERVER\" type=\"y-a-t-s\" how=\"m-g\" time=\"{DateTime.UtcNow:yyyy-MM-ddTHH:mm:ss.fffZ}\" start=\"{DateTime.UtcNow:yyyy-MM-ddTHH:mm:ss.fffZ}\" stale=\"{DateTime.UtcNow.AddMinutes(5):yyyy-MM-ddTHH:mm:ss.fffZ}\"><point lat=\"0\" lon=\"0\" hae=\"0\" ce=\"9999999\" le=\"9999999\"/><detail><__takserver host=\"127.0.0.1\" enrollPort=\"{closed}\" streamPort=\"{closed}\" username=\"zeus\" password=\"pw\" role=\"zeus\"/></detail></event>");
        Check("takserver", "ArmaTAK's account for the Zeus slot is taken up (and not drawn on the map)", () => WaitFor(() => link.Profile != null && link.Profile.Username == "zeus") && Store.Snapshot().Count == before);
        Check("takserver", "an unreachable TAK Server is reported and retried", () => WaitFor(() => { Repaint(); return link.Status.Contains("retrying"); }, 8000));
        Check("takserver", "the page names the account and the slot it came from", () => WaitFor(() => { Repaint(); return Map.Side.Items.OfType<TextItem>().First().Text.Contains("from ArmaTAK for your slot (Zeus)"); }));
        // Not connected: markers still go to ArmaTAK's chat input port.
        lock (Sent) Sent.Clear();
        Call(Form, "SendOut", CotWriter.Delete("tak-check", "b-m-p-s-m")); Pump(300);
        Check("takserver", "while not connected, markers and chat still go to ArmaTAK", () => LastSent("t-x-d-d") != null);
        // ArmaTAK has no account for the new slot: disconnect.
        Send(TeamPort, $"<event version=\"2.0\" uid=\"ARMATAK-TAKSERVER\" type=\"y-a-t-s\" how=\"m-g\" time=\"{DateTime.UtcNow:yyyy-MM-ddTHH:mm:ss.fffZ}\" start=\"{DateTime.UtcNow:yyyy-MM-ddTHH:mm:ss.fffZ}\" stale=\"{DateTime.UtcNow.AddMinutes(5):yyyy-MM-ddTHH:mm:ss.fffZ}\"><point lat=\"0\" lon=\"0\" hae=\"0\" ce=\"9999999\" le=\"9999999\"/><detail><__takserver host=\"\" enrollPort=\"\" streamPort=\"\" username=\"\" password=\"\" role=\"west\"/></detail></event>");
        Check("takserver", "no account for the slot: the link stops", () => WaitFor(() => link.Status.StartsWith("Not connected")));
        // ...and stays stopped even with the built-in account set to always: a player on another side never lands on BLUFOR.
        Live.TakBuiltIn = "always"; Call(Form, "UseTakServer"); Pump(300);
        Check("takserver", "'no account for your slot' never falls back to the built-in BLUFOR account", () => link.Profile != null && !link.Profile.BuiltIn && !link.Connected);
        Live.TakBuiltIn = "outside"; Live.Save();
        Call(Form, "ClosePanel"); Pump(100);
    }

    // ---------- Radios > WaveRelay (v0.9.9) ----------

    static string WrState(bool radio = true, string mode = "armatak", string bank = "32.0", string tx = "3,5,0,0", int active = 5, int slot = -1,
                          bool gw = false, string banks = "32.0|33.5", string mons = "<mon tg=\"1\" ear=\"L\" vol=\"1\" /><mon tg=\"2\" ear=\"BOTH\" vol=\"0.75\" /><mon tg=\"5\" ear=\"R\" vol=\"0.5\" />", string error = "")
    {
        var now = DateTime.UtcNow;
        return $"<?xml version=\"1.0\" encoding=\"UTF-8\" ?><event type=\"y-a-r-w\" version=\"2.0\" how=\"h-e\" uid=\"T-SELF.wr\" time=\"{T(now)}\" start=\"{T(now)}\" stale=\"{T(now.AddSeconds(15))}\"><point ce=\"9999999\" le=\"9999999\" hae=\"0\" lat=\"0\" lon=\"0\" /><detail>" +
               $"<__tabtak_wr mode=\"{mode}\" build=\"2026.11.11-pickup-v6 (ArmaTAK)\" radio=\"{(radio ? 1 : 0)}\" id=\"ACRE_MPU5_ID_1\" bank=\"{bank}\" active=\"{active}\" slot=\"{slot}\" tx=\"{tx}\" gw=\"{(gw ? 1 : 0)}\" txing=\"{(slot > 0 ? 1 : 0)}\" nodes=\"3\" banks=\"{banks}\" ack=\"\" error=\"{error}\">{mons}</__tabtak_wr></detail></event>";
    }

    static string WrMesh(double lat, double lon)
    {
        var now = DateTime.UtcNow;
        string N(string id, string name, string kind, double dLat, double dLon, int hops, int q, double mbps, string status, bool gw = false) =>
            $"<node id=\"{id}\" name=\"{name}\" kind=\"{kind}\" lat=\"{(lat + dLat).ToString("0.000000", System.Globalization.CultureInfo.InvariantCulture)}\" lon=\"{(lon + dLon).ToString("0.000000", System.Globalization.CultureInfo.InvariantCulture)}\" hops=\"{hops}\" q=\"{q}\" mbps=\"{mbps.ToString(System.Globalization.CultureInfo.InvariantCulture)}\" gw=\"{(gw ? 1 : 0)}\" status=\"{status}\" tg=\"5\" dist=\"0\" />";
        return $"<?xml version=\"1.0\" encoding=\"UTF-8\" ?><event type=\"y-a-r-m\" version=\"2.0\" how=\"h-e\" uid=\"T-SELF.wr.mesh\" time=\"{T(now)}\" start=\"{T(now)}\" stale=\"{T(now.AddSeconds(20))}\"><point ce=\"9999999\" le=\"9999999\" hae=\"0\" lat=\"0\" lon=\"0\" /><detail><__tabtak_wr_mesh>" +
               N("MPU5-Self-0001", "You", "player", 0, 0, 0, 100, 100, "ONLINE") +
               N("MPU5-Smith-1234", "1-1 Lead", "player", 0.01, 0.01, 1, 88, 100, "ONLINE", true) +
               N("GSA-2:41", "ACRE Ground Spike", "gsa", 0.02, -0.01, 1, 80, 100, "ONLINE") +
               N("MPU5-Jones-5678", "2-1", "player", 0.05, 0.03, 2, 52, 50, "DEGRADED") +
               N("MPU5-Brown-9999", "3-1", "player", 0.2, 0.2, -1, 0, 0, "OFFLINE") +
               "</__tabtak_wr_mesh></detail></event>";
    }

    /// <summary>A key on the WaveRelay page, scrolled into view.</summary>
    static GridKey WrKey(int grid, string text)
    {
        var k = KduKey(grid, text);
        if (k != null && (k.Rect.Bottom > Map.Height - 10 || k.Rect.Top < 54))
        {
            Map.Side.Scroll += k.Rect.Top - Map.Height / 2;
            k = KduKey(grid, text);
        }
        return k;
    }

    static void WaveRelayChecks()
    {
        lock (Sent) Sent.Clear();
        Tap(PanelButton("WaveRelay").Rect); Pump(300);
        Check("waverelay", "WaveRelay opens and asks ArmaTAK for the MPU-5 state", () => Page == "waverelay" && Attr(LastSent("y-a-r-c"), "__tabtak_radio_cmd", "cmd") == "wrGetState");
        Keep("radio-wrgetstate", LastSent("y-a-r-c"));
        Check("waverelay", "with no data yet, it says what ArmaTAK needs", () => Map.Side.Items.OfType<TextItem>().Any(x => x.Text.StartsWith("No MPU-5 data from ArmaTAK")));

        Send(TeamPort, WrState(mode: ""));
        Check("waverelay", "no MPU-5 radio mod: says it comes with Cole's Iceman ATAK Enhancements",
            () => WaitFor(() => { Repaint(); return Map.Side.Items.OfType<TextItem>().Any(x => x.Text.StartsWith("The MPU-5 radio isn't loaded")); }));
        Send(TeamPort, WrState(radio: false));
        Check("waverelay", "no MPU-5 carried: says so", () => WaitFor(() => { Repaint(); return Map.Side.Items.OfType<TextItem>().Any(x => x.Text.StartsWith("You carry no MPU-5")); }));

        int before = Store.Snapshot().Count;
        int harrisVersion = Store.Radio.Version;
        Send(TeamPort, WrState());
        Check("waverelay", "the MPU-5 state arrives (not drawn on the map, Harris untouched)",
            () => WaitFor(() => Store.WaveRelay.HasRadio && Store.WaveRelay.Tx[1] == 5) && Store.Snapshot().Count == before && Store.Radio.Version == harrisVersion);
        Pump(300); Repaint();
        var disp = Map.Side.Items.OfType<KduDisplayItem>().FirstOrDefault();
        Check("waverelay", "the display shows bank, nodes and TX1-TX4", () => disp != null && disp.Lines[0].StartsWith("BANK 32.0  3 NODES") && disp.Lines[1] == "TX1 TG3  TX2 TG5" && disp.Lines[2] == "TX3 --  TX4 --");
        var grid = Map.Side.Items.OfType<KeyGridItem>().ElementAtOrDefault(1);
        Check("waverelay", "16 talkgroups, tagged with TX slot and monitor ear/volume (TG16 EMERG)",
            () => grid != null && grid.Keys.Count == 16 && grid.Keys[4].Sub == "TX2 MON R 50%" && grid.Keys[1].Sub == "MON B 75%" && grid.Keys[0].Sub == "MON L" && grid.Keys[2].Sub == "TX1" && grid.Keys[15].Sub == "EMERG");

        // Select TG7, target TX3, SET TX3.
        Tap(WrKey(1, "TG7").Rect); Pump(200);
        Tap(WrKey(0, "TX3").Rect); Pump(200);
        string c = LastRadioCmd(() => Tap(WrKey(2, "SET TX3").Rect));
        Keep("radio-wrsettx", c);
        Check("waverelay", "SET TX3 puts the selected TG7 on TX3", () => Attr(c, "__tabtak_radio_cmd", "cmd") == "wrSetTx" && Attr(c, "__tabtak_radio_cmd", "value") == "3:7");
        c = LastRadioCmd(() => Tap(WrKey(2, "MONITOR").Rect));
        Check("waverelay", "MONITOR starts monitoring TG7", () => Attr(c, "__tabtak_radio_cmd", "cmd") == "wrMonitor" && Attr(c, "__tabtak_radio_cmd", "value") == "7:1");
        c = LastRadioCmd(() => Tap(WrKey(2, "EAR L").Rect));
        Check("waverelay", "EAR L puts TG7 in the left ear", () => Attr(c, "__tabtak_radio_cmd", "cmd") == "wrEar" && Attr(c, "__tabtak_radio_cmd", "value") == "7:L");
        c = LastRadioCmd(() => Tap(WrKey(2, "GATEWAY").Rect));
        Check("waverelay", "GATEWAY switches gateway on", () => Attr(c, "__tabtak_radio_cmd", "cmd") == "wrGateway" && Attr(c, "__tabtak_radio_cmd", "value") == "1");

        // TG2 is monitored at 75 %: VOL+ asks for 100 %, VOL- for 50 %.
        Tap(WrKey(1, "TG2").Rect); Pump(200);
        c = LastRadioCmd(() => Tap(WrKey(2, "VOL +").Rect));
        Check("waverelay", "VOL + raises TG2 from 75 % to 100 %", () => Attr(c, "__tabtak_radio_cmd", "cmd") == "wrVolume" && Attr(c, "__tabtak_radio_cmd", "value") == "2:1");
        c = LastRadioCmd(() => Tap(WrKey(2, "VOL −").Rect));
        Check("waverelay", "VOL − lowers it to 50 %", () => Attr(c, "__tabtak_radio_cmd", "value") == "2:0.5");
        c = LastRadioCmd(() => Tap(WrKey(2, "STOP MON").Rect));
        Check("waverelay", "STOP MON stops monitoring TG2", () => Attr(c, "__tabtak_radio_cmd", "cmd") == "wrMonitor" && Attr(c, "__tabtak_radio_cmd", "value") == "2:0");

        // TG5 is on TX2: with TX2 targeted the key clears it.
        Tap(WrKey(1, "TG5").Rect); Pump(200);
        Tap(WrKey(0, "TX2").Rect); Pump(200);
        c = LastRadioCmd(() => Tap(WrKey(2, "CLEAR TX2").Rect));
        Check("waverelay", "CLEAR TX2 empties TX2 when the selected TG is on it", () => Attr(c, "__tabtak_radio_cmd", "cmd") == "wrSetTx" && Attr(c, "__tabtak_radio_cmd", "value") == "2:0");

        // Bank: dial +1.0 +0.1, then Set bank.
        lock (Sent) Sent.Clear();
        Tap(WrKey(3, "+1.0").Rect); Pump(150); Tap(WrKey(3, "+0.1").Rect); Pump(150);
        Check("waverelay", "the bank keys dial a bank without sending it", () => LastSent("y-a-r-c") == null && PanelButton("Set bank 33.1") != null);
        c = LastRadioCmd(() => Tap(PanelButton("Set bank 33.1").Rect));
        Keep("radio-wrbank", c);
        Check("waverelay", "Set bank sends the new bank", () => Attr(c, "__tabtak_radio_cmd", "cmd") == "wrBank" && Attr(c, "__tabtak_radio_cmd", "value") == "33.1");
        c = LastRadioCmd(() => Tap(WrKey(4, "33.5").Rect));
        Check("waverelay", "a known bank is one tap", () => Attr(c, "__tabtak_radio_cmd", "cmd") == "wrBank" && Attr(c, "__tabtak_radio_cmd", "value") == "33.5");

        // ArmaTAK answers: the page follows it; TX shown while a slot is keyed; errors shown.
        Send(TeamPort, WrState(tx: "3,0,7,0", active: 7, slot: 3, gw: true, error: "TG-7 is on TX3, but the MPU-5 isn't tuned to it yet (retried when you talk)."));
        Check("waverelay", "the page redraws from ArmaTAK's answer: TG7 on TX3, TX while keyed, gateway on, ArmaTAK's error shown",
            () => WaitFor(() => { Repaint(); var d = Map.Side.Items.OfType<KduDisplayItem>().FirstOrDefault(); return d != null && d.Transmitting && d.Lines[2] == "TX3 TG7  TX4 --" && d.Lines[3] == "TX  TG7 on TX3" && d.Lines[4].StartsWith("GATEWAY ON")
                                          && Map.Side.Items.OfType<TextItem>().Any(x => x.Text.StartsWith("TG-7 is on TX3")); }));
        Send(TeamPort, WrState(tx: "3,0,7,0", active: 7));
        WaitFor(() => { Repaint(); return Map.Side.Items.OfType<KduDisplayItem>().Any(d => !d.Transmitting); });
        Map.Side.Scroll = 0; Tap(WrKey(1, "TG7").Rect); Pump(200); Map.Side.Scroll = 0;
        Shot("waverelay");

        // Mesh.
        lock (Sent) Sent.Clear();
        Tap(PanelButton("Mesh").Rect); Pump(300);
        c = LastSent("y-a-r-c");
        Keep("radio-wrmesh", c);
        Check("waverelay", "Mesh asks ArmaTAK for the mesh", () => Page == "waverelay-mesh" && Attr(c, "__tabtak_radio_cmd", "cmd") == "wrMesh");
        const double mLat = 32.45, mLon = 36.65;
        Send(TeamPort, WrMesh(mLat, mLon));
        Check("waverelay", "the mesh lists every node with hops, quality and throughput (out of reach shown as –)",
            () => WaitFor(() => { Repaint(); var tb = Map.Side.Items.OfType<TableItem>().FirstOrDefault(); return tb != null && tb.Rows.Count == 5 && tb.Rows[1].Cells[0] == "1-1 Lead · GW" && tb.Rows[1].Cells[2] == "88%"
                                          && tb.Rows[2].Cells[0] == "ACRE Ground Spike (spike)" && tb.Rows[3].Cells[3] == "50" && tb.Rows[4].Cells[1] == "–" && tb.Rows[0].Cells[1] == "you"; }));
        Check("waverelay", "mesh nodes are not drawn as contacts", () => Store.Snapshot().Count == before);
        Shot("waverelay-mesh");
        var row = Map.Side.Items.OfType<TableItem>().First().Rows[3];
        Tap(new Point((int)(row.Rect.X + row.Rect.Width / 2), (int)(row.Rect.Y + row.Rect.Height / 2))); Pump(200);
        Check("waverelay", "tapping a node shows it on the map", () => !Map.FollowSelf && Math.Abs(Map.View.CenterLat - (mLat + 0.05)) < 1e-4 && Math.Abs(Map.View.CenterLon - (mLon + 0.03)) < 1e-4);
        Tap(PanelButton("< WaveRelay").Rect); Pump(300);
        Tap(PanelButton("< Radios").Rect); Pump(300);
        Check("waverelay", "back to Radios", () => Page == "radios");
    }

    static void RadioChecks()
    {
        // Radios (Rob, v0.9.0): main-menu tile, Harris KDU for the player's ACRE radios through ArmaTAK's radio bridge.
        Call(Form, "ClosePanel"); Pump(100);
        OpenTile("Radios");
        Check("radios", "Radios is on the main menu and offers Harris and WaveRelay", () => Page == "radios" && PanelButton("Harris") != null && PanelButton("WaveRelay") != null);
        Shot("radios");
        WaveRelayChecks();
        Tap(PanelButton("Harris").Rect); Pump(300);
        Check("radios", "with no radio bridge yet, Harris says so", () => Page == "harris" && Map.Side.Items.OfType<TextItem>().Any(t => t.Text.StartsWith("No radio data from ArmaTAK")));
        string ask = LastRadioCmd(() => Tap(PanelButton("Ask ArmaTAK again").Rect));
        Keep("radio-getstate", ask);
        Check("radios", "Ask ArmaTAK again sends getState to ArmaTAK's chat input port", () => Attr(ask, "__tabtak_radio_cmd", "cmd") == "getState");

        int before = Store.Snapshot().Count;
        Send(TeamPort, RadioState(false, "ACRE_PRC152_ID_1", "ACRE_PRC117F_ID_1,ACRE_PRC343_ID_4,ACRE_PRC148_ID_2", FiveRadios()));
        Check("radios", "the radio state from ArmaTAK arrives: 5 radios (none of it drawn on the map)",
            () => WaitFor(() => Store.Radio.Radios.Count == 5) && Store.Snapshot().Count == before && Store.Snapshot().All(t => !t.Event.Type.StartsWith("y-")));
        Pump(300); Repaint();
        var tabs = Map.Side.Items.OfType<KeyGridItem>().FirstOrDefault();
        Check("radios", "the KDU shows a tab for each of the 5 radios, with ACTIVE and PTT 1-3 on them",
            () => tabs != null && tabs.Keys.Count == 5 && tabs.Keys[0].Text == "PRC-152 #1" && tabs.Keys[0].Sub == "ACTIVE" && tabs.Keys[0].On
                  && tabs.Keys[1].Sub == "PTT 1" && tabs.Keys[2].Sub == "PTT 2" && tabs.Keys[3].Sub == "PTT 3" && tabs.Keys[4].Sub.Trim() == "");
        var disp = Map.Side.Items.OfType<KduDisplayItem>().FirstOrDefault();
        Check("radios", "the display shows the active radio's channel, net, frequency, volume and ear",
            () => disp != null && disp.Lines.Any(l => l.Contains("CH 05") && l.Contains("PLT NET")) && disp.Lines.Any(l => l.Contains("TX 60.1500"))
                  && disp.Lines.Any(l => l.Contains("VOL ######----") && l.Contains("EAR L")) && disp.Lines.Any(l => l.Contains("ACTIVE") && l.Contains("Headset (top)")));
        Shot("harris");

        string c = LastRadioCmd(() => Tap(KduKey(1, "CH+").Rect));
        Keep("radio-chup", c);
        Check("radios", "CH+ asks ArmaTAK for the next channel", () => Attr(c, "__tabtak_radio_cmd", "cmd") == "setChannel" && Attr(c, "__tabtak_radio_cmd", "radio") == "ACRE_PRC152_ID_1" && Attr(c, "__tabtak_radio_cmd", "value") == "6");
        c = LastRadioCmd(() => Tap(KduKey(1, "CH-").Rect));
        Check("radios", "CH- the one before", () => Attr(c, "__tabtak_radio_cmd", "value") == "4");
        Tap(KduKey(1, "1").Rect); Pump(150); Tap(KduKey(1, "2").Rect); Pump(150);
        Check("radios", "typing 1 2 shows CH 12_ on the display", () => Map.Side.Items.OfType<KduDisplayItem>().First().Lines.Any(l => l.StartsWith("CH 12_")));
        c = LastRadioCmd(() => Tap(KduKey(1, "ENT").Rect));
        Check("radios", "ENT sends channel 12", () => Attr(c, "__tabtak_radio_cmd", "cmd") == "setChannel" && Attr(c, "__tabtak_radio_cmd", "value") == "12");
        c = LastRadioCmd(() => Tap(KduKey(1, "VOL+").Rect));
        Check("radios", "VOL+ raises the volume by 10 %", () => Attr(c, "__tabtak_radio_cmd", "cmd") == "volume" && Attr(c, "__tabtak_radio_cmd", "value") == "0.7");
        c = LastRadioCmd(() => Tap(KduKey(2, "EAR R").Rect));
        Check("radios", "EAR R puts the radio in the right ear", () => Attr(c, "__tabtak_radio_cmd", "cmd") == "ear" && Attr(c, "__tabtak_radio_cmd", "value") == "RIGHT");
        c = LastRadioCmd(() => Tap(KduKey(2, "AUDIO").Rect));
        Check("radios", "AUDIO switches the PRC-152 to its next audio source", () => Attr(c, "__tabtak_radio_cmd", "cmd") == "source" && Attr(c, "__tabtak_radio_cmd", "value") == "INTAUDIO");

        // Pick the fifth radio, put it on PTT 2 and make it active.
        Tap(Map.Side.Items.OfType<KeyGridItem>().First().Keys[4].Rect); Pump(300);
        Check("radios", "tapping the fifth radio's tab shows it", () => Map.Side.Items.OfType<KduDisplayItem>().First().Lines.Any(l => l.Contains("CH 09") && l.Contains("AIR")));
        c = LastRadioCmd(() => Tap(KduKey(2, "PTT 2").Rect));
        Keep("radio-ptt", c);
        Check("radios", "PTT 2 puts it on ACRE's alternate PTT key 2", () => Attr(c, "__tabtak_radio_cmd", "cmd") == "ptt" && Attr(c, "__tabtak_radio_cmd", "radio") == "ACRE_PRC152_ID_7" && Attr(c, "__tabtak_radio_cmd", "value") == "2");
        c = LastRadioCmd(() => Tap(KduKey(2, "MAKE ACTIVE").Rect));
        Check("radios", "MAKE ACTIVE makes it the radio on the main PTT key", () => Attr(c, "__tabtak_radio_cmd", "cmd") == "active" && Attr(c, "__tabtak_radio_cmd", "radio") == "ACRE_PRC152_ID_7");
        // ArmaTAK answers with the new state; the panel follows it, and shows TX while transmitting.
        Send(TeamPort, RadioState(true, "ACRE_PRC152_ID_7", "ACRE_PRC117F_ID_1,ACRE_PRC152_ID_7,ACRE_PRC343_ID_4", FiveRadios()));
        Check("radios", "the panel redraws from ArmaTAK's answer: PRC-152 #7 active on PTT 2, TX shown while transmitting",
            () => WaitFor(() => { Repaint(); var t = Map.Side.Items.OfType<KeyGridItem>().FirstOrDefault(); return t != null && t.Keys[4].Sub == "ACTIVE · PTT 2" && Map.Side.Items.OfType<KduDisplayItem>().First().Transmitting; }));

        // Channel list.
        c = LastRadioCmd(() => Tap(KduKey(2, "CH LIST").Rect));
        Check("radios", "CH LIST asks ArmaTAK for the channel list", () => Attr(c, "__tabtak_radio_cmd", "cmd") == "getChannels" && Page == "harris-ch");
        var now = DateTime.UtcNow;
        var chs = string.Concat(Enumerable.Range(1, 12).Select(n => $"<ch n=\"{n}\" label=\"{(n == 9 ? "AIR" : "NET " + n)}\" txf=\"{240 + n:0.0000}\" rxf=\"{240 + n:0.0000}\" />"));
        Send(TeamPort, $"<?xml version=\"1.0\"?><event type=\"y-a-r-l\" version=\"2.0\" how=\"h-e\" uid=\"T-SELF.radio.ACRE_PRC152_ID_7\" time=\"{T(now)}\" start=\"{T(now)}\" stale=\"{T(now.AddSeconds(60))}\"><point ce=\"9999999\" le=\"9999999\" hae=\"0\" lat=\"0\" lon=\"0\" /><detail><__tabtak_radio_channels radio=\"ACRE_PRC152_ID_7\">{chs}</__tabtak_radio_channels></detail></event>");
        Check("radios", "the channel list shows every channel by name", () => WaitFor(() => { Repaint(); var t = Map.Side.Items.OfType<TableItem>().FirstOrDefault(); return t != null && t.Rows.Count == 12 && t.Rows[8].Cells[1] == "AIR"; }));
        Shot("harris-channels");
        var row = Map.Side.Items.OfType<TableItem>().First().Rows[2];
        c = LastRadioCmd(() => Tap(new Point((int)(row.Rect.X + row.Rect.Width / 2), (int)(row.Rect.Y + row.Rect.Height / 2))));
        Check("radios", "tapping a channel switches to it", () => Attr(c, "__tabtak_radio_cmd", "cmd") == "setChannel" && Attr(c, "__tabtak_radio_cmd", "value") == "3" && Page == "harris");
        Call(Form, "ClosePanel"); Pump(100);
    }

    static bool Repaint2() { Repaint(); return true; }

    static void ShapeChecks()
    {
        const double lat0 = 39.853, lon0 = 25.208;
        double mLon = 1 / (111320.0 * Math.Cos(lat0 * Math.PI / 180)), mLat = 1 / 111320.0;
        Call(Form, "ClosePanel"); Pump(100);
        Map.FollowSelf = false; Map.CenterOn(lat0, lon0 - 400 * mLon); Map.View.Zoom = 15; Repaint();
        var realWas = MapView.RealCursor; var gameWas = MapView.GameHasFocus;
        MapView.GameHasFocus = () => false; MapView.RealCursor = () => Map.PointToScreen(_lastInput); Map.HidePointer();
        Directory.CreateDirectory(Path.Combine(Out, "guide"));
        var tb = new Settings().Toolbar.Split(',').ToList();
        Check("shapes", "Shapes is on the top bar, right after Drop marker", () => Buttons().ContainsKey("tool:shapes") && tb.IndexOf("shapes") == tb.IndexOf("marker") + 1);
        Check("shapes", "older settings get it once (SettingsVersion 9)", () =>
        {
            string f = Path.Combine(Out, "old-toolbar.ini");
            File.WriteAllText(f, "SettingsVersion=8\nToolbar=basemap,marker,rangebearing\n");
            return Settings.LoadFrom(f).Toolbar == "basemap,marker,shapes,rangebearing,mgrsgrid,emergency";   // + Emergency (SettingsVersion 11), MGRS grid (12)
        });

        // Circle: tap the centre, tap the edge.
        TapButton("tool:shapes");
        Check("shapes", "the Shapes tool starts drawing the last shape used (a circle the first time) and lists the five shapes",
            () => Map.Drawing != null && Map.Drawing.Kind == "circle" && Page == "shapes"
                  && new[] { "● Circle", "○ Rectangle", "○ Ellipse", "○ Polyline", "○ Free draw" }.All(t => PanelButton(t) != null));
        Check("shapes", "the banner says what to tap: " + Map.Drawing.Hint, () => Map.Drawing.Hint.Contains("tap the centre"));
        lock (Sent) Sent.Clear();
        TapAt(lat0, lon0);
        Hover(Scr(lat0, lon0 + 150 * mLon));
        var draft = Capture("shape-circle-draft");
        var dp = Scr(lat0, lon0 - 150 * mLon); var dc = draft.GetPixel(dp.X, dp.Y); draft.Dispose();
        Check("shapes", $"while drawing, the circle follows the pointer ({dc.R},{dc.G},{dc.B} on its far edge)", () => dc.R > 200 && dc.G < 80);
        TapAt(lat0, lon0 + 200 * mLon);
        string circle = LastSent("u-d-c-c"); Keep("marker-shape-circle", circle);
        string cUid = Attr(circle, "event", "uid");
        Check("shapes", $"the second tap sends a circle (u-d-c-c) to ArmaTAK, radius {Attr(circle, "ellipse", "major")} m (wanted 200)",
            () => circle != null && Math.Abs(Dv(Attr(circle, "ellipse", "major")) - 200) < 8 && Attr(circle, "ellipse", "minor") == Attr(circle, "ellipse", "major")
                  && Math.Abs(Dv(Attr(circle, "point", "lat")) - lat0) < 0.0001 && Attr(circle, "contact", "callsign") == "Circle 1"
                  && circle.Contains("<strokeColor value=") && circle.Contains("<archive/>") && !circle.Contains("<takv"));
        Check("shapes", "the finished circle opens on its own page, and drawing stops", () => Page == "details" && Map.SelectedUid == cUid && Map.Drawing == null);
        TopButtonsCheck("shapes");
        Shot("shape-details");
        var shot = Capture("shape-circle");
        var ep = Scr(lat0, lon0 - 200 * mLon); bool edge = false;
        for (int d = -3; d <= 3 && !edge; d++) { var c = shot.GetPixel(ep.X + d, ep.Y); edge = c.R > 200 && c.G < 80 && c.B < 80; }
        shot.Dispose();
        Check("shapes", "it is drawn on this map in its colour", () => edge);
        Tap(PanelButton("Blue").Rect); Pump(200);
        string cBlue = LastSent("u-d-c-c");
        Check("shapes", "Colour Blue re-sends it blue, same uid", () => Attr(cBlue, "strokeColor", "value") == unchecked((int)0xFF0060FF).ToString() && Attr(cBlue, "event", "uid") == cUid);
        var nf = Map.Side.Items.OfType<FieldItem>().First();
        Tap(nf.Rect); for (int i = 0; i < 12; i++) Type("\b"); Type("Danger area\r"); Pump(300);
        string cNamed = LastSent("u-d-c-c");
        Check("shapes", "Rename re-sends it with the new name", () => Attr(cNamed, "contact", "callsign") == "Danger area" && Attr(cNamed, "event", "uid") == cUid);
        lock (Sent) Sent.Clear();
        Tap(PanelButton("Publish").Rect); Pump(200);
        Check("shapes", "Publish sends it again", () => { lock (Sent) return Sent.Any(x => x.Contains(cUid)); });
        Tap(PanelButton("Move…").Rect); Pump(100);
        TapAt(lat0 + 100 * mLat, lon0); Pump(200);
        string cMoved = LastSent("u-d-c-c");
        Check("shapes", "Move… then a tap moves it there and re-sends it", () => Math.Abs(Dv(Attr(cMoved, "point", "lat")) - (lat0 + 100 * mLat)) < 0.0001);
        Check("shapes", "it is saved with your markers and reads back as a circle", () =>
        {
            var back = CotParser.Parse(File.ReadAllText(Path.Combine(Settings.UserDir, "mymarkers.cot"))).FirstOrDefault(e => e.Uid == cUid);
            return back != null && back.HasEllipse && Math.Abs(back.EllipseMajor - 200) < 8 && back.Callsign == "Danger area";
        });

        // Rectangle: pick it, tap two corners.
        Call(Form, "ClosePanel"); Pump(100);
        TapButton("tool:shapes"); Tap(PanelButton("○ Rectangle").Rect); Pump(100);
        Check("shapes", "choosing Rectangle is remembered (Shape=rectangle)", () => Map.Drawing.Kind == "rectangle" && Settings.LoadFrom(Cfg.Path).Shape == "rectangle");
        TapAt(lat0 - 100 * mLat, lon0 - 300 * mLon); TapAt(lat0 - 250 * mLat, lon0 - 100 * mLon);
        string rect = LastSent("u-d-r"); Keep("marker-shape-rectangle", rect);
        var rp = LinkPoints(rect);
        Check("shapes", $"two taps send a rectangle (u-d-r) with its four corners ({rp.Count} points)", () => rect != null && rp.Count == 4 && Attr(rect, "contact", "callsign") == "Rectangle 1");
        Check("shapes", "the next time, Shapes starts with the rectangle", () => { Call(Form, "ClosePanel"); Pump(100); TapButton("tool:shapes"); bool ok = Map.Drawing?.Kind == "rectangle"; return ok; });

        // Ellipse: centre, end of the long axis (300 m to the north-east), then the width (100 m).
        Tap(PanelButton("○ Ellipse").Rect); Pump(100);
        double e45 = 300 / Math.Sqrt(2);
        TapAt(lat0 - 50 * mLat, lon0 - 500 * mLon);
        TapAt(lat0 - 50 * mLat + e45 * mLat, lon0 - 500 * mLon + e45 * mLon);
        double w45 = 100 / Math.Sqrt(2);
        TapAt(lat0 - 50 * mLat - w45 * mLat, lon0 - 500 * mLon + w45 * mLon);
        string ell = LastSent("u-d-c-e"); Keep("marker-shape-ellipse", ell);
        Check("shapes", $"three taps send an ellipse (u-d-c-e): long half-axis {Attr(ell, "ellipse", "major")} m, short {Attr(ell, "ellipse", "minor")} m, angle {Attr(ell, "ellipse", "angle")}° (wanted 300, 100, 45)",
            () => ell != null && Math.Abs(Dv(Attr(ell, "ellipse", "major")) - 300) < 10 && Math.Abs(Dv(Attr(ell, "ellipse", "minor")) - 100) < 10 && Math.Abs(Dv(Attr(ell, "ellipse", "angle")) - 45) < 2);

        // Polyline: open, finished with the Finish button; then closed by tapping the first point.
        Call(Form, "ClosePanel"); Pump(100);
        TapButton("tool:shapes"); Tap(PanelButton("○ Polyline").Rect); Pump(100);
        TapAt(lat0 + 200 * mLat, lon0 - 600 * mLon); TapAt(lat0 + 250 * mLat, lon0 - 450 * mLon); TapAt(lat0 + 200 * mLat, lon0 - 300 * mLon);
        Hover(Scr(lat0 + 300 * mLat, lon0 - 250 * mLon));
        Check("shapes", "a polyline in progress offers Finish and Undo last point", () => PanelButton("Finish") != null && PanelButton("Undo last point") != null);
        Shot("shapes");
        lock (Sent) Sent.Clear();
        Tap(PanelButton("Finish").Rect); Pump(200);
        string line = LastSent("u-d-f"); Keep("marker-shape-polyline", line);
        Check("shapes", $"Finish sends an open polyline (u-d-f) with the three points ({LinkPoints(line).Count})", () => line != null && LinkPoints(line).Count == 3 && LinkPoints(line)[0] != LinkPoints(line)[2]);
        Call(Form, "ClosePanel"); Pump(100);
        TapButton("tool:shapes");
        Check("shapes", "the polyline is remembered as the last shape", () => Map.Drawing?.Kind == "polyline");
        TapAt(lat0 + 350 * mLat, lon0 - 600 * mLon); TapAt(lat0 + 450 * mLat, lon0 - 500 * mLon); TapAt(lat0 + 350 * mLat, lon0 - 400 * mLon);
        TapAt(lat0 + 350 * mLat, lon0 - 400 * mLon);   // the last point again: ends it
        string line2 = LastSent("u-d-f");
        Check("shapes", "tapping the last point again also finishes a polyline", () => line2 != null && LinkPoints(line2).Count == 3 && Attr(line2, "event", "uid") != Attr(line, "event", "uid"));
        Call(Form, "ClosePanel"); Pump(100);
        TapButton("tool:shapes");
        TapAt(lat0 - 300 * mLat, lon0 - 700 * mLon); TapAt(lat0 - 200 * mLat, lon0 - 600 * mLon); TapAt(lat0 - 300 * mLat, lon0 - 500 * mLon);
        TapAt(lat0 - 300 * mLat, lon0 - 700 * mLon);   // the first point: closes it
        string poly = LastSent("u-d-f"); Keep("marker-shape-polygon", poly); var pp = LinkPoints(poly);
        Check("shapes", $"tapping the first point closes it into a polygon ({pp.Count} points, first = last)", () => pp.Count == 4 && pp[0] == pp[3]);
        Check("shapes", "a closed polyline reads back closed", () => CotParser.Parse(poly)[0].Closed);

        // Free draw with taps only: tap, move the pointer, tap.
        Call(Form, "ClosePanel"); Pump(100);
        TapButton("tool:shapes"); Tap(PanelButton("○ Free draw").Rect); Pump(100);
        TapAt(lat0 - 400 * mLat, lon0 - 300 * mLon);
        Check("shapes", "free draw: after the first tap it follows the pointer", () => Map.Drawing.Following && Map.Drawing.Hint.Contains("tap to stop"));
        for (int i = 1; i <= 30; i++) Hover(Scr(lat0 - 400 * mLat + Math.Sin(i / 5.0) * 60 * mLat, lon0 - 300 * mLon + i * 10 * mLon));
        TapAt(lat0 - 400 * mLat, lon0);
        string free = LastSent("u-d-f"); Keep("marker-shape-free", free);
        Check("shapes", $"the second tap sends the free drawing as a polyline (u-d-f, {LinkPoints(free).Count} points)", () => free != null && LinkPoints(free).Count >= 20 && Attr(free, "contact", "callsign") == "Free draw 1");
        // ... and with a drag, where drags reach TABTAK.
        Call(Form, "ClosePanel"); Pump(100);
        TapButton("tool:shapes");
        var c0 = Map.View.CenterLat;
        var d0 = Scr(lat0 - 500 * mLat, lon0 - 300 * mLon);
        MouseEv("OnMouseDown", MouseButtons.Left, d0);
        for (int i = 1; i <= 20; i++) MouseEv("OnMouseMove", MouseButtons.Left, new Point(d0.X + i * 4, d0.Y + (i % 4)));
        MouseEv("OnMouseUp", MouseButtons.Left, new Point(d0.X + 84, d0.Y)); Pump(200);
        string free2 = LastSent("u-d-f");
        Check("shapes", "free draw also works with a drag, which draws instead of panning", () => free2 != null && Attr(free2, "event", "uid") != Attr(free, "event", "uid") && LinkPoints(free2).Count >= 8 && Map.View.CenterLat == c0);

        // Escape and Stop drawing.
        Call(Form, "ClosePanel"); Pump(100);
        TapButton("tool:shapes");
        TapAt(lat0, lon0 - 600 * mLon);
        typeof(Control).GetMethod("OnKeyDown", BindingFlags.NonPublic | BindingFlags.Instance).Invoke(Map, new object[] { new KeyEventArgs(Keys.Escape) }); Pump(100);
        Check("shapes", "Escape clears the shape in progress", () => Map.Drawing != null && Map.Drawing.Pts.Count == 0);
        Tap(PanelButton("Stop drawing").Rect); Pump(100);
        Check("shapes", "Stop drawing ends it; taps select things again", () => Map.Drawing == null && Page != "shapes");
        Capture("shapes-all");
        Shot("shapes-map");

        // Delete from all maps.
        var cs = Scr(Get(cUid).Event.Lat, Get(cUid).Event.Lon);
        Map.Select(cUid); Pump(200);
        lock (Sent) Sent.Clear();
        Tap(PanelButton("Delete from all maps").Rect); Pump(300);
        string cDel = LastSent("t-x-d-d"); Keep("marker-shape-delete", cDel);
        Check("shapes", "Delete from all maps sends a delete for the shape and removes it here", () => cDel != null && Attr(cDel, "link", "uid") == cUid && Get(cUid) == null);
        MapView.RealCursor = realWas; MapView.GameHasFocus = gameWas;
        Call(Form, "ClosePanel"); Pump(100);
    }

    static ButtonItem ExactButton(string text)
    {
        Repaint();
        var b = Map.Side.Items.OfType<ButtonItem>().First(x => x.Text == text);
        if (b.Rect.Bottom > Map.Height - 10 || b.Rect.Top < 54) { Map.Side.Scroll += b.Rect.Top - Map.Height / 2; Repaint(); b = Map.Side.Items.OfType<ButtonItem>().First(x => x.Text == text); }
        return b;
    }
    /// <summary>The text field right after the panel text that starts with this.</summary>
    static FieldItem FieldAfter(string textStart)
    {
        Repaint();
        var items = Map.Side.Items;
        int i = items.FindIndex(x => x is TextItem t && t.Text.StartsWith(textStart) || x is HeadingItem h && h.Text.StartsWith(textStart));
        return items.Skip(i + 1).OfType<FieldItem>().First();
    }
    static void TypeInto(FieldItem f, string text)
    {
        if (f.Rect.Bottom > Map.Height - 10 || f.Rect.Top < 54) { Map.Side.Scroll += f.Rect.Top - Map.Height / 2; Repaint(); }
        Tap(f.Rect); for (int i = 0; i < 30; i++) Type("\b"); Type(text);
    }
    static int SentIndex(string uid, string type) { lock (Sent) return Sent.FindLastIndex(x => x.Contains("uid=\"" + uid + "\"") && x.Contains("type=\"" + type)); }

    /// <summary>Rob (v0.9.15): build a CAS 9-line in TABTAK and send it in ATAK-MIL's form, for ArmaTAK's BCE bridge and ATAK-MIL.</summary>
    static void NineLineChecks()
    {
        const double lat0 = 39.866, lon0 = 25.232;
        double mLon = 1 / (111320.0 * Math.Cos(lat0 * Math.PI / 180)), mLat = 1 / 111320.0;
        Call(Form, "ClosePanel"); Pump(100);
        Map.FollowSelf = false; Map.CenterOn(lat0 - 300 * mLat, lon0 - 900 * mLon); Map.View.Zoom = 13; Repaint();
        Send(SelfPort, Ev("SELF-1", "a-f-G-U-C", lat0 - 1500 * mLat, lon0, "Me"));
        WaitFor(() => Store.Self?.Event.Uid == "SELF-1");
        Send(TeamPort, Ev("FR-9", "a-f-G-U-C-I", lat0 - 600 * mLat, lon0, "Bravo 2"));
        Send(TeamPort, Ev("HOS-9", "a-h-G-U-C-A", lat0, lon0, "BMP"));
        Check("9-line", "a hostile and a friendly near it are on the map", () => WaitFor(() => Get("HOS-9") != null && Get("FR-9") != null));

        OpenTile("9-line");
        Check("9-line", "the 9-line tile opens the builder", () => Page == "nineline" && PanelButton("Place target on map") != null && PanelButton("Send 9-line") != null);
        Tap(PanelButton("Send 9-line").Rect); Pump(200);
        Check("9-line", "Send with nothing set says what is missing and sends nothing", () => { Repaint(); return Map.Side.Items.OfType<TextItem>().Any(t => t.Text == "Place the target first."); });

        // Rob: a right-click option on hostile markers (and a long press, for the tablet).
        Call(Form, "ClosePanel"); Pump(100); Repaint();
        var hp = Scr(lat0, lon0);
        MouseEv("OnMouseDown", MouseButtons.Right, hp); MouseEv("OnMouseUp", MouseButtons.Right, hp); Pump(200); Repaint();
        Check("9-line", "right-click on a hostile opens a menu with 9-line on this… and Details", () => Map.ContextUid == "HOS-9" && Map.ContextMenu != null
              && Map.ContextMenu.Select(x => x.Label).SequenceEqual(new[] { "9-line on this…", "Details" }) && Map.ContextMenu.All(x => x.Rect.Width > 0));
        Shot("nineline-context");
        Tap(Map.ContextMenu[0].Rect); Pump(300);
        Check("9-line", "9-line on this… from the right-click menu starts a 9-line on that hostile", () => Map.ContextMenu == null && Page == "nineline"
              && Math.Abs((double)Field(Form, "_nlLat") - lat0) < 1e-6 && Math.Abs((double)Field(Form, "_nlLon") - lon0) < 1e-6);
        Call(Form, "ClosePanel"); Pump(100); Repaint();
        var fp = Scr(lat0 - 600 * mLat, lon0);
        MouseEv("OnMouseDown", MouseButtons.Right, fp); MouseEv("OnMouseUp", MouseButtons.Right, fp); Pump(200);
        Check("9-line", "right-click on a friendly opens no menu", () => Map.ContextMenu == null);
        MouseEv("OnMouseDown", MouseButtons.Left, hp); Thread.Sleep(700); MouseEv("OnMouseUp", MouseButtons.Left, hp); Pump(200); Repaint();
        Check("9-line", "a long press on a hostile opens the same menu (the tablet may not pass right-clicks)", () => Map.ContextUid == "HOS-9" && Map.ContextMenu?.Count == 2);
        typeof(Control).GetMethod("OnKeyDown", BindingFlags.NonPublic | BindingFlags.Instance).Invoke(Map, new object[] { new KeyEventArgs(Keys.Escape) }); Pump(100);
        Check("9-line", "Escape closes it", () => Map.ContextMenu == null);
        MouseEv("OnMouseDown", MouseButtons.Right, hp); MouseEv("OnMouseUp", MouseButtons.Right, hp); Pump(200); Repaint();
        Tap(Map.ContextMenu[1].Rect); Pump(300);
        Check("9-line", "Details opens the hostile's page", () => Page == "details" && Map.SelectedUid == "HOS-9");

        Call(Form, "ClosePanel"); Pump(100);
        Map.Select("HOS-9"); Pump(300);
        Check("9-line", "a hostile's page offers 9-line on this…", () => Page == "details" && PanelButton("9-line on this") != null);
        Tap(PanelButton("9-line on this").Rect); Pump(300);
        Check("9-line", "9-line on this… starts a 9-line on that hostile", () => Page == "nineline" && Math.Abs((double)Field(Form, "_nlLat") - lat0) < 1e-6 && Math.Abs((double)Field(Form, "_nlLon") - lon0) < 1e-6);

        // IP 4 km south-west, egress 3 km north.
        double ipLat = lat0 - 2828 * mLat, ipLon = lon0 - 2828 * mLon, egLat = lat0 + 3000 * mLat, egLon = lon0;
        Tap(PanelButton("Place IP on map").Rect); Pump(100);
        Check("9-line", "Place IP on map asks for a tap", () => Map.PlaceAt != null && Map.PlaceHint == "Tap the IP / BP.");
        TapAt(ipLat, ipLon); Pump(300);
        Check("9-line", "the IP is set and named (IP 1)", () => Page == "nineline" && Map.Side.Items.OfType<TextItem>().Any(t => t.Text.StartsWith("IP 1: ")));
        Tap(PanelButton("Place egress on map").Rect); Pump(100);
        TapAt(egLat, egLon); Pump(300);
        Check("9-line", "the egress point is set", () => Map.Side.Items.OfType<TextItem>().Any(t => t.Text.StartsWith("Egress 1: ")));
        Tap(PanelButton("Type 1").Rect); Pump(150);
        Tap(PanelButton("Mark:").Rect); Pump(300);
        Check("9-line", "Mark lists ATAK-MIL's 16 mark types", () => Page == "nineline-mark" && NineLine.MarkTypes.All(m => ExactButton(m) != null));
        Shot("nineline-mark");
        Tap(ExactButton("LASER").Rect); Pump(300);
        TypeInto(FieldAfter("Laser code"), "1789"); Pump(100);
        Tap(PanelButton("Munition:").Rect); Pump(300);
        Check("9-line", "Munition lists munitions by category", () => Page == "nineline-munition" && ExactButton("GBU-38") != null && ExactButton("2.75\" Flechette (M255)") != null);
        Shot("nineline-munition");
        Tap(ExactButton("GBU-38").Rect); Pump(300);
        Tap(PanelButton("R Pull").Rect); Pump(150);
        Tap(PanelButton("Altitude block off").Rect); Pump(150);
        Tap(PanelButton("Final attack heading off").Rect); Pump(150);
        TypeInto(FieldAfter("Danger close"), "jd"); Pump(100);
        TypeInto(FieldAfter("5  Description"), "BMP in the open"); Pump(100);
        lock (Sent) Sent.Clear();
        Tap(PanelButton("Send 9-line").Rect); Pump(300);
        Check("9-line", "a bad laser code (1789) is refused with the reason, nothing sent", () => { Repaint(); bool said = Map.Side.Items.OfType<TextItem>().Any(t => t.Text.StartsWith("Laser code 1789 is not valid")); lock (Sent) return said && Sent.Count == 0; });
        TypeInto(FieldAfter("Laser code"), "1688"); Pump(100);
        Map.Side.Focused = null; Map.Side.Scroll = 0; Shot("nineline");
        Tap(PanelButton("Send 9-line").Rect); Pump(500);
        string tgt = LastSent("a-h-G"), ip = LastSent("b-m-p-c-ip"), cp = LastSent("b-m-p-c-cp");
        string tUid = Attr(tgt, "event", "uid"), ipUid = Attr(ip, "event", "uid"), cpUid = Attr(cp, "event", "uid");
        Keep("marker-nineline-ip", ip); Keep("marker-nineline-cp", cp); Keep("marker-nineline-target", tgt);
        double decl = Magnetic.Declination(lat0, lon0);
        double l2 = Dv(Attr(tgt, "nineline", "line_2") ?? "NaN"), l3 = Dv(Attr(tgt, "nineline", "line_3") ?? "NaN");
        // What ArmaTAK's parse_nineline must read from it (checked by tools/armatak_conformance.py with ArmaTAK's own code).
        File.WriteAllText(Path.Combine(Out, "sent", $"{_saved:00}-marker-nineline-target.expect"),
            $"type_of_control=1\nmethod_of_attack=BOT\nip_name=IP 1\nip_uid={ipUid}\nmark_type=2\nlaser_code=1688\nfriendly_uid=FR-9\negress_name=Egress 1\negress_uid={cpUid}\negress_pull=R Pull\nblock_low=12000\nblock_high=15000\n" +
            $"munition_category=GBU\nmunition=GBU-38\nhas_fah=true\ndci=JD\ndescription=BMP in the open\ncallsign={Attr(tgt, "contact", "callsign")}\nsender=Me\n");
        Check("9-line", "Send sends the IP (b-m-p-c-ip) and egress (b-m-p-c-cp) first, then the target (a-h-G) with the 9-line",
            () => tgt != null && ip != null && cp != null && SentIndex(ipUid, "b-m-p-c-ip") < SentIndex(tUid, "a-h-G") && SentIndex(cpUid, "b-m-p-c-cp") < SentIndex(tUid, "a-h-G"));
        Check("9-line", $"the target names its IP and egress by uid, as ATAK-MIL does (line_1_uid {Attr(tgt, "nineline", "line_1_uid")}, line_9_uid {Attr(tgt, "nineline", "line_9_uid")})",
            () => Attr(tgt, "nineline", "line_1_uid") == ipUid && Attr(tgt, "nineline", "line_9_uid") == cpUid && Attr(tgt, "nineline", "line_1") == "IP 1" && Attr(tgt, "nineline", "line_9") == "Egress 1");
        Check("9-line", $"line 2 is magnetic (045°T - {decl:0.0}° = {45 - decl:0.0}°M; sent {l2:0.0}) and line 3 in metres ({l3:0} m)", () => Math.Abs(l2 - (45 - decl)) < 0.6 && Math.Abs(l3 - 4000) < 25);
        Check("9-line", "type of control, mark, laser code, pull, block, FAH, danger close as typed",
            () => Attr(tgt, "nineline", "cas_toc") == "1" && Attr(tgt, "nineline", "line_7") == "2" && Attr(tgt, "nineline", "line_7_code") == "1688" && Attr(tgt, "nineline", "line_9_pull") == "R Pull"
                  && Attr(tgt, "nineline", "line_9_blockL") == "12000" && Attr(tgt, "nineline", "line_9_blockH") == "15000" && Attr(tgt, "nineline", "hasFAH") == "true" && Attr(tgt, "nineline", "line_dci") == "JD");
        Check("9-line", "line 8 is the nearest friendly to the target (Bravo 2, not me)", () => Attr(tgt, "nineline", "closestUID") == "FR-9");
        Check("9-line", $"the munition goes in <nineLineMunitions> ({Attr(tgt, "weapon", "name")}) and the JTAC in <creator> ({Attr(tgt, "creator", "callsign")}, {Attr(tgt, "creator", "uid")})",
            () => tgt.Contains("<category name=\"GBU\"><weapon") && Attr(tgt, "weapon", "name") == "GBU-38[1]" && Attr(tgt, "creator", "callsign") == "Me" && Attr(tgt, "creator", "uid") == "SELF-1");
        Check("9-line", "it is named like ATAK-MIL's targets (TGT.dd.hhmmss)", () => System.Text.RegularExpressions.Regex.IsMatch(Attr(tgt, "contact", "callsign") ?? "", @"^TGT\.\d\d\.\d{6}$"));
        Check("9-line", "the target's page opens with the 9-line read out", () => Page == "details" && Map.SelectedUid == tUid
              && Map.Side.Items.OfType<TextItem>().Any(t => t.Text.Contains("7  Mark: LASER 1688") && t.Text.Contains("8  Friendlies: Bravo 2")));
        Shot("nineline-details");
        var run = Capture("nineline-run");
        var mid = Scr((ipLat + lat0) / 2, (ipLon + lon0) / 2); bool amber = false;
        for (int dx = -3; dx <= 3 && !amber; dx++) for (int dy = -3; dy <= 3 && !amber; dy++) { var c = run.GetPixel(mid.X + dx, mid.Y + dy); amber = c.R > 200 && c.G > 150 && c.G < 210 && c.B < 80; }
        run.Dispose();
        Check("9-line", "the run is drawn on the map: IP -> target in amber", () => amber);
        Check("9-line", "it is kept with your markers and reads back as the same 9-line", () =>
        {
            var back = CotParser.Parse(File.ReadAllText(Path.Combine(Settings.UserDir, "mymarkers.cot")));
            var t = back.FirstOrDefault(e => e.Uid == tUid);
            return t?.NineLine != null && t.NineLine.LaserCode == "1688" && t.NineLine.IpUid == ipUid && back.Any(e => e.Uid == ipUid) && back.Any(e => e.Uid == cpUid);
        });

        // Edit: the IP becomes Keyhole B; the old IP marker is deleted everywhere.
        Tap(PanelButton("Edit 9-line").Rect); Pump(300);
        Check("9-line", "Edit 9-line… opens it in the builder", () => Page == "nineline" && PanelButton("Send updated 9-line") != null);
        Tap(ExactButton("Keyhole B").Rect); Pump(200);
        lock (Sent) Sent.Clear();
        Tap(PanelButton("Send updated 9-line").Rect); Pump(500);
        string tgt2 = LastSent("a-h-G"); Keep("marker-nineline-keyhole", tgt2);
        string del = LastSent("t-x-d-d"); Keep("marker-nineline-ip-delete", del);
        Check("9-line", $"a keyhole IP goes as ATAK-MIL writes it: line_1 Keyhole B, no uid, heading 270.0, 8.0 NM for fixed wing ({Attr(tgt2, "nineline", "line_2")}, {Attr(tgt2, "nineline", "line_3")})",
            () => Attr(tgt2, "event", "uid") == tUid && Attr(tgt2, "nineline", "line_1") == "Keyhole B" && Attr(tgt2, "nineline", "line_1_uid") == "" && Attr(tgt2, "nineline", "line_2") == "270.0" && Attr(tgt2, "nineline", "line_3") == "8.0");
        Check("9-line", "the old IP marker is deleted from every map", () => del != null && Attr(del, "link", "uid") == ipUid && Get(ipUid) == null);

        // A 9-line from ATAK-MIL is read out on its target's page.
        Send(TeamPort, File.ReadAllText(Path.Combine(Repo, "tests", "data", "atakmil58_target_nineline.xml")));
        string capUid = "080c4ed5-4fbf-44e2-b1c5-d2f91ecb7de1";
        Check("9-line", "an ATAK-MIL 9-line arrives with its 9-line", () => WaitFor(() => Get(capUid)?.Event.NineLine != null));
        Call(Form, "ClosePanel"); Pump(100);
        Map.Select(capUid); Pump(300);
        Check("9-line", "its page reads the 9-line out (IP Park, mark LASER 1511, egress Pumphouse)", () => Page == "details"
              && Map.Side.Items.OfType<TextItem>().Any(t => t.Text.Contains("1  IP/BP: Park") && t.Text.Contains("7  Mark: LASER 1511") && t.Text.Contains("9  Egress: Pumphouse")) && !Map.Side.Items.OfType<ButtonItem>().Any(b => b.Text.StartsWith("Delete 9-line")));
        Shot("nineline-received");

        // Delete removes the target and its egress point everywhere.
        Call(Form, "ClosePanel"); Pump(100);
        Map.Select(tUid); Pump(300);
        lock (Sent) Sent.Clear();
        Tap(PanelButton("Delete 9-line from all maps").Rect); Pump(400);
        bool delT, delC; lock (Sent) { delT = Sent.Any(x => x.Contains("type=\"t-x-d-d") && x.Contains("uid=\"" + tUid + "\"")); delC = Sent.Any(x => x.Contains("type=\"t-x-d-d") && x.Contains("uid=\"" + cpUid + "\"")); }
        Check("9-line", "Delete 9-line deletes the target and its egress point from every map", () => delT && delC && Get(tUid) == null && Get(cpUid) == null);
        Call(Form, "ClosePanel"); Pump(100);
    }

    /// <summary>Rob (v0.9.32): "Add the TIC alert button". ATAK-form emergency out (with a confirm step), cancel, and alerts in.</summary>
    static void EmergencyChecks()
    {
        const double lat0 = 39.866, lon0 = 25.232;
        double mLat = 1 / 111320.0, mLon = 1 / (111320.0 * Math.Cos(lat0 * Math.PI / 180));
        Call(Form, "ClosePanel"); Pump(100);
        Send(SelfPort, Ev("SELF-1", "a-f-G-U-C", lat0, lon0, "Me"));
        WaitFor(() => Store.Self?.Event.Uid == "SELF-1");
        Map.FollowSelf = false; Map.CenterOn(lat0, lon0); Map.View.Zoom = 14; Repaint();
        Check("emergency", "it is on the default top bar, last (drawn next to the menu button)", () => new Settings().Toolbar.Split(',').Last() == "emergency" && Buttons().ContainsKey("tool:emergency"));
        string up; { string ini = Path.Combine(Out, "sos-upgrade.ini"); File.WriteAllText(ini, "SettingsVersion=10\nToolbar=basemap,contacts\n"); up = Settings.LoadFrom(ini).Toolbar; }
        Check("emergency", "a top bar saved by an older version gets it once, at the end (" + up + ")", () => up == "basemap,contacts,mgrsgrid,emergency");

        lock (Sent) Sent.Clear();
        TapButton("tool:emergency"); Pump(300);
        Check("emergency", "the top-bar button opens the Emergency page with TIC, 911 and Ring the bell", () => Page == "emergency"
              && PanelButton("Troops in contact (TIC)") != null && PanelButton("911 Alert") != null && PanelButton("Ring the bell") != null);
        Shot("emergency-send");
        Tap(PanelButton("Troops in contact (TIC)").Rect); Pump(300);
        Check("emergency", "choosing TIC asks to confirm and sends nothing yet", () => Page == "emergency-confirm:tic" && PanelButton("Send TROOPS IN CONTACT") != null
              && PanelButton("Send TROOPS IN CONTACT").Danger && !SentAny("b-a-o-"));
        Shot("emergency-confirm");
        Tap(PanelButton("Back (send nothing)").Rect); Pump(300);
        Check("emergency", "Back sends nothing", () => Page == "emergency" && !SentAny("b-a-o-") && Field(Form, "_sos") == null);

        Tap(PanelButton("Troops in contact (TIC)").Rect); Pump(300);
        Tap(PanelButton("Send TROOPS IN CONTACT").Rect); Pump(400);
        string tic = LastSent("b-a-o-opn"); Keep("emergency-tic", tic);
        Check("emergency", $"Send sends ATAK's troops-in-contact alert: uid <self>-9-1-1, b-a-o-opn, link to self, <emergency type=\"In Contact\"> ({Attr(tic, "event", "uid")})",
            () => tic != null && Attr(tic, "event", "uid") == "SELF-1-9-1-1" && Attr(tic, "link", "uid") == "SELF-1" && Attr(tic, "link", "relation") == "p-p"
                  && Attr(tic, "emergency", "type") == "In Contact" && Attr(tic, "contact", "callsign") == "Me-Alert" && Attr(tic, "event", "how") == "h-g-i-g-o");
        var te = CotParser.Parse(tic ?? "").FirstOrDefault();
        Check("emergency", "it is at my position and goes stale after 10 s, as ATAK's do", () => te != null && Math.Abs(te.Lat - lat0) < 1e-6 && Math.Abs(te.Lon - lon0) < 1e-6 && Math.Abs((te.Stale - te.Time).TotalSeconds - 10) < 0.1);
        Repaint();
        Check("emergency", "a red banner says my alert is out, and the top-bar button is lit", () => Map.AlertBannerRects.Any(b => b.Text.StartsWith("YOUR TROOPS IN CONTACT ALERT IS OUT")) && Store.Emergencies.Snapshot().Count == 0
              && _tools().First(t => t.Id == "emergency").IsActive());
        Shot("emergency-active");
        Capture("emergency-own-banner");
        typeof(MainForm).GetField("_sosSentAt", BindingFlags.NonPublic | BindingFlags.Instance).SetValue(Form, DateTime.UtcNow.AddSeconds(-6));
        lock (Sent) Sent.Clear();
        Check("emergency", "it is sent again every 5 s while it is up", () => WaitFor(() => SentAny("b-a-o-opn"), 2000));

        // Someone else's 911 (ATAK's own form), 800 m north-east.
        double aLat = lat0 + 560 * mLat, aLon = lon0 + 560 * mLon;
        Send(TeamPort, Ev("ANDROID-x", "a-f-G-U-C", aLat, aLon, "JUMP"));
        Send(TeamPort, $"<event version=\"2.0\" uid=\"ANDROID-x-9-1-1\" type=\"b-a-o-tbl\" how=\"h-g-i-g-o\" time=\"{T(DateTime.UtcNow)}\" start=\"{T(DateTime.UtcNow)}\" stale=\"{T(DateTime.UtcNow.AddSeconds(10))}\"><point lat=\"{aLat:0.000000}\" lon=\"{aLon:0.000000}\" hae=\"0\" ce=\"9999999\" le=\"9999999\"/><detail><link uid=\"ANDROID-x\" type=\"a-f-G-U-C\" relation=\"p-p\"/><contact callsign=\"JUMP-Alert\"/><emergency type=\"911 Alert\">JUMP</emergency></detail></event>");
        Check("emergency", "an ATAK 911 alert arrives and is not put on the map as a marker", () => WaitFor(() => Store.Emergencies.Snapshot().Count == 1) && Get("ANDROID-x-9-1-1") == null);
        Pump(400); Repaint();
        var ban = Map.AlertBannerRects.FirstOrDefault(b => b.Text.StartsWith("911 ALERT: JUMP"));
        Check("emergency", $"it gets its own red banner with range and bearing from me ({ban.Text})", () => ban.Text != null && ban.Text.Contains("045°") && System.Text.RegularExpressions.Regex.IsMatch(ban.Text, @"\d (m|km)\b") && !ban.Dismiss.IsEmpty);
        var shot = Capture("emergency-incoming");
        var ap = Scr(aLat, aLon); int red = 0;
        for (int dx = -34; dx <= 34; dx += 2) for (int dy = -34; dy <= 34; dy += 2) { var c = shot.GetPixel(Math.Max(0, Math.Min(shot.Width - 1, ap.X + dx)), Math.Max(0, Math.Min(shot.Height - 1, ap.Y + dy))); if (c.R > 180 && c.G < 70 && c.B < 70) red++; }
        shot.Dispose();
        Check("emergency", $"a red ring marks where the alert is ({red} red samples)", () => red > 10);
        Shot("emergency-alert");
        Tap(ban.Rect.X + 60 < ban.Dismiss.X ? new Point((int)ban.Rect.X + 60, (int)(ban.Rect.Y + ban.Rect.Height / 2)) : new Point((int)ban.Rect.X + 10, (int)ban.Rect.Y + 5)); Pump(300);
        Check("emergency", "tapping the banner centres the map on the alert and opens the sender's page", () => Math.Abs(Map.View.CenterLat - aLat) < 1e-5 && Math.Abs(Map.View.CenterLon - aLon) < 1e-5 && Map.SelectedUid == "ANDROID-x");
        Call(Form, "ClosePanel"); Pump(100); Repaint();
        ban = Map.AlertBannerRects.FirstOrDefault(b => b.Text.StartsWith("911 ALERT: JUMP"));
        Tap(ban.Dismiss); Pump(400); Repaint();
        Check("emergency", "× takes the banner down here; the alert stays on the Emergency page", () => !Map.AlertBannerRects.Any(b => b.Text.StartsWith("911 ALERT")) && Store.Emergencies.Snapshot().Count == 1);
        OpenTile("Emergency"); Pump(200);
        Check("emergency", "the Emergency page lists it and offers Cancel my alert", () => Page == "emergency" && Map.Side.Items.OfType<TextItem>().Any(t => t.Text.StartsWith("911 ALERT: JUMP")) && PanelButton("Cancel my alert") != null);
        Shot("emergency");
        Send(TeamPort, $"<event version=\"2.0\" uid=\"ANDROID-x-9-1-1\" type=\"b-a-o-can\" how=\"h-g-i-g-o\" time=\"{T(DateTime.UtcNow)}\" start=\"{T(DateTime.UtcNow)}\" stale=\"{T(DateTime.UtcNow.AddSeconds(10))}\"><point lat=\"{aLat:0.000000}\" lon=\"{aLon:0.000000}\" hae=\"0\" ce=\"9999999\" le=\"9999999\"/><detail><emergency cancel=\"true\">JUMP</emergency></detail></event>");
        Check("emergency", "the sender's cancel (b-a-o-can) takes it down", () => WaitFor(() => Store.Emergencies.Snapshot().Count == 0));

        lock (Sent) Sent.Clear();
        Tap(PanelButton("Cancel my alert").Rect); Pump(400);
        string can = LastSent("b-a-o-can"); Keep("emergency-cancel", can);
        Check("emergency", "Cancel my alert sends ATAK's cancel (b-a-o-can, same uid, cancel=\"true\") and the banner goes", () => can != null && Attr(can, "event", "uid") == "SELF-1-9-1-1"
              && Attr(can, "emergency", "cancel") == "true" && Field(Form, "_sos") == null && NoBanners());
        lock (Sent) Sent.Clear(); Pump(5500);
        Check("emergency", "nothing more is sent after the cancel", () => !SentAny("b-a-o-opn"));
        Call(Form, "ClosePanel"); Pump(100);
    }

    /// <summary>Rob (v0.9.34): "Add a MEDEVAC/CASEVAC tool". ATAK's 9-line MEDEVAC (b-r-f-h-c + _medevac_) out, read back, and received.</summary>
    static void MedevacChecks()
    {
        const double lat0 = 39.866, lon0 = 25.232;
        double mLat = 1 / 111320.0, mLon = 1 / (111320.0 * Math.Cos(lat0 * Math.PI / 180));
        Call(Form, "ClosePanel"); Pump(100);
        Send(SelfPort, Ev("SELF-1", "a-f-G-U-C", lat0, lon0, "Me"));
        WaitFor(() => Store.Self?.Event.Uid == "SELF-1");
        Map.FollowSelf = false; Map.CenterOn(lat0 + 300 * mLat, lon0); Map.View.Zoom = 14; Repaint();
        typeof(MainForm).GetField("_med", BindingFlags.NonPublic | BindingFlags.Instance).SetValue(Form, null);

        lock (Sent) Sent.Clear();
        OpenTile("MEDEVAC");
        Check("medevac", "the MEDEVAC tile opens the request form, its pick-up site on my position", () => Page == "medevac" && PanelButton("Send MEDEVAC request") != null && PanelButton("Move on map") != null
              && Math.Abs((double)Field(Form, "_medLat") - lat0) < 1e-6 && Math.Abs((double)Field(Form, "_medLon") - lon0) < 1e-6);
        Tap(PanelButton("Send MEDEVAC request").Rect); Pump(300);
        Check("medevac", "Send with no patients says so and sends nothing", () => { Repaint(); return Map.Side.Items.OfType<TextItem>().Any(t => t.Text.StartsWith("Add at least one patient")) && !SentAny("b-r-f-h-c"); });

        Tap(ExactButton("CASEVAC").Rect); Pump(200);
        Check("medevac", "CASEVAC switches the request and its title", () => ((Medevac)Field(Form, "_med")).Casevac && ((Medevac)Field(Form, "_med")).Title == "CASEVAC 1" && PanelButton("Send CASEVAC request") != null);
        double sLat = lat0 + 400 * mLat, sLon = lon0 + 200 * mLon;
        Tap(PanelButton("Move on map").Rect); Pump(100);
        Check("medevac", "Move on map asks for a tap on the pick-up site", () => Map.PlaceAt != null && Map.PlaceHint == "Tap the pick-up site (HLZ).");
        TapAt(sLat, sLon); Pump(300);
        Check("medevac", "line 1 shows the site's MGRS", () => Page == "medevac" && Map.Side.Items.OfType<TextItem>().Any(t => t.Text.StartsWith(Mgrs.FromLatLon((double)Field(Form, "_medLat"), (double)Field(Form, "_medLon")))));
        TypeInto(FieldAfter("Frequency"), "38.90"); Pump(50);
        TypeInto(FieldAfter("Call sign"), "Dustoff 6"); Pump(50);
        Tap(PanelButton("A Urgent").Rect); Pump(150); Tap(PanelButton("A Urgent").Rect); Pump(150);
        Tap(PanelButton("C Routine").Rect); Pump(150);
        Check("medevac", "+ counts patients (A Urgent: 2)", () => PanelButton("A Urgent: 2") != null && ((Medevac)Field(Form, "_med")).Urgent == 2);
        Tap(PanelButton("B Hoist").Rect); Pump(150);
        Tap(PanelButton("L Litter").Rect); Pump(150); Tap(PanelButton("L Litter").Rect); Pump(150);
        Tap(PanelButton("A Ambulatory").Rect); Pump(150);
        Tap(PanelButton("P - Possible").Rect); Pump(150);
        Tap(PanelButton("C - Smoke").Rect); Pump(150);
        Tap(PanelButton("A Military (own)").Rect); Pump(150); Tap(PanelButton("A Military (own)").Rect); Pump(150);
        Tap(PanelButton("F Child").Rect); Pump(150);
        var minus = Map.Side.Items.OfType<ButtonItem>().SkipWhile(b => !b.Text.StartsWith("F Child")).Skip(1).First();
        if (minus.Rect.Bottom > Map.Height - 10 || minus.Rect.Top < 54) { Map.Side.Scroll += minus.Rect.Top - Map.Height / 2; Repaint(); minus = Map.Side.Items.OfType<ButtonItem>().SkipWhile(b => !b.Text.StartsWith("F Child")).Skip(1).First(); }
        Tap(minus.Rect); Pump(150);
        Check("medevac", "− takes one off (F Child back to 0)", () => ((Medevac)Field(Form, "_med")).Child == 0 && PanelButton("F Child: 0") != null);
        Tap(PanelButton("S Slope").Rect); Pump(150);
        Tap(PanelButton("Slope faces N").Rect); Pump(150);
        Check("medevac", "line 9 slope, its direction turns with a tap (E)", () => ((Medevac)Field(Form, "_med")).Slope && ((Medevac)Field(Form, "_med")).SlopeDir == "E");
        TypeInto(FieldAfter("Obstacles"), "wires north"); Pump(50);
        Tap(PanelButton("Add casualty (ZMIST)").Rect); Pump(300);
        Check("medevac", "Add casualty opens a ZMIST card", () => Page == "medevac-zmist:0");
        TypeInto(FieldAfter("Z  Zap"), "AB1234"); TypeInto(FieldAfter("M  Mech"), "GSW"); TypeInto(FieldAfter("I  Inj"), "left leg"); TypeInto(FieldAfter("T  Treat"), "TQ 1120"); Pump(50);
        Shot("medevac-zmist");
        Tap(PanelButton("Back to the request").Rect); Pump(300);
        Check("medevac", "the card is listed on the request", () => Page == "medevac" && PanelButton("ZMIST1: AB1234 · GSW · left leg") != null);
        Map.Side.Scroll = 0; Repaint();
        Shot("medevac");

        lock (Sent) Sent.Clear();
        Tap(PanelButton("Send CASEVAC request").Rect); Pump(400);
        string mx = LastSent("b-r-f-h-c"); Keep("medevac", mx);
        Check("medevac", $"Send sends ATAK's MEDEVAC CoT: b-r-f-h-c, line 2 call sign as contact, <_medevac_> title/casevac/freq ({Attr(mx, "_medevac_", "title")})",
            () => mx != null && Attr(mx, "event", "how") == "h-g-i-g-o" && Attr(mx, "contact", "callsign") == "Dustoff 6" && Attr(mx, "_medevac_", "title") == "CASEVAC 1"
                  && Attr(mx, "_medevac_", "casevac") == "true" && Attr(mx, "_medevac_", "freq") == "38.90" && Attr(mx, "link", "uid") == "SELF-1");
        Check("medevac", "lines 3-9 in ATAK's attributes (urgent 2, routine 1, hoist, litter 2, ambulatory 1, security 1, hlz_marking 2, us_military 2, slope E)",
            () => Attr(mx, "_medevac_", "urgent") == "2" && Attr(mx, "_medevac_", "routine") == "1" && Attr(mx, "_medevac_", "priority") == null && Attr(mx, "_medevac_", "hoist") == "true"
                  && Attr(mx, "_medevac_", "litter") == "2" && Attr(mx, "_medevac_", "ambulatory") == "1" && Attr(mx, "_medevac_", "security") == "1" && Attr(mx, "_medevac_", "hlz_marking") == "2"
                  && Attr(mx, "_medevac_", "us_military") == "2" && Attr(mx, "_medevac_", "child") == null && Attr(mx, "_medevac_", "terrain_slope_dir") == "E" && Attr(mx, "_medevac_", "obstacles") == "wires north");
        Check("medevac", "the ZMIST card rides in <zMistsMap>", () => Attr(mx, "zMist", "title") == "ZMIST1" && Attr(mx, "zMist", "m") == "GSW" && Attr(mx, "zMist", "t") == "TQ 1120");
        var me = CotParser.Parse(mx ?? "").FirstOrDefault();
        Check("medevac", $"at the pick-up site I tapped, never stale (a mark) ({(me == null ? double.NaN : GeoMath.Distance(me.Lat, me.Lon, sLat, sLon)):0.0} m off the tap)", () => me != null && GeoMath.Distance(me.Lat, me.Lon, sLat, sLon) < 15 && (me.Stale - me.Time).TotalDays > 300);
        string uid = me?.Uid;
        Pump(300); Repaint();
        Check("medevac", "after sending, its page reads the request out with Edit and Delete", () => Page == "details" && Map.SelectedUid == uid && PanelButton("Edit request") != null
              && PanelButton("Delete request from all maps") != null && Map.Side.Items.OfType<TextItem>().Any(t => t.Text.Contains("3  Precedence: 2 x A Urgent, 1 x C Routine") && t.Text.Contains("ZMIST1:")));
        Shot("medevac-details");
        Call(Form, "ClosePanel"); Pump(100);
        var shot = Capture("medevac-map");
        var sp = Scr(sLat, sLon); int red = 0, white = 0;
        for (int dx = -10; dx <= 10; dx++) for (int dy = -10; dy <= 10; dy++) { var c = shot.GetPixel(sp.X + dx, sp.Y + dy); if (c.R > 180 && c.G < 60 && c.B < 60) red++; if (c.R > 235 && c.G > 235 && c.B > 235) white++; }
        shot.Dispose();
        Check("medevac", $"drawn as a red cross on white ({red} red, {white} white px) labelled with its title", () => red > 20 && white > 20 && Store.Snapshot().First(t => t.Event.Uid == uid).Event.DisplayName == "CASEVAC 1");
        Check("medevac", "kept with my markers (survives a restart)", () => File.ReadAllText(Path.Combine(Settings.UserDir, "mymarkers.cot")).Contains("<_medevac_"));

        // An ATAK request (MedicalDetailHandler's form) from someone else.
        double rLat = lat0 - 500 * mLat, rLon = lon0 - 300 * mLon;
        Send(TeamPort, $"<event version=\"2.0\" uid=\"atak-med-1\" type=\"b-r-f-h-c\" how=\"h-g-i-g-o\" time=\"{T(DateTime.UtcNow)}\" start=\"{T(DateTime.UtcNow)}\" stale=\"{T(DateTime.UtcNow.AddDays(1))}\"><point lat=\"{rLat:0.000000}\" lon=\"{rLon:0.000000}\" hae=\"9999999.0\" ce=\"9999999.0\" le=\"9999999.0\"/><detail><contact callsign=\"Med9Line\"/><link uid=\"ANDROID-x\" type=\"a-f-G-U-C\" parent_callsign=\"JUMP\" relation=\"p-p\"/><_flow-tags_ AndroidMedicalLine=\"x\"/><_medevac_ casevac=\"false\" title=\"MED.16.112000\" freq=\"42.25\" urgent=\"1\" priority=\"1\" equipment_none=\"true\" litter=\"1\" ambulatory=\"1\" security=\"2\" hlz_marking=\"1\" nonus_civilian=\"2\" terrain_rough=\"true\"><zMistsMap><zMist title=\"ZMIST1\" z=\"\" m=\"Blast\" i=\"arm\" s=\"\" t=\"\"/></zMistsMap></_medevac_><archive/></detail></event>");
        Check("medevac", "an ATAK MEDEVAC request arrives and pops a toast naming it and the sender", () => WaitFor(() => Get("atak-med-1") != null && (Map.Toast ?? "").StartsWith("MEDEVAC request: MED.16.112000 from JUMP")));
        Repaint();
        Capture("medevac-toast").Dispose();
        ((Action)Map.ToastClicked)(); Pump(400); Repaint();
        Check("medevac", "tapping the toast opens it: all nine lines read out, no Edit (not mine)", () => Page == "details" && Map.SelectedUid == "atak-med-1" && !Map.Side.Items.OfType<ButtonItem>().Any(b => b.Text.StartsWith("Edit request"))
              && Map.Side.Items.OfType<TextItem>().Any(t => t.Text.Contains("6  Security: E - Enemy troops") && t.Text.Contains("7  Marking: B - Pyrotechnic") && t.Text.Contains("9  Terrain: R Rough") && t.Text.Contains("M Blast")));
        Shot("medevac-received");

        lock (Sent) Sent.Clear();
        Call(Form, "ClosePanel"); Pump(100);
        Map.Select(uid); Pump(300);
        Tap(PanelButton("Delete request from all maps").Rect); Pump(400);
        string del = LastSent("t-x-d-d");
        Check("medevac", "Delete request from all maps sends a delete for it and takes it off this map", () => del != null && Attr(del, "link", "uid") == uid && Get(uid) == null);
        Call(Form, "ClosePanel"); Pump(100);
    }

    /// <summary>Rob (v0.9.35): "ensure the pilots stream is attached to their CoT icon". ArmaTAK's &lt;__video&gt; on an aircraft.</summary>
    static void VideoChecks()
    {
        const double lat0 = 39.866, lon0 = 25.232;
        double mLat = 1 / 111320.0;
        Call(Form, "ClosePanel"); Pump(100);
        string ce = "<__video><ConnectionEntry protocol=\"rtsp\" path=\"/8d8e30cb-202b-4772-b50e-687651b317e3\" address=\"map.clearedhot.ca\" port=\"8554\" uid=\"TGP-PILOT\" alias=\"Hawg 1 (A-10C)\" roverPort=\"-1\" rtspReliable=\"0\" ignoreEmbeddedKLV=\"False\" networkTimeout=\"0\" bufferTime=\"-1\"/></__video>";
        Send(TeamPort, Ev("TGP-PILOT", "a-f-A-M-F-A", lat0 + 600 * mLat, lon0, "Hawg 1 (A-10C)", "<track course=\"90\" speed=\"120\"/>" + ce));
        Check("video", "an aircraft contact with ArmaTAK's <__video> arrives with its stream address", () => WaitFor(() => Get("TGP-PILOT")?.Event.Video?.Url == "rtsp://map.clearedhot.ca:8554/8d8e30cb-202b-4772-b50e-687651b317e3"));
        Map.Select("TGP-PILOT"); Pump(300); Repaint();
        Check("video", "its page has Watch video (first), the address and Copy video address", () => Page == "details" && PanelButton("▶ Watch video") != null && PanelButton("Copy video address") != null
              && Map.Side.Items.OfType<TextItem>().Any(t => t.Text == "Video: rtsp://map.clearedhot.ca:8554/8d8e30cb-202b-4772-b50e-687651b317e3"));
        Shot("video-details");
        var items = Map.ContextItems(Get("TGP-PILOT").Event);
        Check("video", "right-click / long press on the aircraft offers Watch video and Details", () => items.Count >= 2 && items[0].Label == "▶ Watch video" && items.Any(i => i.Label == "Details"));
        Send(TeamPort, Ev("NO-VIDEO", "a-f-A-M-F-A", lat0 + 650 * mLat, lon0, "Hawg 2"));
        WaitFor(() => Get("NO-VIDEO") != null);
        Check("video", "no stream: no Watch video and no menu", () => Map.ContextItems(Get("NO-VIDEO").Event).Count == 0);
        Send(TeamPort, Ev("BAD-VIDEO", "a-f-A-M-F-A", lat0 + 700 * mLat, lon0, "Hawg 3", "<__video url=\"file:///C:/Windows/System32/calc.exe\"/>"));
        WaitFor(() => Get("BAD-VIDEO") != null);
        Check("video", "a non-stream address (file:, a program) is never offered", () => Get("BAD-VIDEO").Event.Video == null);
        string player = Path.Combine(Path.GetTempPath(), "ffplay.exe");
        File.WriteAllText(player, "");
        Check("video", "VideoPlayer= setting is the player used when the file exists", () => VideoFeed.FindPlayer(player) == player);
        File.Delete(player);
        Call(Form, "ClosePanel"); Pump(100);
    }

    static bool NoBanners() { Repaint(); return !Map.AlertBannerRects.Any(); }
    static bool SentAny(string type) { lock (Sent) return Sent.Any(x => x.Contains("type=\"" + type)); }
    static List<ToolDef> _tools() => (List<ToolDef>)Field(Form, "_tools");

    /// <summary>Rob (v0.8.8): his Salkhad DTED is built in and is the default elevation.</summary>
    static void DtedChecks()
    {
        if (!ElevationGrid.HasBuiltIn)
        {
            // Public build: no built-in Salkhad DTED. The own-position box still never shows a ground height.
            Results.Add("SKIP  DTED          built-in Salkhad DTED checks (tester add-on only)");
            Send(TeamPort, Ev("T-SALK", "a-f-G-U-C", 32.4917, 36.7111, "Salkhad check"));
            WaitFor(() => Get("T-SALK") != null);
            var box = Map.SelfBoxText(Get("T-SALK"));
            Check("self box", $"the bottom-right box has no ground height ({string.Join(" | ", box)})",
                () => box.Count >= 4 && !box.Any(l => l.IndexOf("ground", StringComparison.OrdinalIgnoreCase) >= 0));
            Store.Remove("T-SALK");
            return;
        }
        Check("DTED", "the built-in Salkhad DTED is the default elevation, also for settings saved by older versions",
            () => Cfg != null && UpgradeElevation("SettingsVersion=8\nElevation=\n") == TerrainElevation.Mode
                  && UpgradeElevation("SettingsVersion=9\nElevation=\n") == "" && UpgradeElevation("SettingsVersion=8\nElevation=C:\\x.asc\n") == "C:\\x.asc");
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var g = ElevationGrid.LoadBuiltIn();
        long ms = sw.ElapsedMilliseconds;
        double[] b = { g.GeoRef.OriginY, g.GeoRef.OriginY + g.Height * g.GeoRef.PixelH, g.GeoRef.OriginX + g.Width * g.GeoRef.PixelW, g.GeoRef.OriginX };
        Check("DTED", $"it is DTED level 2 (1 arc-second), cropped to the area with heights: {g.Width} x {g.Height} posts, {b[1]:0.000}-{b[0]:0.000}N {b[3]:0.000}-{b[2]:0.000}E, loads in {ms} ms",
            () => Math.Abs(g.GeoRef.PixelW - 1 / 3600.0) < 1e-9 && Math.Abs(b[3] - 36.442) < 0.002 && Math.Abs(b[2] - 36.878) < 0.002 && Math.Abs(b[1] - 32.217) < 0.002 && Math.Abs(b[0] - 32.583) < 0.002 && ms < 5000);
        // Post values read straight from the file with an independent reader (Python): 32.5N 36.7E = 1574 m, 32.4917N 36.7111E = 1458 m, 32.3N 36.5E = 966 m.
        double h1 = g.Sample(32.5, 36.7), h2 = g.Sample(32.4917, 36.7111), h3 = g.Sample(32.3, 36.5);
        Check("DTED", $"heights at known posts match the file ({h1:0}, {h2:0}, {h3:0} m; want 1574, 1458, 966)", () => Math.Abs(h1 - 1574) < 0.5 && Math.Abs(h2 - 1458) < 3 && Math.Abs(h3 - 966) < 0.5);
        Check("DTED", $"range {g.Min:0} to {g.Max:0} m above sea level, outside the area there is no height", () => g.Min > 700 && g.Max < 1800 && double.IsNaN(g.Sample(32.1, 36.2)));
        // The same tile as a .dt2 file opens with Open elevation.
        string f = Path.Combine(Out, "n32.dt2");
        using (var s = typeof(ElevationGrid).Assembly.GetManifestResourceStream("ArmaTakMap.salkhad-n32.dt2.gz"))
        using (var z = new System.IO.Compression.GZipStream(s, System.IO.Compression.CompressionMode.Decompress))
        using (var o = File.Create(f)) z.CopyTo(o);
        Check("DTED", "a .dt2 file opens as elevation too", () => (bool)Call(Form, "TryLoadElevation", f, true) && Math.Abs(Map.Elevation.Sample(32.5, 36.7) - 1574) < 0.5);
        Check("DTED", "the built-in one loads in the app", () => (bool)Call(Form, "TryLoadElevation", ElevationGrid.BuiltIn, true) && Map.Layers.OfType<ReliefLayer>().Any(l => l.Name == ElevationGrid.BuiltInName));
        Send(TeamPort, Ev("T-SALK", "a-f-G-U-C", 32.4917, 36.7111, "Salkhad check"));
        string want = "Ground " + Units.FtMsl(1458);
        Check("DTED", $"ground height in Salkhad shows in ft MSL ({want})", () => WaitFor(() => Get("T-SALK") != null) && Map.DetailLines(Get("T-SALK"), null).Any(l => l.StartsWith("Ground ") && l.EndsWith(" ft MSL") && Math.Abs(ParseFt(l) - 1458 / 0.3048) < 15));
        // v0.9.18 (Rob): the bottom-right own-position box no longer shows the ground height (details page still does).
        var selfBox = Map.SelfBoxText(Get("T-SALK"));
        Check("self box", $"the bottom-right box has no ground height ({string.Join(" | ", selfBox)})",
            () => selfBox.Count >= 4 && selfBox.Any(l => l.EndsWith(" ft MSL") || l.StartsWith("----")) && !selfBox.Any(l => l.IndexOf("ground", StringComparison.OrdinalIgnoreCase) >= 0));
        OpenTile("Maps");
        Check("DTED", "the Maps page names it", () => Map.Side.Items.OfType<TextItem>().Any(x => x.Text.StartsWith(ElevationGrid.BuiltInName)));
        Call(Form, "TryLoadElevation", Path.Combine(Repo, "tests", "data", "demo_dem.asc"), true);
        ShowPageNow("basemap");
        Check("DTED", "with another elevation loaded, the Maps page offers Use built-in Salkhad DTED", () => PanelButton("Use built-in Salkhad DTED") != null);
        Call(Form, "ClosePanel"); Pump(100);
        Store.Remove("T-SALK");
    }

    static Settings Live => (Settings)Field(Form, "_settings");

    static string Xml(string name, string url) =>
        $"<?xml version=\"1.0\"?><customMapSource><name>{name}</name><minZoom>0</minZoom><maxZoom>16</maxZoom><tileType>png</tileType><url>{url}</url></customMapSource>";

    /// <summary>Rob (v0.8.9): maps follow the Arma terrain ArmaTAK reports; Advanced settings for your own.</summary>
    static void TerrainChecks()
    {
        // What ArmaTAK sends (src/udp_socket.rs with_world / nmea_world, commit 5ee52df).
        var ev = CotParser.Parse(Ev("SELF-1", "a-f-G-U-C", 39.853, 25.208, "Me").Replace("<detail>", "<detail><__armatak world=\"altis\"/>"))[0];
        var nm = new NmeaState();
        var nev = nm.Feed("$GPRMC,040000.00,A,3951.2000,N,02512.6000,E,2.0,90.0,061226,,,A*00\r\n$GPGGA,040000.00,3951.2000,N,02512.6000,E,1,12,1.0,85.0,M,0.0,M,,*00\r\n$PATAK,WORLD,tanoa*00\r\n");
        Check("terrain", "the terrain ArmaTAK sends is read from CoT (<__armatak world>) and from NMEA ($PATAK,WORLD)", () => ev.World == "altis" && nev != null && nev.World == "tanoa");
        Check("terrain", "a map's terrain comes from its file name (<worldName>_<layer>)", () =>
            Terrain.WorldOf("C:\\m\\altis_Topo.xml") == "altis" && Terrain.WorldOf("Salkhad_Sat.mbtiles") == "salkhad"
            && Terrain.WorldOf("chernarus_summer_Topo.xml") == "chernarus_summer" && Terrain.WorldOf("mymap.png") == "");

        // --- Opens on satellite imagery (v0.9.5): which map is the satellite one ---
        {
            Tileset M(string path, string name) => new Tileset { Path = path, Name = name, World = Terrain.WorldOf(path) };
            var maps = new[] { M(@"C:\TABTAK\mapsources\Salkhad_Topo.xml", "Salkhad Topo"), M(@"C:\TABTAK\mapsources\Salkhad_Sat.xml", "Salkhad Satellite"),
                               M(@"C:\TABTAK-maps\altis_Topo.mbtiles", "altis_Topo"), M(@"D:\m\altis_Satellite.mbtiles", "altis_Satellite"),
                               M(@"D:\m\tanoa_Imagery.xml", "Tanoa"), M(@"D:\m\stratis_Topo.xml", "Stratis Topo") };
            Check("startsat", "layer from file name", () => Terrain.LayerOf(@"C:\x\Salkhad_Sat.xml") == "Sat" && Terrain.LayerOf("chernarus_summer_Topo.mbtiles") == "Topo" && Terrain.LayerOf("folder") == "");
            Check("startsat", "satellite maps recognised", () => Terrain.IsSatellite(maps[1]) && Terrain.IsSatellite(maps[3]) && Terrain.IsSatellite(maps[4]) && !Terrain.IsSatellite(maps[0]) && !Terrain.IsSatellite(maps[2]));
            Check("startsat", "terrain names with 'sat' in them are not satellite", () => !Terrain.IsSatellite(M(@"C:\m\saralite_Topo.xml", "Sara Lite Topo")) && !Terrain.IsSatellite(M(@"C:\m\sat_town_Topo.xml", "Topo")));
            Check("startsat", "satellite map per terrain", () => Terrain.Satellite(maps, "salkhad") == maps[1] && Terrain.Satellite(maps, "altis") == maps[3] && Terrain.Satellite(maps, "tanoa") == maps[4]);
            Check("startsat", "no satellite map for a terrain with only topo", () => Terrain.Satellite(maps, "stratis") == null);
            Check("startsat", "any satellite map when no terrain is known (offline first)", () => Terrain.Satellite(maps, null) == maps[3] || Terrain.Satellite(maps, null) == maps[1]);
            // v0.9.19 (Rob: the Salkhad imagery with the DCS map around it was replaced by the plain one on restart).
            var withDcs = maps.Concat(new[] { M(@"C:\TABTAK\mapsources\Salkhad_SatDCS.xml", "Salkhad Satellite + DCS"), M(@"C:\TABTAK\mapsources\Salkhad_TopoDCS.xml", "Salkhad Topo + DCS charts") }).ToArray();
            Check("startsat", "the satellite map with the DCS map around it comes before the plain one (Salkhad_SatDCS)", () => Terrain.Satellite(withDcs, "salkhad") == withDcs[6] && Terrain.IsSatellite(withDcs[6]) && !Terrain.IsSatellite(withDcs[7]));
            Check("startsat", "the satellite map that was up last stays up on restart (plain Sat kept when chosen)",
                () => Terrain.Satellite(withDcs, "salkhad", @"C:\Users\x\AppData\Local\TABTAK\mapsources\Salkhad_Sat.xml") == withDcs[1]
                   && Terrain.Satellite(withDcs, "salkhad", @"C:\TABTAK\mapsources\Salkhad_SatDCS.xml") == withDcs[6]);
            Check("startsat", "a topo map up last still opens on satellite", () => Terrain.Satellite(withDcs, "salkhad", @"C:\TABTAK\mapsources\Salkhad_TopoDCS.xml") == withDcs[6]);
            Check("startsat", "terrain following still prefers satellite, then topo", () => Terrain.Best(maps, "salkhad") == maps[1] && Terrain.Best(maps, "altis") == maps[3] && Terrain.Best(maps, "stratis") == maps[5]);
        }

        // Maps on this PC: Altis and Salkhad. A catalog on a local web server offers Tanoa.
        string dir = Path.Combine(Settings.UserDir, "mapsources");
        Directory.CreateDirectory(dir);
        const string host = "http://127.0.0.1:18766/";
        File.WriteAllText(Path.Combine(dir, "altis_Topo.xml"), Xml("Altis Topo", host + "altis/{$z}/{$x}/{$y}.png"));
        File.WriteAllText(Path.Combine(dir, "salkhad_Sat.xml"), Xml("Salkhad Satellite", host + "salkhad/{$z}/{$x}/{$y}.png"));
        File.WriteAllText(Path.Combine(dir, "salkhad_Topo.xml"), Xml("Salkhad Topo", host + "salkhadtopo/{$z}/{$x}/{$y}.png"));
        File.Delete(Path.Combine(dir, "tanoa_Topo.xml"));
        File.Delete(Path.Combine(dir, "malden_Sat.xml")); File.Delete(Path.Combine(dir, "malden_Topo.xml"));
        var http = new HttpListener(); http.Prefixes.Add(host); http.Start();
        int catalogHits = 0;
        new Thread(() =>
        {
            while (http.IsListening)
            {
                HttpListenerContext c;
                try { c = http.GetContext(); } catch { return; }
                string path = c.Request.Url.AbsolutePath, body;
                if (path == "/terrains.json") { catalogHits++; body = "{\"terrains\":[{\"world\":\"tanoa\",\"name\":\"Tanoa\",\"sources\":[{\"name\":\"Tanoa Topo\",\"xml\":\"tanoa_Topo.xml\"}]},"
                    + "{\"world\":\"malden\",\"name\":\"Malden 2035\",\"sources\":[{\"name\":\"Malden Satellite\",\"xml\":\"malden_Sat.xml\"},{\"name\":\"Malden Topo\",\"xml\":\"malden_Topo.xml\"}]}]}"; }
                else if (path == "/tanoa_Topo.xml") body = Xml("Tanoa Topo", host + "tanoa/{$z}/{$x}/{$y}.png");
                else if (path == "/malden_Sat.xml") body = Xml("Malden Satellite", host + "maldensat/{$z}/{$x}/{$y}.png");
                else if (path == "/malden_Topo.xml") body = Xml("Malden Topo", host + "malden/{$z}/{$x}/{$y}.png");
                else { c.Response.StatusCode = 404; c.Response.Close(); continue; }
                var b = Encoding.UTF8.GetBytes(body); c.Response.OutputStream.Write(b, 0, b.Length); c.Response.Close();
            }
        }) { IsBackground = true }.Start();
        Live.TerrainCatalog = host + "terrains.json";
        var realWas = MapView.RealCursor; var gameWas = MapView.GameHasFocus;
        MapView.GameHasFocus = () => false; MapView.RealCursor = () => Map.PointToScreen(_lastInput); Map.HidePointer();
        Live.MapPin = ""; Live.TerrainMaps = true;
        string Cur() => Path.GetFileName(Live.Imagery ?? "");
        void Report(string world) => Send(SelfPort, Ev("SELF-1", "a-f-G-U-C", 39.853, 25.208, "Me").Replace("<detail>", "<detail><__armatak world=\"" + world + "\"/>"));

        Report("altis");
        Check("terrain", "ArmaTAK reports Altis: the Altis map is put up by itself", () => WaitFor(() => Store.World == "altis" && Cur() == "altis_Topo.xml"));
        Check("terrain", "the terrain is remembered (Terrain=altis)", () => Settings.LoadFrom(Cfg.Path).Terrain == "altis");
        Call(Form, "ClosePanel"); Pump(100);
        OpenTile("Maps");
        var names = Map.Side.Items.OfType<ButtonItem>().Select(b => b.Text).ToList();
        Check("terrain", "the Maps page shows only the maps for Altis", () => Map.Side.Items.OfType<HeadingItem>().Any(h => h.Text == "Maps for Altis")
            && names.Any(t => t.Contains("Altis Topo")) && !names.Any(t => t.Contains("Salkhad Satellite")));
        Check("terrain", "Advanced settings… is the last button on the Maps page", () => Map.Side.Items.OfType<ButtonItem>().Last().Text == "Advanced settings…");
        CheckPageRender("maps-terrain");
        Shot("maps-terrain");

        Report("salkhad");
        Check("terrain", "the terrain changes to Salkhad: its map replaces Altis", () => WaitFor(() => Cur() == "salkhad_Sat.xml"));

        // Advanced settings: every map, import buttons, and picking a map for another terrain.
        OpenTile("Maps"); Tap(PanelButton("Advanced settings").Rect); Pump(200);
        names = Map.Side.Items.OfType<ButtonItem>().Select(b => b.Text).ToList();
        Check("terrain", "Advanced settings lists every map with its terrain, and the import buttons", () =>
            names.Any(t => t.Contains("Altis Topo  (Altis)")) && names.Any(t => t.Contains("Salkhad Satellite  (Salkhad)"))
            && new[] { "+ Add online map source (XML)…", "Open georeferenced image…", "Open MBTiles file…", "Open tile folder…", "Open elevation…" }.All(n => names.Contains(n)));
        Shot("maps-advanced");
        Tap(PanelButton("○ Altis Topo").Rect); Pump(300);
        Check("terrain", "picking Altis there while on Salkhad uses it, and it stays", () => Cur() == "altis_Topo.xml" && Live.MapPin.EndsWith("altis_Topo.xml"));
        Report("salkhad"); Pump(600);
        Check("terrain", "the next Salkhad report doesn't take it away", () => Cur() == "altis_Topo.xml");
        OpenTile("Maps");
        Check("terrain", "the Maps page shows it as picked in Advanced", () => Map.Side.Items.OfType<ButtonItem>().Any(b => b.Text.Contains("Altis Topo  (picked in Advanced)")));
        Call(Form, "ClosePanel"); Pump(100);

        // A terrain with no map on this PC: downloaded from the catalog.
        Report("tanoa");
        Check("terrain", $"Tanoa has no map here: it is downloaded from the map list (terrains.json) and put up", () =>
            WaitFor(() => Cur() == "tanoa_Topo.xml", 8000) && catalogHits >= 1 && File.Exists(Path.Combine(dir, "tanoa_Topo.xml")) && Live.MapPin == "");
        // A terrain nobody has made maps for: imagery for other terrains goes, the world map stays.
        Report("stratis");
        Check("terrain", "Stratis has no maps anywhere: other terrains' imagery is taken down, the world map stays", () =>
            WaitFor(() => Live.Imagery == "" && !Map.Layers.Any(l => !(l is ReliefLayer)), 8000) && Map.ShowWorld);
        OpenTile("Maps");
        Check("terrain", "the Maps page says so", () => WaitFor(() => { Call(Form, "ShowPageNow", "basemap"); return Map.Side.Items.OfType<TextItem>().Any(t => t.Text.StartsWith("No maps for Stratis")); }, 5000));
        Tap(PanelButton("Advanced settings").Rect); Pump(200);
        Tap(PanelButton("● Show only the maps").Rect); Pump(200);
        ShowPageNow("basemap");
        names = Map.Side.Items.OfType<ButtonItem>().Select(b => b.Text).ToList();
        Check("terrain", "turning off 'Show only the maps for the terrain' lists every map again", () => !Live.TerrainMaps && names.Any(t => t.Contains("Altis Topo")) && names.Any(t => t.Contains("Tanoa Topo")));
        ShowPageNow("mapsadvanced");
        Tap(PanelButton("○ Show only the maps").Rect); Pump(200);

        // v0.9.36 (Rob: "where is the imagery for the other maps?"): every terrain on the map list can be picked
        // from the Maps page without loading it in Arma.
        ShowPageNow("basemap");
        Tap(PanelButton("Maps for other terrains").Rect); Pump(200);
        Check("terrain", "Maps for other terrains… lists every terrain on the map list and on this PC", () => WaitFor(() =>
        {
            var t = Map.Side.Items.OfType<ButtonItem>().Select(b => b.Text).ToList();
            return t.Any(x => x.StartsWith("Malden 2035")) && t.Any(x => x.StartsWith("Tanoa  (1 on this PC)")) && t.Any(x => x.StartsWith("Altis")) && !t.Any(x => x.StartsWith("Stratis"));
        }, 8000));
        Shot("maps-other-terrains");
        Tap(PanelButton("Malden 2035").Rect); Pump(200);
        Check("terrain", "picking Malden downloads its maps and lists them, satellite first", () => WaitFor(() =>
        {
            var t = Map.Side.Items.OfType<ButtonItem>().Select(b => b.Text).ToList();
            return t.Count >= 2 && t[0] == "○ Malden Satellite" && t[1] == "○ Malden Topo";
        }, 8000) && File.Exists(Path.Combine(dir, "malden_Sat.xml")) && File.Exists(Path.Combine(dir, "malden_Topo.xml")));
        Tap(PanelButton("○ Malden Topo").Rect); Pump(300);
        Check("terrain", "picking Malden Topo while on Stratis puts it up and keeps it", () => Cur() == "malden_Topo.xml" && Live.MapPin.EndsWith("malden_Topo.xml")
            && Map.Side.Items.OfType<ButtonItem>().Any(b => b.Text == "● Malden Topo"));
        Report("stratis"); Pump(600);
        Check("terrain", "the next Stratis report doesn't take it away", () => Cur() == "malden_Topo.xml");
        Call(Form, "ClosePanel"); Pump(100);

        // NMEA (WinTAK) mode carries the terrain too.
        Send(SelfPort, "$GPRMC,040000.00,A,3951.2000,N,02512.6000,E,2.0,90.0,061226,,,A*00\r\n$GPGGA,040000.00,3951.2000,N,02512.6000,E,1,12,1.0,85.0,M,0.0,M,,*00\r\n$PATAK,WORLD,salkhad*00\r\n");
        Check("terrain", "in NMEA mode the terrain comes with the fix, and its map goes up", () => WaitFor(() => Store.World == "salkhad" && Cur() == "salkhad_Sat.xml"));
        Report("salkhad");
        Call(Form, "ClosePanel"); Pump(100);

        // Rob (v0.9.5): TABTAK opens on satellite imagery, whatever map was up when it was closed.
        Tileset Map1(string file) => (Tileset)((System.Collections.IEnumerable)Call(Form, "AllMaps")).Cast<Tileset>().First(t => Path.GetFileName(t.Path) == file);
        Check("startsat", "StartOnSatellite is on by default", () => new Settings().StartOnSatellite);
        Call(Form, "UseMap", Map1("salkhad_Topo.xml"), false); Pump(100);
        Check("startsat", "Salkhad Topo picked before closing", () => Cur() == "salkhad_Topo.xml" && Settings.LoadFrom(Cfg.Path).Imagery.EndsWith("salkhad_Topo.xml"));
        Check("startsat", "on opening, the Salkhad satellite map goes up instead", () => (bool)Call(Form, "OpenOnSatellite") && Cur() == "salkhad_Sat.xml"
            && Map.Layers.Any(l => l is OnlineTileLayer) && Settings.LoadFrom(Cfg.Path).Imagery.EndsWith("salkhad_Sat.xml"));
        Call(Form, "UseMap", Map1("altis_Topo.xml"), true); Pump(100);
        Check("startsat", "a map picked in Advanced for another terrain gives way to the terrain's satellite map on opening", () =>
            Live.MapPin.EndsWith("altis_Topo.xml") && (bool)Call(Form, "OpenOnSatellite") && Cur() == "salkhad_Sat.xml" && Live.MapPin == "");
        Report("tanoa");
        Check("startsat", "a terrain with no satellite map keeps the map it had", () => WaitFor(() => Cur() == "tanoa_Topo.xml") && !(bool)Call(Form, "OpenOnSatellite") && Cur() == "tanoa_Topo.xml");
        Report("salkhad");
        Check("startsat", "back on Salkhad", () => WaitFor(() => Cur() == "salkhad_Sat.xml"));
        OpenTile("Maps");
        Check("startsat", "Maps page has 'Open on satellite imagery', on", () => Map.Side.Items.OfType<ButtonItem>().Any(b => b.Text == "● Open on satellite imagery"));
        Shot("maps-start-satellite");
        Tap(PanelButton("● Open on satellite imagery").Rect); Pump(200);
        Check("startsat", "tapping it turns it off and saves StartOnSatellite=false", () => !Live.StartOnSatellite && !Settings.LoadFrom(Cfg.Path).StartOnSatellite
            && Map.Side.Items.OfType<ButtonItem>().Any(b => b.Text == "○ Open on satellite imagery"));
        Call(Form, "UseMap", Map1("salkhad_Topo.xml"), false); Pump(100);
        Check("startsat", "with it off, TABTAK opens on the map that was up last", () => !(bool)Call(Form, "OpenOnSatellite") && Cur() == "salkhad_Topo.xml");
        Tap(PanelButton("○ Open on satellite imagery").Rect); Pump(200);
        Check("startsat", "tapping again turns it back on", () => Live.StartOnSatellite && Settings.LoadFrom(Cfg.Path).StartOnSatellite);
        Call(Form, "OpenOnSatellite"); Pump(100);
        Call(Form, "ClosePanel"); Pump(100);
        MapView.RealCursor = realWas; MapView.GameHasFocus = gameWas;
        http.Stop();
    }

    /// <summary>A small DTED level 0 cell (30 arc-second posts) for the checks; height(lat, lon) = -32767 is void.</summary>
    static void WriteDted(string path, int lon0, int lat0, Func<double, double, int> height)
    {
        const int n = 121;
        Directory.CreateDirectory(Path.GetDirectoryName(path));
        string Dms(int deg, bool lon) => (lon ? Math.Abs(deg).ToString("000") : Math.Abs(deg).ToString("000")) + "0000" + (lon ? (deg < 0 ? "W" : "E") : (deg < 0 ? "S" : "N"));
        string uhl = ("UHL1" + Dms(lon0, true) + Dms(lat0, false) + "0300" + "0300" + "NA  " + "U  " + "            " + n.ToString("0000") + n.ToString("0000") + "0").PadRight(80);
        using (var o = new BinaryWriter(File.Create(path)))
        {
            o.Write(Encoding.ASCII.GetBytes(uhl));
            o.Write(Encoding.ASCII.GetBytes(new string(' ', 648 + 2700)));
            for (int c = 0; c < n; c++)
            {
                o.Write(new byte[] { 0xAA, 0, 0, 0, 0, 0, 0, 0 });
                for (int r = 0; r < n; r++)
                {
                    int v = height(lat0 + r / 120.0, lon0 + c / 120.0);
                    int x = v < 0 ? 0x8000 | -v : v;
                    o.Write((byte)(x >> 8)); o.Write((byte)(x & 0xFF));
                }
                o.Write(new byte[4]);
            }
        }
    }

    /// <summary>Rob (v0.9.1): elevation follows the terrain, from a folder of DTED per terrain (worldName) with index.json.</summary>
    static void TerrainElevationChecks()
    {
        string root = Path.Combine(Out, "elevation");
        int In(double v, double a, double b) => v >= a - 1e-9 && v <= b + 1e-9 ? 1 : 0;
        // alpha and beta share the cell e010/n10 (like Altis and Stratis); gamma spans two cells.
        WriteDted(Path.Combine(root, "alpha", "DTED", "e010", "n10.dt0"), 10, 10, (la, lo) => In(la, 10.1, 10.3) * In(lo, 10.1, 10.3) == 1 ? 100 : -32767);
        WriteDted(Path.Combine(root, "beta", "DTED", "e010", "n10.dt0"), 10, 10, (la, lo) => In(la, 10.5, 10.7) * In(lo, 10.5, 10.7) == 1 ? 500 : -32767);
        WriteDted(Path.Combine(root, "gamma", "DTED", "e010", "n10.dt0"), 10, 10, (la, lo) => In(la, 10.4, 10.6) * In(lo, 10.8, 11.0) == 1 ? 1000 : -32767);
        WriteDted(Path.Combine(root, "gamma", "DTED", "e011", "n10.dt0"), 11, 10, (la, lo) => In(la, 10.4, 10.6) * In(lo, 11.0, 11.2) == 1 ? 1100 : -32767);
        string T(string w, string title, string cells, double s, double n, double we, double e) =>
            $"\"{w}\":{{\"title\":\"{title}\",\"folder\":\"{w}/DTED\",\"cells\":[{cells}],\"bounds\":{{\"south\":{s},\"north\":{n},\"west\":{we},\"east\":{e}}},\"calibrated\":true}}";
        File.WriteAllText(Path.Combine(root, "index.json"), "{\"format\":\"DTED\",\"key\":\"lower-case Arma worldName\",\"terrains\":{"
            + T("alpha", "Alpha Island", "\"DTED/e010/n10.dt0\"", 10.1, 10.3, 10.1, 10.3) + ","
            + T("beta", "Beta", "\"DTED/e010/n10.dt0\"", 10.5, 10.7, 10.5, 10.7) + ","
            + T("gamma", "Gamma", "\"DTED/e010/n10.dt0\",\"DTED/e011/n10.dt0\"", 10.4, 10.6, 10.8, 11.2) + "}}");
        var list = TerrainElevation.Index(root);
        Check("terrain elevation", "the elevation folder's index.json lists each terrain with its cells and bounds",
            () => list.Count == 3 && list.Single(e => e.World == "gamma").Cells.Count == 2 && list.Single(e => e.World == "alpha").Title == "Alpha Island");
        Check("terrain elevation", "with no terrain name, the terrain is picked by position (bounds)",
            () => TerrainElevation.ForPosition(list, 10.2, 10.2)?.World == "alpha" && TerrainElevation.ForPosition(list, 10.5, 11.1)?.World == "gamma" && TerrainElevation.ForPosition(list, 20, 20) == null);
        Check("terrain elevation", "new settings follow the terrain; older ones on the built-in Salkhad DTED move to it once",
            () => new Settings().Elevation == TerrainElevation.Mode && UpgradeElevation("SettingsVersion=9\nElevation=builtin\n") == TerrainElevation.Mode
                  && UpgradeElevation("SettingsVersion=10\nElevation=builtin\n") == ElevationGrid.BuiltIn);

        Live.ElevationFolder = root; Call(Form, "UseElevation", TerrainElevation.Mode);
        void Report(string world) => Send(SelfPort, Ev("SELF-1", "a-f-G-U-C", 10.2, 10.2, "Me").Replace("<detail>", "<detail><__armatak world=\"" + world + "\"/>"));
        ReliefLayer Dem() => Map.Layers.OfType<ReliefLayer>().FirstOrDefault();
        double Z(double la, double lo) => Map.Elevation == null ? double.NaN : Map.Elevation.Sample(la, lo);
        Report("alpha");
        Check("terrain elevation", "ArmaTAK reports Alpha: its DTED is loaded", () => WaitFor(() => Dem()?.Name == "Alpha Island DTED" && Z(10.2, 10.2) == 100, 8000));
        Report("beta");
        Check("terrain elevation", "Beta shares Alpha's cell: only Beta's heights are used, never both", () => WaitFor(() => Dem()?.Name == "Beta DTED" && Z(10.6, 10.6) == 500 && double.IsNaN(Z(10.2, 10.2)), 8000));
        Report("gamma");
        Check("terrain elevation", "Gamma spans two cells: they are joined into one grid", () => WaitFor(() => Dem()?.Name == "Gamma DTED" && Z(10.5, 10.9) == 1000 && Z(10.5, 11.1) == 1100 && Z(10.5, 10.98) == 1000, 8000));
        OpenTile("Maps");
        Check("terrain elevation", "the Maps page shows it, with Follow the terrain on and the folder's terrains", () =>
            PanelButton("● Follow the terrain") != null && Map.Side.Items.OfType<TextItem>().Any(t => t.Text.StartsWith("Gamma DTED")) && Map.Side.Items.OfType<TextItem>().Any(t => t.Text.StartsWith("DTED for 3 terrains")));
        Shot("maps-elevation");
        Report("nowhere");
        Check("terrain elevation", "a terrain with no DTED in the folder gets no elevation, and the Maps page says so", () =>
            WaitFor(() => Map.Elevation == null && Dem() == null, 5000) && WaitFor(() => { Call(Form, "ShowPageNow", "basemap"); return Map.Side.Items.OfType<TextItem>().Any(t => t.Text.StartsWith("No elevation for Nowhere")); }, 3000));
        if (Tester) {
        Report("salkhad");
        Check("terrain elevation", "Salkhad without a folder entry uses the built-in Salkhad DTED", () => WaitFor(() => Dem()?.Name == ElevationGrid.BuiltInName, 5000));
        Tap(PanelButton("Use built-in Salkhad DTED")?.Rect ?? default); Pump(300);
        Check("terrain elevation", "Use built-in Salkhad DTED turns following off", () => Live.Elevation == ElevationGrid.BuiltIn && PanelButton("○ Follow the terrain") != null);
        }
        Live.ElevationFolder = "";
        Call(Form, "ClosePanel"); Pump(100);
    }

    static void ShowPageNow(string page) { Call(Form, "ShowPageNow", page); Pump(100); }
    static double ParseFt(string line) { var m = System.Text.RegularExpressions.Regex.Match(line.Replace(",", ""), "(-?[0-9]+) ft"); return m.Success ? double.Parse(m.Groups[1].Value) : double.NaN; }
    static string UpgradeElevation(string ini) { string f = Path.Combine(Out, "dted-upgrade.ini"); File.WriteAllText(f, ini); return Settings.LoadFrom(f).Elevation; }

    static bool Near(Color c, Color want, int tol = 6) => Math.Abs(c.R - want.R) <= tol && Math.Abs(c.G - want.G) <= tol && Math.Abs(c.B - want.B) <= tol;

    /// <summary>Rob: a tester zoomed out past the imagery and saw a black map. A world map now draws behind it.</summary>
    static void WorldChecks()
    {
        var w = WorldLayer.Shared;
        Check("world map", $"Natural Earth world data is built in ({w.LandRings} land rings, {w.BorderLines} border lines, {w.Labels.Count} names)",
            () => w.LandRings > 1000 && w.BorderLines > 300 && w.Labels.Any(l => l.Kind == 0 && l.Name == "Syria") && w.Labels.Any(l => l.Kind == 1 && l.Name == "Damascus"));
        Check("world map", "it is on by default", () => new Settings().WorldMap && new Settings().ImageryOutline && Map.ShowWorld);
        var mbl = Map.Layers.OfType<MbTilesLayer>().FirstOrDefault();
        Map.FollowSelf = false;

        // Zoomed far out over the eastern Mediterranean, with the Gate MBTiles (z12-16) loaded.
        var realWas = MapView.RealCursor; var gameWas = MapView.GameHasFocus;
        MapView.GameHasFocus = () => false; MapView.RealCursor = () => Map.PointToScreen(_lastInput); Map.HidePointer();
        Map.CenterOn(34.5, 34.0); Map.View.Zoom = 5; Pump(200);
        var shot = Capture("world-zoomed-out");
        MapView.RealCursor = realWas; MapView.GameHasFocus = gameWas;
        Directory.CreateDirectory(Path.Combine(Out, "guide"));
        File.Copy(Path.Combine(Out, "world-zoomed-out.png"), Path.Combine(Out, "guide", "world-zoomed-out.png"), true);
        PointF P(double lat, double lon) => Map.View.ToScreen(lat, lon);
        var land = P(34.0, 38.5); var sea = P(33.8, 32.5);
        Color cl = shot.GetPixel((int)land.X, (int)land.Y), cs = shot.GetPixel((int)sea.X, (int)sea.Y);
        Check("world map", $"zoomed out past the imagery, land (Syria) and sea (Mediterranean) are drawn, not black ({cl.R},{cl.G},{cl.B} / {cs.R},{cs.G},{cs.B})",
            () => Near(cl, WorldLayer.Land) && Near(cs, WorldLayer.Water));
        double blank = Fraction(shot, new Rectangle(0, 80, Map.Width, Map.Height - 160), c => Same(c, Color.FromArgb(28, 34, 44)) || (c.R < 12 && c.G < 12 && c.B < 12));
        Check("world map", $"no empty or black map anywhere ({blank:P1})", () => blank < 0.01);
        Check("world map", "a hint says the view is zoomed out past the imagery: " + Map.ImageryHint, () => Map.ImageryHint != null && Map.ImageryHint.Contains("starts at zoom 12") && !Map.ImageryHintRect.IsEmpty);
        var b = mbl.Bounds;
        shot.Dispose();
        // The outline: a little way out from the imagery, below its first zoom level.
        Map.CenterOn((b[0] + b[1]) / 2 - 0.3, (b[2] + b[3]) / 2); Map.View.Zoom = 9; Pump(200);
        var ol = Capture("world-outline");
        RectangleF orc = RectangleF.FromLTRB(P(b[0], b[3]).X, P(b[0], b[3]).Y, P(b[1], b[2]).X, P(b[1], b[2]).Y);
        int edge = 0;
        for (float x = orc.Left; x <= orc.Right; x += 1)
            foreach (var y in new[] { orc.Top, orc.Bottom })
                for (int d = -2; d <= 2; d++)
                {
                    int px = (int)x, py = (int)y + d;
                    if (px < 0 || py < 0 || px >= ol.Width || py >= ol.Height) continue;
                    var c = ol.GetPixel(px, py);
                    if (Near(c, MapView.ImageryOutlineColor, 30)) { edge++; break; }
                }
        ol.Dispose();
        Check("world map", $"the imagery's coverage is outlined ({edge} outline pixels along {orc.Width:0} px)", () => edge > orc.Width * 0.3);
        Map.CenterOn(34.5, 34.0); Map.View.Zoom = 5; Pump(200); Repaint();
        Tap(Map.ImageryHintRect); Pump(200); Repaint();
        Check("world map", $"tapping the hint zooms to the imagery (zoom {Map.View.Zoom:0.0}, centre {Map.View.CenterLat:0.000} {Map.View.CenterLon:0.000})",
            () => Map.View.Zoom >= 12 && Map.View.CenterLat < b[0] && Map.View.CenterLat > b[1] && Map.View.CenterLon < b[2] && Map.View.CenterLon > b[3] && Map.ImageryHint == null);

        Map.CenterOn(30.0, 36.0); Map.View.Zoom = 13; Pump(200); Repaint();
        Check("world map", "looking somewhere else at imagery zoom, the hint says the imagery is off screen", () => Map.ImageryHint != null && Map.ImageryHint.Contains("off screen"));
        OpenTile("Maps");
        Check("world map", "the Maps page has Zoom to imagery and both toggles on", () => PanelButton("Zoom to imagery") != null && PanelButton("● World map") != null && PanelButton("● Outline") != null);
        Tap(PanelButton("Zoom to imagery").Rect); Pump(300); Repaint();
        Check("world map", "Zoom to imagery fits the whole coverage", () => Map.View.Zoom >= 12 && Map.ImageryHint == null);
        Tap(PanelButton("● World map").Rect); Pump(300);
        Check("world map", "the World map toggle turns it off and saves that", () => !Map.ShowWorld && !Settings.LoadFrom(Cfg.Path).WorldMap);
        Call(Form, "ClosePanel"); Pump(100);
        Map.CenterOn(34.5, 34.0); Map.View.Zoom = 5; Pump(200);
        var off = Capture("world-off"); var c2 = off.GetPixel((int)P(34.0, 38.5).X, (int)P(34.0, 38.5).Y); off.Dispose();
        Check("world map", "with it off, no world map is drawn", () => !Near(c2, WorldLayer.Land));
        OpenTile("Maps"); Tap(PanelButton("○ World map").Rect); Pump(300);
        Check("world map", "turned back on, and saved", () => Map.ShowWorld && Settings.LoadFrom(Cfg.Path).WorldMap);
        Tap(PanelButton("● Outline").Rect); Pump(300);
        Check("world map", "the Outline toggle works and is saved", () => !Map.ShowImageryOutline && !Settings.LoadFrom(Cfg.Path).ImageryOutline);
        Tap(PanelButton("○ Outline").Rect); Pump(300);
        Call(Form, "ClosePanel"); Pump(100);

        // Speed: a whole-world view must stay quick enough to pan.
        Map.CenterOn(20, 0); Map.View.Zoom = 2; var sw = System.Diagnostics.Stopwatch.StartNew();
        for (int i = 0; i < 5; i++) Repaint();
        double ms = sw.ElapsedMilliseconds / 5.0;
        Check("world map", $"a whole-world view draws in {ms:0} ms", () => ms < 400);
        Map.CenterOn(39.853, 25.208); Map.View.Zoom = 14;
    }

    static string GeoChatFrom(string uid, string callsign, string msgId, string text) =>
        "<?xml version=\"1.0\"?><event version=\"2.0\" uid=\"GeoChat." + uid + "." + uid + "." + msgId + "\" type=\"b-t-f\" time=\"2026-12-06T06:00:00.000Z\" start=\"2026-12-06T06:00:00.000Z\" stale=\"2026-12-07T06:00:00.000Z\" how=\"h-g-i-g-o\"><point lat=\"39.85\" lon=\"25.2\" hae=\"0\" ce=\"1\" le=\"1\"/><detail><__chat parent=\"RootContactGroup\" groupOwner=\"false\" messageId=\"" + msgId + "\" chatroom=\"" + callsign + "\" id=\"" + uid + "\" senderCallsign=\"" + callsign + "\"><chatgrp uid0=\"" + uid + "\" uid1=\"" + uid + "\" id=\"" + uid + "\"/></__chat><link uid=\"" + uid + "\" type=\"a-f-G-U-C\" relation=\"p-p\"/><remarks source=\"BAO.F.ATAK." + uid + "\" to=\"" + uid + "\">" + text + "</remarks></detail></event>";

    /// <summary>Rob: scroll the messages while the input box and pre-made messages stay visible.</summary>
    static void ChatScrollChecks()
    {
        for (int i = 1; i <= 30; i++) Send(TeamPort, GeoChatFrom("T-LONG", "Charlie 3", "s" + i, "Message number " + i));
        WaitFor(() => Store.Chat.Messages("T-LONG").Count == 30);
        OpenTile("Chat"); Tap(PanelButton("Charlie 3").Rect); Pump(300); Repaint();
        var side = Map.Side;
        FieldItem Box() => side.Items.OfType<FieldItem>().First();
        TextItem Msg(int n) => side.Items.OfType<TextItem>().FirstOrDefault(t => t.Text == "Message number " + n);
        bool Visible(PanelItem it) => it != null && side.ScrollArea.Contains(new PointF(it.Rect.X + 2, it.Rect.Y + 2)) && it.Rect.Bottom <= side.ScrollArea.Bottom + 1;
        bool Pinned() => side.FooterRect.Height > 0 && side.FooterRect.Bottom <= Map.Height + 1
            && side.FooterRect.Contains(Box().Rect.Location) && QuickButtons().All(b => side.FooterRect.Contains(b.Rect.Location) && b.Rect.Bottom <= side.FooterRect.Bottom + 1);
        List<ButtonItem> QuickButtons() => side.Items.OfType<ButtonItem>().Where(b => new[] { "Roger", "Wilco", "Say again", "Standing by", "On my way", "Contact" }.Contains(b.Text)).ToList();

        Check("chat scroll", "30 messages overflow the history, which scrolls on its own", () => Page == "conv:T-LONG" && side.MaxScroll > 0);
        Check("chat scroll", "the input box, Send and all 6 quick messages are pinned below the history", () => QuickButtons().Count == 6 && Pinned());
        Check("chat scroll", "it opens at the newest message", () => side.AtBottom && Visible(Msg(30)));
        var boxAt = Box().Rect;

        Map.GetType().GetMethod("OnMouseWheel", BindingFlags.NonPublic | BindingFlags.Instance).Invoke(Map, new object[] { new MouseEventArgs(MouseButtons.None, 0, (int)side.ScrollArea.X + 40, (int)side.ScrollArea.Y + 80, 360) });
        Pump(100); Repaint();
        Check("chat scroll", "the mouse wheel scrolls the history up; the input box doesn't move", () => !side.AtBottom && !Visible(Msg(30)) && Box().Rect == boxAt && Pinned());
        Capture("conversation-scrolled");
        Check("chat scroll", "while scrolled up, Latest ↓ and the up/down buttons show", () => !side.LatestButton.IsEmpty && !side.UpButton.IsEmpty && !side.DownButton.IsEmpty);

        float before = side.Scroll;
        Send(TeamPort, GeoChatFrom("T-LONG", "Charlie 3", "s31", "Message number 31"));
        WaitFor(() => Store.Chat.Messages("T-LONG").Count == 31); Pump(700); Repaint();
        Check("chat scroll", "a new message doesn't pull you down while you read back", () => Math.Abs(side.Scroll - before) < 2 && !side.AtBottom);

        Tap(side.LatestButton); Pump(100); Repaint();
        Check("chat scroll", "Latest ↓ jumps to the newest message", () => side.AtBottom && Visible(Msg(31)));
        float s0 = side.Scroll; Tap(side.UpButton); Pump(100); Repaint();
        Check("chat scroll", "the ▲ button scrolls up a page", () => side.Scroll < s0 - 100);
        float s1 = side.Scroll; Tap(side.DownButton); Pump(100); Repaint();
        Check("chat scroll", "the ▼ button scrolls down a page", () => side.Scroll > s1 + 100);

        var dp = new Point((int)side.ScrollArea.X + 60, (int)side.ScrollArea.Y + 100);
        float s2 = side.Scroll;
        var md = typeof(Control).GetMethod("OnMouseDown", BindingFlags.NonPublic | BindingFlags.Instance);
        var mm = typeof(Control).GetMethod("OnMouseMove", BindingFlags.NonPublic | BindingFlags.Instance);
        var mu = typeof(Control).GetMethod("OnMouseUp", BindingFlags.NonPublic | BindingFlags.Instance);
        md.Invoke(Map, new object[] { new MouseEventArgs(MouseButtons.Left, 1, dp.X, dp.Y, 0) });
        mm.Invoke(Map, new object[] { new MouseEventArgs(MouseButtons.Left, 0, dp.X, dp.Y + 60, 0) });
        mm.Invoke(Map, new object[] { new MouseEventArgs(MouseButtons.Left, 0, dp.X, dp.Y + 160, 0) });
        mu.Invoke(Map, new object[] { new MouseEventArgs(MouseButtons.Left, 1, dp.X, dp.Y + 160, 0) });
        Pump(100); Repaint();
        Check("chat scroll", "dragging the history down scrolls it back", () => side.Scroll < s2 - 100 && Box().Rect == boxAt);

        lock (Sent) Sent.Clear();
        Tap(QuickButtons().First(b => b.Text == "Standing by").Rect); Pump(400); Repaint();
        Check("chat scroll", "a quick message works while scrolled up, and the view goes to the newest", () => (LastSent("b-t-f") ?? "").Contains(">Standing by</remarks>") && side.AtBottom);

        Send(TeamPort, GeoChatFrom("T-LONG", "Charlie 3", "s32", "Message number 32"));
        WaitFor(() => Store.Chat.Messages("T-LONG").Count == 33); Pump(700); Repaint();
        Check("chat scroll", "at the bottom, a new message scrolls into view", () => side.AtBottom && Visible(Msg(32)));

        Form.ClientSize = new Size(800, 560); Pump(300); Repaint();
        Check("chat scroll", "in a small 800x560 window the input and quick messages stay pinned and visible", () => Pinned() && side.ScrollArea.Height > 100);
        Form.ClientSize = new Size(1200, 760); Pump(300);
        Store.Chat.MarkRead("T-LONG"); Map.Toast = null;
        Call(Form, "ClosePanel"); Pump(100);
    }

    /// <summary>Rob: a top-bar option that constantly draws range and bearing from ownship to the cursor, remembered.</summary>
    static void RangeBearingChecks()
    {
        Check("range/bearing", "it is on the default top bar, off by default", () => new Settings().Toolbar.Split(',').Contains("rangebearing") && !new Settings().RangeBearing);
        string ini = Path.Combine(Out, "rb-upgrade.ini");
        File.WriteAllText(ini, "SettingsVersion=7\nToolbar=basemap,contacts,chat,marker,labels\n");
        string up = Settings.LoadFrom(ini).Toolbar;
        File.WriteAllText(ini, "SettingsVersion=12\nToolbar=basemap,contacts\n");
        string kept = Settings.LoadFrom(ini).Toolbar;
        Check("range/bearing", "an older top bar gets it once, after Drop marker (" + up + "); a top bar saved without it stays so", () => up == "basemap,contacts,chat,marker,shapes,rangebearing,mgrsgrid,labels,emergency" && kept == "basemap,contacts");

        if (Map.Side.Open) { Call(Form, "ClosePanel"); Pump(200); }
        var tb = Cfg.Toolbar.Split(',').ToList();
        if (!tb.Contains("rangebearing")) { Cfg.Toolbar = string.Join(",", tb.Concat(new[] { "rangebearing" })); Call(Form, "ApplyToolbar"); Pump(200); Repaint(); }
        Check("range/bearing", "Range & bearing icon on the top bar", () => Buttons().ContainsKey("tool:rangebearing"));
        Map.FollowSelf = false;
        if (Store.Self == null) { Send(SelfPort, Ev("SELF-1", "a-f-G-U-C", 39.8533, 25.21, "Me")); WaitFor(() => Store.Self != null); }
        var self = Store.Self.Event;
        Map.CenterOn(self.Lat, self.Lon); Map.View.Zoom = 15; Repaint();
        TapButton("tool:rangebearing");
        Check("range/bearing", "tapping it turns it on and saves that at once", () => Map.ShowRangeBearing && Settings.LoadFrom(Cfg.Path).RangeBearing);

        // A point 1 km due east of ownship.
        double dLon = 1000.0 / (111320.0 * Math.Cos(self.Lat * Math.PI / 180));
        var e = Map.View.ToScreen(self.Lat, self.Lon + dLon);
        var p = new Point((int)Math.Round(e.X), (int)Math.Round(e.Y));
        Hover(p);
        var shot = Capture("range-bearing");
        var a = Map.View.ToScreen(self.Lat, self.Lon);
        // Rob (v0.8.8): thinner and slightly darker. Count line pixels across the midpoint (the line runs east, so look up and down).
        int mx = (int)((a.X + p.X) / 2), my = (int)((a.Y + p.Y) / 2), across = 0;
        for (int d = -5; d <= 5; d++) if (Near(shot.GetPixel(mx, my + d), MapView.RbColor, 45)) across++;
        var mid = shot.GetPixel(mx, my);
        string text = Map.RbNow;
        Check("range/bearing", "line from ownship to the cursor shows bearing and range: " + text,
            () => Math.Abs(Map.RbRange - 1000) < 15 && Math.Abs(Map.RbBearing - 90) < 1 && (text == "090°T  1.00 km" || text == "090°T  999 m" || text == "090°T  1.01 km"));
        Check("range/bearing", "the line is drawn (amber at its midpoint) with its label on the map",
            () => across >= 1 && !Map.RbLabelRect.IsEmpty && Map.RbLabelRect.Right <= Map.Width && Map.RbLabelRect.Top >= 0);
        Check("range/bearing", $"the line is thin ({across} px across, was 3) and darker amber {MapView.RbColor.R},{MapView.RbColor.G},{MapView.RbColor.B} with a dark edge",
            () => across <= 2 && MapView.RbColor.R < 255 && MapView.RbColor.G < 210);
        shot.Dispose();
        var lr = Map.RbLabelRect;
        Check("range/bearing", $"by default the readout sits bottom left, just above the grid readout (at {lr.X:0},{lr.Y:0} {lr.Width:0}x{lr.Height:0})",
            () => Map.RbLabelPlace == "corner" && lr.X < 20 && lr.Bottom <= Map.Height - 62 && lr.Bottom > Map.Height - 62 - 20);
        OpenTile("Settings");
        ButtonItem RbBtn() => Map.Side.Items.OfType<ButtonItem>().FirstOrDefault(i => i.Text.StartsWith("Range & bearing readout:"));
        Check("range/bearing", "Settings has \"Range & bearing readout: bottom left\"", () => RbBtn() != null && RbBtn().Text.EndsWith("bottom left"));
        RbBtn().OnClick(); Pump(200);
        Check("range/bearing", "tapping it moves the readout beside the cursor and saves that", () => Map.RbLabelPlace == "cursor" && Settings.LoadFrom(Cfg.Path).RangeBearingLabel == "cursor" && RbBtn().Text.EndsWith("by the cursor"));
        Call(Form, "ClosePanel"); Pump(200);
        Hover(p); Capture("range-bearing-cursor");
        lr = Map.RbLabelRect;
        Check("range/bearing", $"the readout is then beside the cursor (at {lr.X:0},{lr.Y:0})", () => Math.Abs(lr.X - p.X) < 40 && Math.Abs(lr.Y - p.Y) < 60);
        var f3 = new MainForm(Settings.LoadFrom(Cfg.Path));
        string place = ((MapView)Field(f3, "_map")).RbLabelPlace; f3.Dispose();
        Check("range/bearing", "the readout position is kept after a restart", () => place == "cursor");
        OpenTile("Settings"); RbBtn().OnClick(); Pump(200); Call(Form, "ClosePanel"); Pump(200);
        Check("range/bearing", "tapping again puts it back bottom left", () => Map.RbLabelPlace == "corner" && Settings.LoadFrom(Cfg.Path).RangeBearingLabel == "corner");
        string rbIni = Path.Combine(Out, "rb-place.ini");
        File.WriteAllText(rbIni, "RangeBearingLabel=Cursor\n"); bool c1 = Settings.LoadFrom(rbIni).RangeBearingLabel == "cursor";
        File.WriteAllText(rbIni, "RangeBearingLabel=middle\n"); bool c2 = Settings.LoadFrom(rbIni).RangeBearingLabel == "corner";
        Check("range/bearing", "RangeBearingLabel= in settings.ini reads cursor or corner (anything else is corner)", () => c1 && c2);
        Hover(p);
        var n = Map.View.ToScreen(self.Lat + 500.0 / 111320.0, self.Lon);
        Hover(new Point((int)Math.Round(n.X), (int)Math.Round(n.Y)));
        Check("range/bearing", "it follows the cursor: 500 m north reads " + Map.RbNow,
            () => Math.Abs(Map.RbRange - 500) < 10 && (Map.RbBearing < 1 || Map.RbBearing > 359));

        // v0.9.22 (Rob): magnetic bearings with the DCS model (NOAA WMM picked by date, DCS World\Data\MagVar\COF).
        {
            Hover(p);
            OpenTile("Settings");
            ButtonItem BrBtn() => Map.Side.Items.OfType<ButtonItem>().FirstOrDefault(i => i.Text.StartsWith("Bearings:"));
            Check("bearings", "Settings has \"Bearings: true (°T)\" (true is the default)", () => BrBtn() != null && BrBtn().Text.Contains("true (°T)") && !Bearings.UseMagnetic);
            BrBtn().OnClick(); Pump(200);
            ButtonItem Pick(string start) => Map.Side.Items.OfType<ButtonItem>().FirstOrDefault(i => i.Text.Contains(start));
            Check("bearings", "it opens the Bearings page with True and Magnetic", () => Map.Side.Title == "Bearings" && Pick("True (°T)") != null && Pick("Magnetic (°M)") != null);
            Pick("Magnetic (°M)").OnClick(); Pump(200);
            double dec = Magnetic.Declination(self.Lat, self.Lon);
            Check("bearings", $"Magnetic is saved (Bearings=magnetic) and the page shows the declination here ({dec:0.0}° E, {Magnetic.ModelName()})",
                () => Bearings.UseMagnetic && Settings.LoadFrom(Cfg.Path).Bearings == "magnetic" && Map.Side.Items.OfType<TextItem>().Any(t => t.Text.StartsWith("Declination " + Bearings.DeclinationText(self.Lat, self.Lon))));
            CheckPageRender("bearings");
            Directory.CreateDirectory(Path.Combine(Out, "guide")); Shot("bearings");
            Call(Form, "ClosePanel"); Pump(200);
            Hover(p); Repaint();
            string want = ((int)Math.Round(((90 - dec) % 360 + 360) % 360)).ToString("000") + "°M";
            Check("bearings", "the R&B readout turns magnetic: 1 km east reads " + Map.RbNow + " (" + want + ")", () => Map.RbNow.StartsWith(want));
            Capture("range-bearing-magnetic").Dispose();
            // Mission date: DCS uses the model of the mission's year. 2016-06-21 (the DCS default date) -> WMM-2015.
            OpenTile("Settings"); BrBtn().OnClick(); Pump(200);
            var dateField = Map.Side.Items.OfType<FieldItem>().First();
            dateField.Value = "2016-06-21";
            Map.Side.Items.OfType<ButtonItem>().First(i => i.Text == "Apply date").OnClick(); Pump(200);
            Check("bearings", "a typed date (2016-06-21, DCS's default mission date) is saved and picks WMM-2015, as DCS does",
                () => Settings.LoadFrom(Cfg.Path).MagneticDate == "2016-06-21" && Magnetic.ModelName() == "WMM-2015" && Map.Side.Items.OfType<TextItem>().Any(t => t.Text.Contains("WMM-2015, 2016-06-21")));
            var f4 = new MainForm(Settings.LoadFrom(Cfg.Path)); f4.Dispose();
            Check("bearings", "magnetic and the date are back after a restart", () => Bearings.UseMagnetic && Magnetic.ModelName() == "WMM-2015");
            Map.Side.Items.OfType<FieldItem>().First().Value = ""; Map.Side.Items.OfType<ButtonItem>().First(i => i.Text == "Apply date").OnClick(); Pump(200);
            Check("bearings", "an empty date means today", () => Settings.LoadFrom(Cfg.Path).MagneticDate == "" && Magnetic.ModelDate == null);
            Pick("True (°T)").OnClick(); Pump(200);
            Call(Form, "ClosePanel"); Pump(200);
            Hover(p); Repaint();
            Check("bearings", "back to True: " + Map.RbNow, () => !Bearings.UseMagnetic && Map.RbNow.StartsWith("090°T") && Settings.LoadFrom(Cfg.Path).Bearings == "true");
        }

        // v0.9.24 (Rob): Report a bug. Saves a zip with the report and a map picture, opens a filled-in GitHub issue.
        {
            Call(Form, "ClosePanel"); Pump(200);
            Cfg.TakPassword = "hunter2-secret"; Cfg.Save();
            OpenTile("Report a bug");
            var fields = Map.Side.Items.OfType<FieldItem>().ToList();
            Check("bug report", "Report a bug tile opens the page with title, what happened, steps, expected and name boxes, and picture/log choices (both on)",
                () => Page == "bugreport" && Map.Side.Title == "Report a bug" && fields.Count == 5 && Map.Side.Items.OfType<CheckItem>().Count(c => c.Value) == 2
                      && PanelButton("Save report and open GitHub") != null && PanelButton("Save report only") != null);
            Tap(PanelButton("Save report only").Rect); Pump(200);
            Check("bug report", "an empty report is not saved (asks what happened)", () => Page == "bugreport" && (Map.Toast ?? "").StartsWith("Say what happened"));
            Map.Toast = null;
            void Fill(int i, string txt) { var f = Map.Side.Items.OfType<FieldItem>().ElementAt(i); Map.Side.Scroll = Math.Max(0, Map.Side.Scroll + f.Rect.Top - Map.Height / 2); Repaint(); f = Map.Side.Items.OfType<FieldItem>().ElementAt(i); Tap(f.Rect); Type(txt); }
            Map.Side.Scroll = 0; Repaint();
            Fill(0, "Hostile icon stays after delete");
            Fill(1, "I deleted a hostile marker in ATAK but it stayed on TABTAK.");
            Fill(2, "Drop a hostile, delete it on the ATAK phone");
            Fill(3, "It goes away");
            Check("bug report", "typing fills the boxes and the report keeps it",
                () => Field(Form, "_bug") is BugReport d && d.Title == "Hostile icon stays after delete" && d.What.StartsWith("I deleted") && d.Steps.StartsWith("Drop") && d.Expected == "It goes away");
            Map.Side.Scroll = 0; Repaint();
            CheckPageRender("bugreport");
            Shot("bugreport");
            var before = Directory.Exists(BugReport.Folder) ? Directory.GetFiles(BugReport.Folder, "*.zip").Length : 0;
            Tap(PanelButton("Save report only").Rect); Pump(400);
            var zips = Directory.Exists(BugReport.Folder) ? Directory.GetFiles(BugReport.Folder, "*.zip") : new string[0];
            string zip = (string)Field(Form, "_bugZip"), url = (string)Field(Form, "_bugUrl");
            Check("bug report", "Save report only saves a TABTAK-bug-<time>.zip under %LOCALAPPDATA%\\TABTAK\\bugreports and shows Report saved",
                () => Page == "bugreport-done" && zips.Length == before + 1 && zip != null && File.Exists(zip) && Path.GetFileName(zip).StartsWith("TABTAK-bug-") && Map.Side.Items.OfType<TextItem>().Any(t => t.Text == zip));
            string md = ""; System.Drawing.Size picSize = System.Drawing.Size.Empty;
            try
            {
                using (var za = System.IO.Compression.ZipFile.OpenRead(zip))
                {
                    md = new StreamReader(za.GetEntry("report.md").Open()).ReadToEnd();
                    using (var ps = za.GetEntry("screenshot.png").Open()) using (var ms = new MemoryStream()) { ps.CopyTo(ms); ms.Position = 0; using (var bmp = new Bitmap(ms)) picSize = bmp.Size; }
                }
            }
            catch (Exception ex) { md = "ERROR " + ex.Message; }
            Check("bug report", "report.md has what was typed, the version, Windows, feeds, TAK Server and the map",
                () => md.StartsWith(BugReport.Marker) && md.Contains("I deleted a hostile marker in ATAK but it stayed on TABTAK.") && md.Contains("Version: TABTAK " + Ver)
                      && md.Contains("- Windows: ") && md.Contains("- Feed: ") && md.Contains("- TAK Server: ") && md.Contains("- Items on the map: "));
            Check("bug report", "report.md has the recent log (start, toasts) and the settings with the TAK password taken out",
                () => md.Contains("### Recent log") && md.Contains(" window open, settings ") && md.Contains("Say what happened first") && md.Contains("TakPassword=(removed)") && !md.Contains("hunter2-secret"));
            string logTxt = "";
            try { using (var za = System.IO.Compression.ZipFile.OpenRead(zip)) logTxt = za.GetEntry("logs/tabtak.log") == null ? "" : new StreamReader(za.GetEntry("logs/tabtak.log").Open()).ReadToEnd(); }
            catch (Exception ex) { logTxt = "ERROR " + ex.Message; }
            Check("bug report", $"the log file is attached by itself (logs/tabtak.log, {logTxt.Length / 1024} KB) and names the version",
                () => logTxt.Contains(" log started.") && logTxt.Contains("TABTAK " + Ver) && md.Contains("- Log files: logs/tabtak.log"));
            Check("bug report", "the log records feeds, new and deleted items, what was sent to ArmaTAK, banners and the bug report itself",
                () => logTxt.Contains("INFO  Listening: UDP ") && logTxt.Contains("INFO  New on the map: ") && logTxt.Contains("INFO  Deleted by sender: ")
                      && logTxt.Contains("INFO  Sent to 127.0.0.1:") && logTxt.Contains("INFO  Say what happened first") && logTxt.Contains("INFO  Saving bug report: [Bug] Hostile icon stays after delete"));
            Check("bug report", "nothing secret in the log (the TAK password typed in Settings)", () => !logTxt.Contains("hunter2"));
            Check("bug report", $"the zip has a picture of the whole map without the panel ({picSize.Width}×{picSize.Height})", () => picSize.Width == Map.Width && picSize.Height == Map.Height);
            string ub = url == null ? "" : Uri.UnescapeDataString(url);
            Check("bug report", "the GitHub link opens a new issue on Roborob1234/TABTAK titled \"[Bug] ...\" with the report, short enough for a browser, no settings",
                () => url != null && url.StartsWith("https://github.com/Roborob1234/TABTAK/issues/new?") && ub.Contains("title=[Bug] Hostile icon stays after delete")
                      && ub.Contains("I deleted a hostile marker") && url.Length < 6000 && !ub.Contains("hunter2") && !ub.Contains("### Settings"));
            Check("bug report", "Report saved has Open GitHub again, Show the zip, Copy report text and Start a new report",
                () => new[] { "Open GitHub again", "Show the zip in Explorer", "Copy report text", "Start a new report" }.All(t => PanelButton(t) != null));
            CheckPageRender("bugreport-done");
            Shot("bugreport-done");
            Tap(PanelButton("Start a new report").Rect); Pump(300);
            Check("bug report", "Start a new report opens an empty form", () => Page == "bugreport" && Map.Side.Items.OfType<FieldItem>().Take(4).All(f => f.Value == ""));
            OpenTile("Settings");
            Check("bug report", "Settings > About has Report a bug… and Open the log folder, and names the log file",
                () => PanelButton("Report a bug") != null && PanelButton("Open the log folder") != null && Map.Side.Items.OfType<TextItem>().Any(t => t.Text == "Log: " + AppLog.FilePath) && File.Exists(AppLog.FilePath));
            Call(Form, "ClosePanel"); Pump(200);
            // An error on the window's thread: TABTAK keeps running, keeps it for the next start and offers a report.
            if (File.Exists(AppLog.CrashFile)) File.Delete(AppLog.CrashFile);
            Form.OnAppError(new InvalidOperationException("release-check test error")); Pump(300); Repaint();
            Check("bug report", "an error shows a banner offering a report, and is kept in last-crash.txt",
                () => (Map.Toast ?? "").Contains("Tap here to report it") && File.Exists(AppLog.CrashFile) && File.ReadAllText(AppLog.CrashFile).Contains("release-check test error"));
            Shot("bugreport-error");
            ((Action)Map.ToastClicked)(); Pump(300);
            Check("bug report", "tapping the banner opens Report a bug with the error added", () => Page == "bugreport" && Map.Side.Items.OfType<TextItem>().Any(t => t.Text.StartsWith("TABTAK closed with an error")));
            string crash = AppLog.TakeCrash();
            Check("bug report", "the next start finds the error once", () => crash != null && crash.Contains("release-check test error") && AppLog.TakeCrash() == null);
            Cfg.TakPassword = ""; Cfg.Save();
            Call(Form, "ClosePanel"); Pump(200); Map.Toast = null;
        }

        // v0.9.24 (Rob): Settings > Auto-publish markers (TAK Data Sync mission) on/off.
        {
            OpenTile("Settings");
            Check("auto-publish", "Settings has \"Auto-publish markers: on\" (on by default, as before) under TAK Server mission",
                () => Cfg.AutoPublish && PanelButton("Auto-publish markers: on") != null && Map.Side.Items.OfType<HeadingItem>().Any(h => h.Text == "TAK Server mission"));
            Tap(PanelButton("Auto-publish markers").Rect); Pump(300);
            Check("auto-publish", "tapping it turns it off, saves AutoPublish=false and says Publish puts a marker into the mission",
                () => !Cfg.AutoPublish && Settings.LoadFrom(Cfg.Path).AutoPublish == false && PanelButton("Auto-publish markers: off") != null
                      && Map.Side.Items.OfType<TextItem>().Any(t => t.Text.StartsWith("Off:") && t.Text.Contains("Publish")));
            Shot("settings-autopublish");
            Tap(PanelButton("Auto-publish markers").Rect); Pump(300);
            Check("auto-publish", "tapping it again turns it back on", () => Cfg.AutoPublish && Settings.LoadFrom(Cfg.Path).AutoPublish);
            Call(Form, "ClosePanel"); Pump(200);
        }

        // v0.9.37 (Rob): update checker. A stand-in serves latest.json on this PC.
        {
            Call(Form, "ClosePanel"); Pump(200); Map.Toast = null;
            string answer = "{\"version\":\"9.9.9\",\"url\":\"https://github.com/Roborob1234/TABTAK-Public/releases\",\"notes\":\"Stand-in release.\"}";
            int port; { var l = new TcpListener(IPAddress.Loopback, 0); l.Start(); port = ((IPEndPoint)l.LocalEndpoint).Port; l.Stop(); }
            var http = new HttpListener(); http.Prefixes.Add("http://127.0.0.1:" + port + "/"); http.Start();
            int hits = 0;
            new Thread(() =>
            {
                try
                {
                    while (http.IsListening)
                    {
                        var ctx = http.GetContext(); hits++;
                        var b = Encoding.UTF8.GetBytes(answer); ctx.Response.ContentType = "application/json";
                        ctx.Response.OutputStream.Write(b, 0, b.Length); ctx.Response.Close();
                    }
                }
                catch { }
            }) { IsBackground = true }.Start();
            string savedUrl = Cfg.UpdateUrl;
            Cfg.UpdateUrl = "http://127.0.0.1:" + port + "/latest.json";
            OpenTile("Settings");
            Check("updates", "Settings > About shows the update state and \"Check for updates…\"", () => PanelButton("Check for updates") != null && Map.Side.Items.OfType<TextItem>().Any(t => t.Text == "Not checked yet." || t.Text == "Automatic update checks are off."));
            Tap(PanelButton("Check for updates").Rect); Pump(300);
            Check("updates", "Check for updates… opens the Updates page with this version, Check now and the automatic toggle", () => Page == "update" && Map.Side.Title == "Updates"
                && Map.Side.Items.OfType<TextItem>().Any(t => t.Text == "This is TABTAK " + Settings.AppVersion + ".") && PanelButton("Check now") != null && PanelButton("Check automatically: off") != null);
            Tap(PanelButton("Check now").Rect);
            for (int i = 0; i < 50 && (bool)Field(Form, "_updateChecking"); i++) Pump(100);
            Pump(300);
            Check("updates", "a newer version is announced with a banner that opens the Updates page", () => hits >= 1 && (Map.Toast ?? "").StartsWith("TABTAK 9.9.9 is out (you have " + Settings.AppVersion + ")") && Map.ToastClicked != null);
            Check("updates", "the Updates page names the new version, its notes and Open the download page", () => Page == "update"
                && Map.Side.Items.OfType<TextItem>().Any(t => t.Text.StartsWith("TABTAK 9.9.9 is available")) && Map.Side.Items.OfType<TextItem>().Any(t => t.Text == "What's new: Stand-in release.")
                && PanelButton("Open the download page") != null && Map.Side.Items.OfType<TextItem>().Any(t => t.Text == "https://github.com/Roborob1234/TABTAK-Public/releases"));
            CheckPageRender("update");
            Shot("update");
            answer = "{\"version\":\"" + Settings.AppVersion + "\",\"url\":\"https://example.org/\"}";
            Tap(PanelButton("Check now").Rect);
            for (int i = 0; i < 50 && (bool)Field(Form, "_updateChecking"); i++) Pump(100);
            Pump(300);
            Check("updates", "the same version says this is the latest", () => (Map.Toast ?? "").Contains("is the latest version") && Map.Side.Items.OfType<TextItem>().Any(t => t.Text.StartsWith("This is the latest version")) && !Map.Side.Items.OfType<ButtonItem>().Any(b => b.Text == "Open the download page"));
            answer = "<html>not json</html>";
            Tap(PanelButton("Check now").Rect);
            for (int i = 0; i < 50 && (bool)Field(Form, "_updateChecking"); i++) Pump(100);
            Pump(300);
            Check("updates", "an unreadable answer says it could not check", () => Map.Side.Items.OfType<TextItem>().Any(t => t.Text.StartsWith("Could not check for updates")));
            Tap(PanelButton("Check automatically").Rect); Pump(300);
            Check("updates", "the automatic toggle is saved (UpdateCheck=true)", () => Settings.LoadFrom(Cfg.Path).UpdateCheck && PanelButton("Check automatically: on") != null);
            Tap(PanelButton("Check automatically").Rect); Pump(300);
            Check("updates", "and off again", () => !Settings.LoadFrom(Cfg.Path).UpdateCheck);
            http.Stop(); Cfg.UpdateUrl = savedUrl; Cfg.Save();
            Call(Form, "ClosePanel"); Pump(200); Map.Toast = null;
        }

        // Inside the tablet: input passed on without the Windows cursor, drawn pointer at the end of the line.
        MapView.RealCursor = () => Map.PointToScreen(new Point(3, 3));
        Hover(p);
        Check("range/bearing", "with the tablet pointer the line ends at the drawn pointer", () => Map.PointerShown && Map.PointerAt == p && Math.Abs(Map.RbRange - 1000) < 15);
        MapView.RealCursor = () => Control.MousePosition; Map.HidePointer();

        typeof(Control).GetMethod("OnMouseLeave", BindingFlags.NonPublic | BindingFlags.Instance).Invoke(Map, new object[] { EventArgs.Empty });
        Repaint();
        Check("range/bearing", "no line when the cursor is off the map", () => double.IsNaN(Map.RbRange));

        var f2 = new MainForm(Settings.LoadFrom(Cfg.Path));
        bool restored = ((MapView)Field(f2, "_map")).ShowRangeBearing; f2.Dispose();
        Check("range/bearing", "it is still on after a restart", () => restored);
        TapButton("tool:rangebearing");
        Check("range/bearing", "tapping again turns it off, also remembered", () => !Map.ShowRangeBearing && !Settings.LoadFrom(Cfg.Path).RangeBearing);
    }

    /// <summary>Rob: "add a version number to the EXE so I can ensure I'm loading the correct version".</summary>
    static void VersionChecks()
    {
        string exe = typeof(Settings).Assembly.Location;
        var fvi = System.Diagnostics.FileVersionInfo.GetVersionInfo(exe);
        Check("version", "the app's version is the release number " + Ver + " (got " + Settings.AppVersion + ")", () => Ver != "" && Settings.AppVersion == Ver);
        Check("version", "Windows file version " + fvi.FileVersion + " and product version " + fvi.ProductVersion + " (Explorer > Properties > Details)",
            () => fvi.FileVersion == Ver + ".0" && fvi.ProductVersion == Ver);
        Check("version", "the window title is \"" + Form.Text + "\"", () => Form.Text == "TABTAK " + Ver);
        OpenMenu();
        Check("version", "the tool menu shows TABTAK " + Ver, () => Map.Side.Items.OfType<TextItem>().Any(t => t.Text == "TABTAK " + Ver));
        Capture("version-menu");
        OpenTile("Settings");
        Check("version", "Settings > About shows the version and the program's path",
            () => Map.Side.Items.OfType<TextItem>().Any(t => t.Text.StartsWith("TABTAK " + Ver + " (TABTAK.exe version " + Ver + ")"))
               && Map.Side.Items.OfType<TextItem>().Any(t => t.Text.StartsWith("Program: ")));
        Call(Form, "ClosePanel"); Pump(200);
    }

    /// <summary>
    /// v0.9.17 (Rob: map drag in the Field Tablet is very laggy). With Arma in front the tablet posts WM_MOUSEMOVE
    /// with MK_LBUTTON in wParam while this thread's key state says no button is down. The map must still pan.
    /// </summary>
    static void TabletDragCheck()
    {
        Check("tablet drag", "buttons come from the posted message when the key state has none",
            () => MapView.HeldButtons(MouseButtons.None, 0x0001) == MouseButtons.Left && MapView.HeldButtons(MouseButtons.None, 0x0002) == MouseButtons.Right
               && MapView.HeldButtons(MouseButtons.None, 0) == MouseButtons.None && MapView.HeldButtons(MouseButtons.Left, 0) == MouseButtons.Left);
        if (Map.Side.Open) { Call(Form, "ClosePanel"); Pump(200); }
        Map.FollowSelf = false; Map.CenterOn(39.86, 25.23); Map.View.Zoom = 15; Repaint();
        var wndProc = typeof(MapView).GetMethod("WndProc", BindingFlags.NonPublic | BindingFlags.Instance);
        var a = new Point(Map.Width / 3, Map.Height / 2);
        double lat0 = Map.View.CenterLat, lon0 = Map.View.CenterLon;
        var before = Map.View.ToScreen(lat0, lon0);
        MouseEv("OnMouseDown", MouseButtons.Left, a);
        int moves = 0;
        for (int i = 1; i <= 10; i++)
        {
            var p = new Point(a.X + i * 12, a.Y + i * 6);
            // Exactly what the tablet's PostMouse sends: WM_MOUSEMOVE, wParam MK_LBUTTON, lParam client y<<16 | x.
            var m = Message.Create(Map.Handle, 0x0200, new IntPtr(0x0001), new IntPtr((p.Y << 16) | (p.X & 0xFFFF)));
            object[] args = { m }; wndProc.Invoke(Map, args); moves++;
        }
        var end = new Point(a.X + 120, a.Y + 60);
        MouseEv("OnMouseUp", MouseButtons.Left, end);
        Pump(100);
        // The point that was under the press is now under the release point: the map moved 120 x 60 px with the pointer.
        var now = Map.View.ToScreen(lat0, lon0);
        double mx = now.X - before.X, my = now.Y - before.Y;
        Check("tablet drag", $"a drag posted by the tablet (WM_MOUSEMOVE + MK_LBUTTON, no key state) pans the map with the pointer ({mx:0} x {my:0} px for 120 x 60)",
            () => Math.Abs(mx - 120) <= 2 && Math.Abs(my - 60) <= 2);
        Check("tablet drag", "the drag does not open a page or panel", () => !Map.Side.Open);
    }

    static void PointerChecks()
    {
        var realWas = MapView.RealCursor; var gameWas = MapView.GameHasFocus; string modeWas = Map.PointerMode;
        Check("pointer", "the default is auto", () => new Settings().Pointer == "auto" && modeWas == "auto");
        try
        {
            if (Map.Side.Open) { Call(Form, "ClosePanel"); Pump(200); }
            var p = new Point(Map.Width / 3, Map.Height / 2);
            Map.PointerMode = "auto";
            MapView.GameHasFocus = () => false; MapView.RealCursor = () => Map.PointToScreen(p);
            Hover(p);
            Check("pointer", "on the desktop (real cursor at the input point, Arma not in front) no extra pointer is drawn", () => !Map.PointerShown);

            MapView.RealCursor = () => Map.PointToScreen(new Point(3, 3));
            Hover(p);
            var shot = Capture("pointer-tablet");
            // Over the map it is a small black + (Rob, v0.8.8): black along both arms through the point, not beyond ~8 px.
            int arms = 0, far = 0;
            for (int d = -6; d <= 6; d++)
            {
                if (d == 0) continue;
                if (Near(shot.GetPixel(p.X + d, p.Y), Color.Black, 30)) arms++;
                if (Near(shot.GetPixel(p.X, p.Y + d), Color.Black, 30)) arms++;
            }
            for (int d = 11; d <= 16; d++) if (Near(shot.GetPixel(p.X + d, p.Y), Color.Black, 30) || Near(shot.GetPixel(p.X, p.Y + d), Color.Black, 30)) far++;
            bool centre = Near(shot.GetPixel(p.X, p.Y), Color.Black, 30);
            shot.Dispose();
            Check("pointer", $"input passed on by the tablet (Windows cursor elsewhere) draws a small black + crosshair at the input point ({arms} of 24 arm pixels black)",
                () => Map.PointerShown && Map.PointerAt == p && centre && arms >= 22 && far == 0);
            Check("pointer", "the Windows cursor over the map is the crosshair too, and the normal arrow over buttons",
                () => Map.Cursor != Cursors.Default && Map.OverMap(p) && !Map.OverMap(new Point(Map.Width - 20, 20)));

            MapView.RealCursor = () => Map.PointToScreen(p); MapView.GameHasFocus = () => true;
            var q = new Point(p.X + 40, p.Y + 20);
            MapView.RealCursor = () => Map.PointToScreen(q);
            Hover(q);
            Check("pointer", "with Arma in front (mission bridge) the pointer is drawn and follows the mouse", () => Map.PointerShown && Map.PointerAt == q);

            OpenMenu();
            var r = new Point(Map.Width - Map.SideWidth / 2, Map.Height / 2);
            Hover(r);
            shot = Capture("pointer-panel");
            var px = shot.GetPixel(r.X + 3, r.Y + 12); shot.Dispose();
            Check("pointer", "it is drawn over the side panel too", () => Map.PointerShown && px.R > 235 && px.G > 235 && px.B > 235);
            Call(Form, "ClosePanel"); Pump(200);

            // v0.9.17 (Rob: the cursor vanishes behind the tablet and comes back). Windows answers every move the
            // tablet posts with WM_MOUSELEAVE (the real cursor is not over TABTAK): with Arma in front that must not hide it.
            var leave = typeof(Control).GetMethod("OnMouseLeave", BindingFlags.NonPublic | BindingFlags.Instance);
            Hover(q); leave.Invoke(Map, new object[] { EventArgs.Empty });
            Check("pointer", "with Arma in front a mouse-leave mid-map keeps the drawn pointer (tablet input, v0.9.17)", () => Map.PointerShown && Map.PointerAt == q);
            var edgePt = new Point(4, Map.Height / 2);
            Hover(edgePt); leave.Invoke(Map, new object[] { EventArgs.Empty });
            Check("pointer", "with Arma in front it goes when it leaves over the window's edge", () => !Map.PointerShown);
            MapView.GameHasFocus = () => false; MapView.RealCursor = () => Map.PointToScreen(new Point(3, 3));
            Hover(q); leave.Invoke(Map, new object[] { EventArgs.Empty });
            Check("pointer", "it goes when the mouse leaves the window (Arma not in front)", () => !Map.PointerShown);
            MapView.GameHasFocus = () => true;

            TabletDragCheck();

            Map.PointerMode = "off"; Hover(p);
            Check("pointer", "Pointer=off never draws it", () => !Map.PointerShown);
            MapView.GameHasFocus = () => false; MapView.RealCursor = () => Map.PointToScreen(p);
            Map.PointerMode = "on"; Hover(p);
            Check("pointer", "Pointer=on always draws it", () => Map.PointerShown);
            Map.HidePointer();

            string ini = Path.Combine(Out, "pointer-settings.ini");
            File.WriteAllText(ini, "Pointer=ON\n"); bool on = Settings.LoadFrom(ini).Pointer == "on";
            File.WriteAllText(ini, "Pointer=sideways\n"); bool bad = Settings.LoadFrom(ini).Pointer == "auto";
            var st = Settings.LoadFrom(ini); st.Pointer = "off"; st.Save(); bool saved = Settings.LoadFrom(ini).Pointer == "off";
            Check("pointer", "Pointer= in settings.ini is read (on/off/auto, anything else is auto) and saved", () => on && bad && saved);

            Map.PointerMode = "auto";
            OpenTile("Settings");
            ButtonItem Btn() => Map.Side.Items.OfType<ButtonItem>().FirstOrDefault(i => i.Text.StartsWith("Tablet pointer:"));
            Check("pointer", "Settings has a Tablet pointer button showing auto", () => Btn() != null && Btn().Text == "Tablet pointer: auto");
            var seen = new List<string>();
            for (int i = 0; i < 3 && Btn() != null; i++) { Btn().OnClick(); Pump(200); seen.Add(Map.PointerMode); }
            Check("pointer", "tapping it cycles always, off, auto (" + string.Join(", ", seen) + ")", () => seen.SequenceEqual(new[] { "on", "off", "auto" }));
            Call(Form, "ClosePanel"); Pump(200);
        }
        finally { MapView.RealCursor = realWas; MapView.GameHasFocus = gameWas; Map.PointerMode = modeWas; Map.HidePointer(); }
    }

    /// <summary>
    /// MIL-STD-2525C tactical graphics as ArmaTAK's tactical.rs (and the APP-28 CoT builder) send them:
    /// tests/data/armatak-tactical-graphics.xml is that code's own output.
    /// </summary>
    static void TacticalGraphicChecks()
    {
        Check("graphics", "SIDC maps to the 2525C key (units and single-point graphics)",
            () => Symbols.SidcKey("SHGPUCI--------") == "h|S-G-UCI---" && Symbols.SidcKey("GFGPGPPD-------") == "f|G-G-GPPD--" && Symbols.SidcKey("x") == null);
        Check("graphics", "single-point graphics have symbols (decision point, contact point, AXP)",
            () => new[] { "GFGPGPPD-------", "GFGPGPPC-------", "GFSPPX---------" }.All(s => Symbols.ForSidc(s) != null && Symbols.ResolvedSidcKey(s) == Symbols.SidcKey(s)));
        Check("graphics", "graphic kinds from the SIDC",
            () => TacticalGraphics.KindOf("GFGPOLAGM-----X") == TacticalGraphics.Kind.Axis && TacticalGraphics.KindOf("GFTPK----------") == TacticalGraphics.Kind.Axis
                && TacticalGraphics.KindOf("GFGPOLKGM-----X") == TacticalGraphics.Kind.Arrow && TacticalGraphics.KindOf("GFTPB----------") == TacticalGraphics.Kind.Block
                && TacticalGraphics.KindOf("GFTPL----------") == TacticalGraphics.Kind.Delay && TacticalGraphics.KindOf("GFTPQ----------") == TacticalGraphics.Kind.Retain
                && TacticalGraphics.KindOf("GFTPUS---------") == TacticalGraphics.Kind.Screen && TacticalGraphics.KindOf("GFGASAN--------") == TacticalGraphics.Kind.Area
                && TacticalGraphics.KindOf("GFGPGLP--------") == TacticalGraphics.Kind.PhaseLine && TacticalGraphics.KindOf("SFGPUCI--------") == TacticalGraphics.Kind.None);

        // Feed ArmaTAK's own output (times refreshed so nothing is stale).
        var now = DateTime.UtcNow;
        string xml = File.ReadAllText(Path.Combine(Repo, "tests", "data", "armatak-tactical-graphics.xml"));
        xml = System.Text.RegularExpressions.Regex.Replace(xml, "(time|start)=\"[^\"]*\"", m => $"{m.Groups[1].Value}=\"{T(now)}\"");
        xml = System.Text.RegularExpressions.Regex.Replace(xml, "stale=\"[^\"]*\"", $"stale=\"{T(now.AddMinutes(30))}\"");
        foreach (var line in xml.Split('\n').Where(l => l.Contains("<event"))) Send(Cfg.TeamPort, line);
        var uids = new[] { "tg-axis", "tg-rfa", "tg-dp", "tg-block", "tg-nai", "tg-pl" };
        Check("graphics", "all six ArmaTAK tactical graphics arrive", () => WaitFor(() => uids.All(u => Get(u) != null)));
        bool followWas = Map.FollowSelf; Map.FollowSelf = false;
        try
        {
            Call(Form, "ClosePanel"); Pump(200);
            Map.CenterOn(32.447, 36.71); Map.View.Zoom = 12.7; Pump(200); Repaint();
            var shot = Capture("tactical-graphics");
            var labels = Map.LastLabels ?? new string[0];
            Check("graphics", "2525C labels on the map: PL GOLD, NAI 3, B, 1 BG (got " + string.Join(", ", labels.Where(l => l.Length < 12)) + ")",
                () => labels.Contains("PL GOLD") && labels.Contains("NAI 3") && labels.Contains("B") && labels.Contains("1 BG"));
            Check("graphics", "the decision point uses the 2525C SIDC from __milsym", () => Get("tg-dp").Event.Sidc == "GFGPGPPD-------");
            // The axis is an outline: blue to the sides of its centre line, and nothing on the centre line itself.
            var axis = Get("tg-axis").Event;
            var mid = Map.View.ToScreen((axis.Points[0].Lat + axis.Points[1].Lat) / 2, axis.Points[0].Lon);
            bool Blue(Color c) => c.B > 180 && c.R < 90 && c.G < 140;
            int y = (int)mid.Y, cx = (int)mid.X;
            bool centreClear = Enumerable.Range(-2, 5).All(dx => !Blue(shot.GetPixel(cx + dx, y)));
            bool leftEdge = Enumerable.Range(3, 60).Any(dx => Blue(shot.GetPixel(cx - dx, y)));
            bool rightEdge = Enumerable.Range(3, 60).Any(dx => Blue(shot.GetPixel(cx + dx, y)));
            Check("graphics", "axis of advance is drawn as a 2525C axis (two shaft lines, clear centre)", () => centreClear && leftEdge && rightEdge);
            Map.Select("tg-rfa"); Pump(100);
            var lines = Map.DetailLines(Get("tg-rfa"), null);
            Check("graphics", "details show the SIDC and modifiers (" + string.Join(" | ", lines.Where(l => l.StartsWith("2525") || l.StartsWith("Radius") || l.StartsWith("Designation"))) + ")",
                () => lines.Contains("2525C: GFFPACRC-------") && lines.Contains("Radius: 150 m") && lines.Contains("Designation: CHURCH"));
            Map.Select(null);
        }
        finally { Map.FollowSelf = followWas; }
    }

    /// <summary>
    /// Arma map markers as ArmaTAK's map_symbol.rs sends them (v0.9.12): ArmaTAK Markers icons tinted with the marker
    /// colour, 2525C units with echelon / HQ / reinforced amplifiers, NATO Markers+ as 2525C point graphics.
    /// </summary>
    static void ArmaMarkerChecks()
    {
        Check("arma markers", "ArmaTAK Markers icons are embedded (472 marker classes, 184 drawings)", () => ArmaIcons.Count == 472 && ArmaIcons.GlyphCount == 184);
        Check("arma markers", "icon path and Arma class both find the icon",
            () => ArmaIcons.ByPath(ArmaIcons.IconsetUid + "/Draw/hd_objective.png").Class == "hd_objective" && ArmaIcons.ByClass("HD_Objective") != null
                && ArmaIcons.ByPath("COT_MAPPING_SPOTMAP/b-m-p-s-m/-1") == null && ArmaIcons.ByClass("b_inf") == null);
        Check("arma markers", "every icon draws (no missing drawing)", () => ArmaIcons.All.All(e => ArmaIcons.Image(e, Color.Red) != null));
        Check("arma markers", "icons take the marker colour (red objective is red inside)", () =>
        {
            var img = ArmaIcons.Image(ArmaIcons.ByClass("mil_box"), Color.FromArgb(255, 229, 0, 0));
            int red = 0;
            for (int y = 0; y < img.Height; y++) for (int x = 0; x < img.Width; x++) { var c = img.GetPixel(x, y); if (c.A > 200 && c.R > 150 && c.G < 60 && c.B < 60) red++; }
            return red > 50;
        });
        Check("arma markers", "a black icon keeps a light outline so it shows on dark maps", () =>
        {
            var img = ArmaIcons.Image(ArmaIcons.ByClass("mil_box"), Color.Black);
            int light = 0;
            for (int y = 0; y < img.Height; y++) for (int x = 0; x < img.Width; x++) { var c = img.GetPixel(x, y); if (c.A > 200 && c.R > 150 && c.G > 150 && c.B > 150) light++; }
            return light > 30;
        });
        Check("arma markers", "echelon texts (team ... army group)", () => MapView.EchelonText('A') == "Ø" && MapView.EchelonText('D') == "●●●" && MapView.EchelonText('E') == "I"
            && MapView.EchelonText('H') == "X" && MapView.EchelonText('L') == "XXXXX" && MapView.EchelonText('-') == "");

        var now = DateTime.UtcNow;
        string xml = File.ReadAllText(Path.Combine(Repo, "tests", "data", "armatak-marker-symbols.xml"));
        xml = System.Text.RegularExpressions.Regex.Replace(xml, "(time|start)=\"[^\"]*\"", m => m.Groups[1].Value + "=\"" + T(now) + "\"");
        xml = System.Text.RegularExpressions.Regex.Replace(xml, "stale=\"[^\"]*\"", "stale=\"" + T(now.AddMinutes(30)) + "\"");
        var events = xml.Split('\n').Where(l => l.Contains("<event")).ToList();
        foreach (var line in events) Send(Cfg.TeamPort, line);
        // The same unit without echelon / HQ / reinforced, to see what the amplifiers add.
        Send(Cfg.TeamPort, events[0].Replace("am-metis", "am-plain").Replace("SFGPUCI---AE---", "SFGPUCI--------").Replace("<unitmodifier code=\"F\">(+)</unitmodifier>", "")
            .Replace("lat=\"32.4520000\"", "lat=\"32.4400000\"").Replace("lon=\"36.7000000\"", "lon=\"36.7300000\""));
        var uids = new[] { "am-metis", "am-obj", "am-flag", "am-cp", "am-plain" };
        Check("arma markers", "ArmaTAK marker symbols arrive", () => WaitFor(() => uids.All(u => Get(u) != null)));
        bool followWas = Map.FollowSelf; Map.FollowSelf = false;
        bool labelsWas = Map.ShowLabels;
        try
        {
            Call(Form, "ClosePanel"); Pump(200);
            Map.ShowLabels = false;
            Map.CenterOn(32.446, 36.715); Map.View.Zoom = 14; Pump(200); Repaint();
            var shot = Capture("arma-markers");
            Func<string, PointF> at = u => Map.View.ToScreen(Get(u).Event.Lat, Get(u).Event.Lon);
            Func<PointF, int, int, int, int, Func<Color, bool>, int> count = (c, x0, y0, x1, y1, f) =>
            {
                int n = 0;
                for (int y = (int)c.Y + y0; y <= (int)c.Y + y1; y++) for (int x = (int)c.X + x0; x <= (int)c.X + x1; x++)
                    if (x >= 0 && y >= 0 && x < shot.Width && y < shot.Height && f(shot.GetPixel(x, y))) n++;
                return n;
            };
            Func<Color, bool> red = c => c.R > 170 && c.G < 70 && c.B < 70;
            Check("arma markers", "the red objective is drawn as a red Arma icon, not a dot", () => count(at("am-obj"), -12, -12, 12, 12, red) > 25);
            // Light, not pure white: Windows (GDI+ with ClearType) antialiases the small echelon text and its halo much more
            // than Mono does, so few halo pixels pass 200 there although the echelon is drawn. The map here is near 50.
            Func<Color, bool> light = c => c.R > 150 && c.G > 150 && c.B > 150;
            float k = Map.DpiScale;
            // The echelon is black text on a white halo above the frame; the map here is dark.
            int withEchelon = count(at("am-metis"), (int)(-14 * k), (int)(-30 * k), (int)(14 * k), (int)(-14 * k), light);
            int without = count(at("am-plain"), (int)(-14 * k), (int)(-30 * k), (int)(14 * k), (int)(-14 * k), light);
            Check("arma markers", "the company (I) and (+) are drawn above the Metis unit (halo pixels above the frame: " + withEchelon + " vs " + without + " without)", () => withEchelon > without + 20);
            int staff = count(at("am-metis"), (int)(-24 * k), (int)(10 * k), (int)(-10 * k), (int)(30 * k), c => c.R > 170 && c.G > 170 && c.B > 170);
            int noStaff = count(at("am-plain"), (int)(-24 * k), (int)(10 * k), (int)(-10 * k), (int)(30 * k), c => c.R > 170 && c.G > 170 && c.B > 170);
            Check("arma markers", "the HQ staff is drawn below the Metis unit (" + staff + " vs " + noStaff + ")", () => staff > noStaff + 10);
            Check("arma markers", "the check point uses its 2525C graphic", () => Symbols.ForSidc(Get("am-cp").Event.Sidc) != null);
            Map.ShowLabels = true; Repaint();
            Shot("arma-markers");
        }
        finally { Map.FollowSelf = followWas; Map.ShowLabels = labelsWas; }
    }

    /// <summary>
    /// v0.9.25: icon packs (ATAK iconset zips) loaded at run time from the Iconsets folder, e.g. the separate GPL-3
    /// pack of ATAK-CIV's 2525C symbols. The test pack here is made on the fly (no ATAK art in this repo).
    /// </summary>
    static void IconPackChecks()
    {
        Check("icon packs", "none installed by default: units use the built-in symbols", () => Iconsets.All.Count == 0 && Symbols.For("a-f-G-U-C-I") != null && !Symbols.For("a-f-G-U-C-I").FromPack);
        int builtInHeight = Symbols.For("a-f-G-U-C-I").Image.Height;
        string dir = Path.Combine(Path.GetTempPath(), "tabtak-iconpacks-" + Guid.NewGuid().ToString("N").Substring(0, 8));
        Directory.CreateDirectory(dir);
        string zip = Path.Combine(dir, "Test-Pack-1.0.zip");
        Func<Color, int, int, byte[]> png = (c, w, h) =>
        {
            using (var b = new Bitmap(32, 32, System.Drawing.Imaging.PixelFormat.Format32bppArgb))
            using (var ms = new MemoryStream())
            {
                using (var g = Graphics.FromImage(b)) { g.Clear(Color.Transparent); using (var br = new SolidBrush(c)) g.FillRectangle(br, (32 - w) / 2, (32 - h) / 2, w, h); }
                b.Save(ms, System.Drawing.Imaging.ImageFormat.Png); return ms.ToArray();
            }
        };
        using (var z = System.IO.Compression.ZipFile.Open(zip, System.IO.Compression.ZipArchiveMode.Create))
        {
            Action<string, byte[]> add = (n, d) => { using (var st = z.CreateEntry("Test-Pack/" + n).Open()) st.Write(d, 0, d.Length); };
            add("iconset.xml", System.Text.Encoding.UTF8.GetBytes("<?xml version=\"1.0\"?><iconset version=\"1\" name=\"Test pack\" uid=\"tabtak-test-pack\"/>"));
            add("NOTICE.txt", System.Text.Encoding.UTF8.GetBytes("Test pack for the release gate: CC0\nsecond line"));
            add("mil-std-2525c/sfgpuci--------.png", png(Color.FromArgb(255, 255, 128, 0), 30, 20));
            add("misc/flag.png", png(Color.FromArgb(255, 0, 255, 0), 20, 20));
            add("misc/huge.txt", new byte[10]);
        }
        Cfg.IconsetFolder = dir; Cfg.Save();
        OpenTile("Settings");
        var packsBtn = PanelButton("Icon packs:");
        Check("icon packs", "Settings shows \"Icon packs: none installed\"", () => packsBtn != null && packsBtn.Text.Contains("none installed"));
        packsBtn.OnClick(); Pump(200);
        Check("icon packs", "it opens the Icon packs page with its folder, Reload and the 2525C switch",
            () => Map.Side.Title == "Icon packs" && PanelButton("Reload icon packs") != null && PanelButton("● Draw 2525C symbols") != null && Map.Side.Items.OfType<TextItem>().Any(t => t.Text.Contains(dir)));
        PanelButton("Reload icon packs").OnClick(); Pump(300);
        Check("icon packs", "Reload finds the pack in IconsetFolder= (name, uid, 2 icons, 1 symbol, licence line)",
            () => Iconsets.All.Count == 1 && Iconsets.All[0].Name == "Test pack" && Iconsets.All[0].Uid == "tabtak-test-pack" && Iconsets.All[0].Files.Count == 2
                  && Iconsets.SymbolCount == 1 && Map.Side.Items.OfType<TextItem>().Any(t => t.Text == "Test pack for the release gate: CC0"));
        CheckPageRender("iconpacks");
        Directory.CreateDirectory(Path.Combine(Out, "guide")); Shot("iconpacks");
        var sym = Symbols.For("a-f-G-U-C-I");
        Check("icon packs", "the pack's sfgpuci-------- replaces the built-in infantry, trimmed and drawn the same height (" + (sym?.Image.Height ?? 0) + " vs " + builtInHeight + " px)",
            () => sym != null && sym.FromPack && Math.Abs(sym.Image.Height - builtInHeight) <= 1);
        Check("icon packs", "symbols the pack lacks keep the built-in ones (hostile infantry, friendly armour)",
            () => !Symbols.For("a-h-G-U-C-I").FromPack && !Symbols.For("a-f-G-U-C-A").FromPack && Symbols.For("a-f-G-U-C-A") != null);
        Check("icon packs", "a more exact built-in symbol wins over a pack parent (a-f-G-U-C-I-Z)", () => Symbols.For("a-f-G-U-C-I-Z") != null && (Symbols.ResolvedKey("a-f-G-U-C-I-Z") != "f|S-G-UCIZ--" || !Symbols.For("a-f-G-U-C-I-Z").FromPack));
        Check("icon packs", "an iconset path finds the pack's icon; other uids and missing files find nothing",
            () => Iconsets.ByPath("tabtak-test-pack/misc/flag.png") != null && Iconsets.ByPath("tabtak-test-pack/misc/none.png") == null && Iconsets.ByPath("other/misc/flag.png") == null && Iconsets.ByPath(null) == null);

        Call(Form, "ClosePanel"); Pump(200);
        bool followWas = Map.FollowSelf; Map.FollowSelf = false;
        bool labelsWas = Map.ShowLabels;
        try
        {
            Send(Cfg.TeamPort, Ev("ip-unit", "a-f-G-U-C-I", 39.80, 25.10, "PACK"));
            Send(Cfg.TeamPort, Ev("ip-flag", "b-m-p-s-m", 39.80, 25.13, "FLAG", "<usericon iconsetpath=\"tabtak-test-pack/misc/flag.png\"/>", 3600));
            Check("icon packs", "a unit and a marker with the pack's icon arrive", () => WaitFor(() => Get("ip-unit") != null && Get("ip-flag") != null));
            Map.ShowLabels = false;
            Map.CenterOn(39.80, 25.115); Map.View.Zoom = 13; Pump(200); Repaint();
            var shot = Capture("icon-pack");
            Func<string, Func<Color, bool>, int> near = (u, f) =>
            {
                var c = Scr(Get(u).Event.Lat, Get(u).Event.Lon); int n = 0;
                for (int y = c.Y - 20; y <= c.Y + 20; y++) for (int x = c.X - 20; x <= c.X + 20; x++)
                    if (x >= 0 && y >= 0 && x < shot.Width && y < shot.Height && f(shot.GetPixel(x, y))) n++;
                return n;
            };
            int orange = near("ip-unit", c => c.R > 230 && c.G > 100 && c.G < 160 && c.B < 40);
            int green = near("ip-flag", c => c.R < 40 && c.G > 220 && c.B < 40);
            shot.Dispose();
            Check("icon packs", "the unit is drawn with the pack's symbol on the map (" + orange + " px)", () => orange > 100);
            Check("icon packs", "the marker is drawn with the pack's icon from its iconset path (" + green + " px)", () => green > 60);

            OpenTile("Settings"); PanelButton("Icon packs:").OnClick(); Pump(200);
            Check("icon packs", "Settings names the installed pack", () => Map.Side.Title == "Icon packs");
            PanelButton("● Draw 2525C symbols").OnClick(); Pump(200);
            Check("icon packs", "switching the pack's symbols off is saved (IconPackSymbols=false) and brings back the built-in symbol",
                () => !Settings.LoadFrom(Cfg.Path).IconPackSymbols && !Symbols.For("a-f-G-U-C-I").FromPack && Settings.LoadFrom(Cfg.Path).IconsetFolder == dir);
            Call(Form, "ClosePanel"); Pump(200); Repaint();
            var off = Capture("icon-pack-off");
            var uc = Scr(Get("ip-unit").Event.Lat, Get("ip-unit").Event.Lon);
            int orangeOff = 0;
            for (int y = uc.Y - 20; y <= uc.Y + 20; y++) for (int x = uc.X - 20; x <= uc.X + 20; x++) { var c = off.GetPixel(x, y); if (c.R > 230 && c.G > 100 && c.G < 160 && c.B < 40) orangeOff++; }
            off.Dispose();
            Check("icon packs", "with it off the unit is drawn with the built-in symbol (" + orangeOff + " orange px)", () => orangeOff < 10);
            OpenTile("Settings"); PanelButton("Icon packs:").OnClick(); Pump(200);
            PanelButton("○ Draw 2525C symbols").OnClick(); Pump(200);
            Check("icon packs", "and back on", () => Settings.LoadFrom(Cfg.Path).IconPackSymbols && Symbols.For("a-f-G-U-C-I").FromPack);
            var f5 = new MainForm(Settings.LoadFrom(Cfg.Path)); f5.Dispose();
            Check("icon packs", "the pack is loaded again at start-up", () => Iconsets.All.Count == 1 && Symbols.For("a-f-G-U-C-I").FromPack);
            // A broken zip and a zip without iconset.xml are skipped, not fatal.
            File.WriteAllBytes(Path.Combine(dir, "broken.zip"), new byte[] { 1, 2, 3 });
            using (var z = System.IO.Compression.ZipFile.Open(Path.Combine(dir, "noxml.zip"), System.IO.Compression.ZipArchiveMode.Create)) z.CreateEntry("a.png");
            Iconsets.Load(dir);
            Check("icon packs", "a broken zip and a zip without iconset.xml are skipped", () => Iconsets.All.Count == 1);
        }
        finally
        {
            Call(Form, "ClosePanel"); Pump(200);
            Cfg.IconsetFolder = ""; Cfg.Save();
            Iconsets.Load(Iconsets.Folder(Cfg));
            Map.FollowSelf = followWas; Map.ShowLabels = labelsWas;
            try { Directory.Delete(dir, true); } catch { }
        }
        Check("icon packs", "with the pack gone the built-in symbols are back", () => Iconsets.All.Count == 0 && !Symbols.For("a-f-G-U-C-I").FromPack);
    }

    /// <summary>MIL-STD-2525C symbols (milsymbol, MIT) for contacts, instead of ATAK's own icons.</summary>
    static void SymbolChecks()
    {
        Check("symbols", "2525C symbol set is embedded (friend, hostile, neutral, unknown)", () => Symbols.Count >= 3600);
        Check("symbols", "CoT type maps to the 2525C SIDC (a-f-G-U-C-I -> infantry)", () => Symbols.Key("a-f-G-U-C-I") == "f|S-G-UCI---" && Symbols.Key("a-h-A-M-F-Q") == "h|S-A-MFQ---");
        Check("symbols", "suspect/joker/faker draw hostile, assumed friend draws friend, pending draws unknown",
            () => Symbols.Key("a-s-G")[0] == 'h' && Symbols.Key("a-j-G")[0] == 'h' && Symbols.Key("a-a-G")[0] == 'f' && Symbols.Key("a-p-G")[0] == 'u');
        var armaTypes = new[] { "a-f-G-U-C-I", "a-f-G-U-C", "a-f-A-M-H-Q", "a-f-A-M-F-Q", "a-f-G-E-V-U", "a-f-A-M-H", "a-f-A-M-F", "a-f-G-E-W-H", "a-f-G-E-W", "a-f-G-E-V-A-T", "a-f-G-E-V-A-A", "a-f-G-E-V-A", "a-f-G-E-V", "a-h-G-U-C-A-T", "a-f-A-C" };
        var missing = armaTypes.Where(t => Symbols.ResolvedKey(t) != Symbols.Key(t)).ToList();
        Check("symbols", "every type ArmaTAK sends has its exact symbol" + (missing.Count > 0 ? " (missing: " + string.Join(", ", missing) + ")" : ""), () => missing.Count == 0);
        Check("symbols", "every affiliation of every ArmaTAK type has a symbol", () => armaTypes.All(t => "fhnu".All(a => Symbols.For("a-" + a + t.Substring(3)) != null)));
        Check("symbols", "an unknown function falls back to its parent symbol", () => (Symbols.ResolvedKey("a-f-G-U-C-I-Z-Z") ?? "").StartsWith("f|S-G-UCI") && Symbols.ResolvedKey("a-f-G-X-X-X") == "f|S-G-------" && Symbols.For("a-f-G-X-X-X") != null);
        // Draw one friendly infantry and one hostile tank and look for their fills (light blue / red).
        Send(Cfg.TeamPort, Ev("SYM-F", "a-f-G-U-C-I", 39.86, 25.20, "SymF"));
        Send(Cfg.TeamPort, Ev("SYM-H", "a-h-G-E-V-A-T", 39.86, 25.21, "SymH"));
        WaitFor(() => Get("SYM-F") != null && Get("SYM-H") != null);
        Map.CenterOn(39.86, 25.205); Map.View.Zoom = 15; Pump(200); Repaint();
        var shot = Capture("symbols");
        // Right of centre on the middle line: inside the frame, clear of the infantry cross and the tank icon's lines.
        Color At(string uid) { var e = Get(uid).Event; var q = Map.View.ToScreen(e.Lat, e.Lon); return shot.GetPixel((int)q.X + 10, (int)q.Y + 1); }
        var cf = At("SYM-F"); var ch = At("SYM-H");
        Check("symbols", $"friendly infantry is drawn with the 2525 friend fill (got {cf.R},{cf.G},{cf.B})", () => cf.B > 200 && cf.G > 180 && cf.R < 170);
        Check("symbols", $"hostile tank is drawn with the 2525 hostile fill (got {ch.R},{ch.G},{ch.B})", () => ch.R > 200 && ch.G < 160 && ch.B < 160);
        shot.Dispose();
    }

    static bool IsBannerBlue(Color c) => c.B > c.R + 30 && c.B > 60;

    static void GuideShots()
    {
        // The guide shows the app as on the desktop: input from the real cursor, so no drawn pointer.
        MapView.GameHasFocus = () => false; MapView.RealCursor = () => Map.PointToScreen(_lastInput); Map.HidePointer();
        Directory.CreateDirectory(Path.Combine(Out, "guide"));
        Call(Form, "ClosePanel"); Pump(100);
        Call(Form, "ClearLayers");
        Call(Form, "TryLoadElevation", Path.Combine(Repo, "tests", "data", "demo_dem.asc"), true);
        var cs = new[] { Cfg.SelfPort, Cfg.TeamPort };
        Send(cs[0], Ev("SELF-1", "a-f-G-U-C", 39.8533, 25.2085, "Me", "<track course=\"90\" speed=\"1.2\"/>"));
        Send(cs[1], Ev("T-A11", "a-f-G-U-C-I", 39.8552, 25.2063, "Alpha 1-1", "<__group name=\"Cyan\" role=\"Team Member\"/><track course=\"45\" speed=\"3\"/>").Replace("<contact callsign=\"Alpha 1-1\"/>", "<contact callsign=\"Alpha 1-1\" endpoint=\"127.0.0.1:17013:udp\"/>"));
        Send(cs[1], Ev("T-A12", "a-f-G-U-C-I", 39.8545, 25.2049, "Alpha 1-2"));
        Send(cs[1], Ev("T-B1", "a-f-G-E-V-A", 39.8512, 25.2042, "Bravo 1 (AMV-7)"));
        Send(cs[1], Ev("T-ENEMY", "a-h-G", 39.8572, 25.2142, "Enemy MG"));
        Send(cs[1], Ev("M-OBJ", "b-m-p-s-m", 39.8541, 25.2118, "OBJ Iron"));
        Send(cs[1], Ev("D-ELL", "u-d-c-e", 39.8566, 25.2126, "Smoke", "<shape><ellipse major=\"260\" minor=\"140\" angle=\"30\"/></shape><strokeColor value=\"-65536\"/>"));
        Send(cs[1], Ev("D-LINE", "u-d-f", 39.85, 25.2, "Phase line", "<link point=\"39.8488,25.1990\"/><link point=\"39.8515,25.2070\"/><link point=\"39.8530,25.2170\"/>"));
        Pump(600);
        Map.CenterOn(39.8535, 25.2085); Map.View.Zoom = 15.6; Map.FollowSelf = false; Map.ShowLabels = true;
        Shot("main");
        OpenMenu(); Shot("menu");
        Tap(PanelButton("Edit top bar").Rect); Shot("edit"); Tap(PanelButton("Done").Rect);
        OpenTile("Maps"); Shot("maps");
        // v0.9.27: the import choice as it looks while linked to a TAK Server with two Data Sync missions.
        Form.GetType().GetField("_publishTargetsForGuide", BindingFlags.NonPublic | BindingFlags.Instance).SetValue(Form, new List<string> { "ArmaTAK BLUFOR", "Op Granite plan" });
        Call(Form, "AskImport", (IEnumerable<string>)new[] { Path.Combine(Repo, "tests", "data", "test_package.zip") });
        Shot("import-choice");
        Check("packages", "linked: one 'Open and publish to' button per mission, the side's first", () => Map.Side.Items.OfType<ButtonItem>().Where(x => x.Text.StartsWith("Open and publish to ")).Select(x => x.Text).SequenceEqual(new[] { "Open and publish to ArmaTAK BLUFOR", "Open and publish to Op Granite plan" }));
        Tap(PanelButton("Open locally").Rect); Pump(300);
        Map.CenterOn(39.8535, 25.2085); Map.View.Zoom = 15.6; Shot("packages");
        Check("packages", "linked: each package on the page can be published later", () => PanelButton("Publish to ArmaTAK BLUFOR") != null);
        Form.GetType().GetField("_publishTargetsForGuide", BindingFlags.NonPublic | BindingFlags.Instance).SetValue(Form, null);
        OpenTile("Contacts"); Shot("contacts");
        Call(Form, "ClosePanel"); Pump(100); Map.Select("T-A11"); Shot("details");
        Send(cs[1], "<?xml version=\"1.0\"?><event version=\"2.0\" uid=\"GeoChat.T-A11.T-A11.g1\" type=\"b-t-f\" time=\"2026-12-06T06:00:00.000Z\" start=\"2026-12-06T06:00:00.000Z\" stale=\"2026-12-07T06:00:00.000Z\" how=\"h-g-i-g-o\"><point lat=\"39.85\" lon=\"25.2\" hae=\"0\" ce=\"1\" le=\"1\"/><detail><__chat messageId=\"g1\" chatroom=\"Alpha 1-1\" id=\"T-A11\" senderCallsign=\"Alpha 1-1\"><chatgrp uid0=\"T-A11\" uid1=\"T-A11\" id=\"T-A11\"/></__chat><remarks>Set at the treeline, ready to move</remarks></detail></event>");
        Call(Form, "ClosePanel"); Pump(600); Shot("chat-notice"); Map.Toast = null;
        OpenTile("Chat"); Shot("chat");
        Tap(PanelButton("Alpha 1-1").Rect); Pump(200);
        Tap(Map.Side.Items.OfType<FieldItem>().First().Rect); Type("Roger, moving up\r"); Pump(200);
        Shot("conversation");
        Call(Form, "ClosePanel"); Pump(100);
        TapButton("tool:marker"); Shot("place");
        var p = Map.View.ToScreen(39.8524, 25.2101); Tap(new Point((int)p.X, (int)p.Y)); Shot("marker");
        OpenTile("Network"); Shot("network");
        OpenTile("Settings"); Shot("settings");
    }

    // ---------- the checks ----------

    // ---------- performance at large window sizes (Rob, 0.9.5: "the larger the window, the slower TABTAK runs") ----------

    static void PaintInto(MapView m, Bitmap bmp) => Bench.PaintInto(m, bmp);

    /// <summary>Mean channel difference and share of clearly different pixels between two same-size images.</summary>
    static (double mean, double share) Diff(Bitmap a, Bitmap b, Rectangle r)
    {
        long sum = 0, n = 0, big = 0;
        for (int y = r.Top; y < r.Bottom; y += 3)
            for (int x = r.Left; x < r.Right; x += 3)
            {
                var p = a.GetPixel(x, y); var q = b.GetPixel(x, y);
                int d = Math.Abs(p.R - q.R) + Math.Abs(p.G - q.G) + Math.Abs(p.B - q.B);
                sum += d; n++; if (d > 120) big++;
            }
        return (n == 0 ? 0 : sum / 3.0 / n, n == 0 ? 0 : (double)big / n);
    }

    static void PerformanceChecks()
    {
        var mb = new MbTilesLayer(Path.Combine(Repo, "tests", "data", "plain.mbtiles"));
        var relief = new ReliefLayer(Path.Combine(Repo, "tests", "data", "demo_dem.asc"));
        var m = new MapView { Store = Store, Size = new Size(1024, 640), ShowWorld = true, ShowImageryOutline = true };
        m.Layers.Add(mb); m.Layers.Add(relief);
        m.View.CenterLat = 39.8533; m.View.CenterLon = 25.21; m.View.Zoom = 13.4;
        // Timing: the basemap alone (no contacts), the part that grows with the window.
        m.Store = null;
        var rows = Bench.Run(m, new[] { new Size(1024, 640), new Size(1920, 1080), new Size(3840, 2160) });
        m.Store = Store;
        double old4k = rows[2].Direct, new4k = rows[2].Cached, oldSmall = rows[0].Direct, newSmall = rows[0].Cached;
        Record(true, "performance", "frame times, map without contacts (Mono here; Windows GDI+ is slower at scaling tiles, so the gain there is bigger): " + Bench.Format(rows).Replace(Environment.NewLine, "; "));
        Check("performance", $"a 4K window following you paints at least 2x faster than before ({old4k:0} -> {new4k:0} ms)", () => new4k * 2 <= old4k);
        Check("performance", $"going from 1024x640 to 4K adds less than half the time it used to ({oldSmall:0}->{old4k:0} ms before, {newSmall:0}->{new4k:0} ms now)", () => (new4k - newSmall) * 2 <= (old4k - oldSmall));

        // The cached basemap must look exactly like drawing it directly, and be drawn again whenever it changes.
        m.Size = new Size(1100, 700); m.View.CenterLon = 25.21; m.View.Zoom = 13.4;
        using (var a = new Bitmap(1100, 700)) using (var b = new Bitmap(1100, 700))
        {
            var mapArea = new Rectangle(0, 60, 1100, 560);
            m.CacheBase = true; PaintInto(m, a);
            m.CacheBase = false; PaintInto(m, b);
            var d0 = Diff(a, b, mapArea);
            a.Save(Path.Combine(Out, "perf-cached.png"), ImageFormat.Png); b.Save(Path.Combine(Out, "perf-direct.png"), ImageFormat.Png);
            Check("performance", $"the cached basemap looks the same as drawing it directly (mean diff {d0.mean:0.0}, {d0.share:P1} pixels differ)", () => d0.mean < 1.5 && d0.share < (Environment.OSVersion.Platform == PlatformID.Win32NT ? 0.01 : 0.005));   // Windows GDI+ lands some edges a pixel apart
            m.CacheBase = true;
            int r0 = m.BaseRenders;
            for (int i = 0; i < 8; i++) { m.View.CenterLon += 7 * m.View.MetersPerPixel / 85000.0; m.View.CenterLat += 3 * m.View.MetersPerPixel / 111320.0; PaintInto(m, a); }
            Check("performance", $"following yourself a few pixels at a time reuses the basemap ({m.BaseRenders - r0} redraws in 8 frames)", () => m.BaseRenders == r0);
            m.CacheBase = false; PaintInto(m, b); m.CacheBase = true;
            var d1 = Diff(a, b, mapArea);
            Check("performance", $"after moving, the shifted basemap still lines up (mean diff {d1.mean:0.0}, {d1.share:P1} pixels differ)", () => d1.mean < 4 && d1.share < 0.03);
            int r1 = m.BaseRenders;
            m.View.CenterLon += 400 * m.View.MetersPerPixel / 85000.0; PaintInto(m, a);
            Check("performance", "moving past the margin draws it again", () => m.BaseRenders == r1 + 1);
            m.View.Zoom += 0.25; PaintInto(m, a);
            Check("performance", "zooming draws it again", () => m.BaseRenders == r1 + 2);
            System.Threading.Interlocked.Increment(ref MapView.TileGeneration); PaintInto(m, a);
            Check("performance", "a newly arrived online tile draws it again", () => m.BaseRenders == r1 + 3);
            relief.Visible = false; PaintInto(m, a);
            Check("performance", "hiding a layer draws it again", () => m.BaseRenders == r1 + 4);
            m.ShowWorld = false; PaintInto(m, a);
            Check("performance", "turning the world map off draws it again", () => m.BaseRenders == r1 + 5);
            m.Layers.Remove(relief); PaintInto(m, a);
            Check("performance", "removing a layer draws it again", () => m.BaseRenders == r1 + 6);
            PaintInto(m, a); PaintInto(m, a);
            Check("performance", "repainting an unchanged view does not draw it again", () => m.BaseRenders == r1 + 6);
            m.Size = new Size(1600, 900); using (var c = new Bitmap(1600, 900)) PaintInto(m, c);
            Check("performance", "a bigger window draws it again at the new size", () => m.BaseRenders == r1 + 7);
        }
        m.Dispose(); mb.Dispose(); relief.Dispose();
    }

    static void Run()
    {
        // TABTAK_GATE_ONLY=performance runs just the performance checks (quick tuning loop).
        if (Environment.GetEnvironmentVariable("TABTAK_GATE_ONLY") == "performance") { PerformanceChecks(); return; }
        // Settings come from a portable settings.ini beside the EXE (the gate script writes it).
        Cfg = Settings.Load();
        Cfg.SelfPort = SelfPort; Cfg.TeamPort = TeamPort; Cfg.Imagery = ""; Cfg.Elevation = "";
        Check("updates", "the update check is on by default and reads TABTAK-Public's latest.json", () => new Settings().UpdateCheck && new Settings().UpdateUrl == UpdateCheck.DefaultUrl);
        Cfg.UpdateCheck = false;   // no network during the run; the update section points it at a stand-in
        Check("chat", "chat is on by default", () => new Settings().Chat);
        Cfg.ChatHost = "127.0.0.1"; Cfg.ChatPort = ArmaTakChatPort; Cfg.Chat = true;
        StartArmaTakStub();
        Cfg.Lat = 39.853; Cfg.Lon = 25.208; Cfg.Zoom = 14;
        Form = new MainForm(Cfg) { StartPosition = FormStartPosition.Manual, Location = new Point(0, 0) };
        Form.Show();
        Form.ClientSize = new Size(1200, 760);
        Pump(800);
        Map = (MapView)Field(Form, "_map");
        Store = (TrackStore)Field(Form, "_store");

        Check("self lock", "TABTAK opens locked to self (locate button on) before any position arrives", () => Map.FollowSelf);
        // v0.9.20 (Rob): with no Arma feed, TABTAK goes on the TAK Server by itself with the built-in BLUFOR account.
        {
            var link0 = (TakServerLink)Field(Form, "_tak");
            Check("takserver", "at start, with no Arma feed, TABTAK uses the built-in BLUFOR account (armatak-blufor on tak.clearedhot.ca)",
                () => WaitFor(() => link0.Profile != null && link0.Profile.BuiltIn && link0.Profile.Username == "armatak-blufor" && link0.Profile.Host == "tak.clearedhot.ca" && link0.Profile.RoleLabel == "BLUFOR"));
            Check("takserver", "the built-in account needs no password (certificate built into the EXE)", () => link0.Profile != null && link0.Profile.Password == "" && link0.Profile.Cert != null && link0.Profile.Cert.HasPrivateKey && link0.Profile.Ca != null);
        }

        // --- Tablet hosting rule: v0.4's panel was built from Windows child controls and came out blank in
        // Rabbit Field Tablet while the map (one custom-drawn control) showed. Everything must be drawn by the map.
        Check("tablet", "window holds exactly one control, the map", () => Form.Controls.Count == 1 && Form.Controls[0] == Map);
        Check("tablet", "the map has no child windows", () => Map.Controls.Count == 0);

        // --- Layout: the map fills the window at every size, with the panel open or shut.
        foreach (var sz in new[] { new Size(1200, 760), new Size(800, 560), new Size(1600, 900), new Size(1200, 760) })
        {
            Form.ClientSize = sz; Pump(250);
            Check("layout", $"map fills a {sz.Width}x{sz.Height} window", () => Map.Bounds == Form.ClientRectangle);
        }
        var shot = Capture("main-empty");
        Check("layout", "nothing undrawn on the empty map", () => Fraction(shot, new Rectangle(0, 0, shot.Width, shot.Height), c => Same(c, Color.Magenta)) < 0.001);

        // --- Network: CoT and NMEA over UDP on both ports.
        Check("network", $"listening on {SelfPort} and {TeamPort} without errors", () => Map.Warning == null);
        Send(SelfPort, Ev("SELF-1", "a-f-G-U-C", 39.853, 25.208, "Me"));
        Check("network", "own position (CoT on the GNSS port) becomes self", () => WaitFor(() => Store.Self != null && Store.Self.Event.Uid == "SELF-1"));
        Send(SelfPort, "$GPRMC,040000.00,A,3951.2000,N,02512.6000,E,2.0,90.0,061226,,,A*00\r\n$GPGGA,040000.00,3951.2000,N,02512.6000,E,1,12,1.0,85.0,M,0.0,M,,*00\r\n");
        Check("network", "own position from NMEA (WinTAK EUD type)", () => WaitFor(() => Store.Self != null && Math.Abs(Store.Self.Event.Lat - 39.8533) < 0.001));
        Repaint();
        bool centred = WaitFor(() => { Repaint(); return Map.FollowSelf && Math.Abs(Map.View.CenterLat - Store.Self.Event.Lat) < 1e-6 && Math.Abs(Map.View.CenterLon - Store.Self.Event.Lon) < 1e-6; });
        Check("self lock", $"the map centres on the first own position and keeps following it (opened at 39.853 25.208; centre {Map.View.CenterLat:0.00000} {Map.View.CenterLon:0.00000}, self {Store.Self.Event.Lat:0.00000} {Store.Self.Event.Lon:0.00000})",
            () => centred && Math.Abs(Map.View.CenterLon - 25.208) > 0.001);
        var drag0 = new Point(Map.Width / 3, Map.Height / 2);
        typeof(Control).GetMethod("OnMouseDown", BindingFlags.NonPublic | BindingFlags.Instance).Invoke(Map, new object[] { new MouseEventArgs(MouseButtons.Left, 1, drag0.X, drag0.Y, 0) });
        typeof(Control).GetMethod("OnMouseMove", BindingFlags.NonPublic | BindingFlags.Instance).Invoke(Map, new object[] { new MouseEventArgs(MouseButtons.Left, 0, drag0.X + 60, drag0.Y, 0) });
        typeof(Control).GetMethod("OnMouseUp", BindingFlags.NonPublic | BindingFlags.Instance).Invoke(Map, new object[] { new MouseEventArgs(MouseButtons.Left, 1, drag0.X + 60, drag0.Y, 0) });
        Pump(100); Repaint();
        Check("self lock", "dragging the map unlocks it", () => !Map.FollowSelf);
        TapButton("self");
        Check("self lock", "the locate button locks it again", () => Map.FollowSelf && Math.Abs(Map.View.CenterLat - Store.Self.Event.Lat) < 1e-6);
        var cfg2 = Path.Combine(Out, "self-lock.ini"); File.WriteAllText(cfg2, "Lat=10\nLon=10\n");
        using (var f2 = new MainForm(Settings.LoadFrom(cfg2)))
            Check("self lock", "every start is locked to self, whatever the saved view", () => ((MapView)Field(f2, "_map")).FollowSelf);
        Map.FollowSelf = false; // the rest of the run starts unlocked, as before
        Send(TeamPort, Ev("T-A11", "a-f-G-U-C-I", 39.855, 25.206, "Alpha 1-1", "<__group name=\"Cyan\" role=\"Team Member\"/><track course=\"45\" speed=\"3\"/>").Replace("<contact callsign=\"Alpha 1-1\"/>", "<contact callsign=\"Alpha 1-1\" endpoint=\"127.0.0.1:17013:udp\"/>"));
        Send(TeamPort, Ev("T-ENEMY", "a-h-G", 39.857, 25.214, "Enemy MG"));
        Send(TeamPort, Ev("M-OBJ", "b-m-p-s-m", 39.851, 25.212, "OBJ Iron"));
        Send(TeamPort, Ev("D-ELL", "u-d-c-e", 39.856, 25.21, "Smoke", "<shape><ellipse major=\"300\" minor=\"150\" angle=\"30\"/></shape>"));
        Send(TeamPort, Ev("D-RECT", "u-d-r", 39.85, 25.2, "Box", "<link point=\"39.849,25.199\"/><link point=\"39.849,25.203\"/><link point=\"39.852,25.203\"/><link point=\"39.852,25.199\"/>"));
        Send(TeamPort, Ev("D-LINE", "u-d-f", 39.85, 25.2, "Phase line", "<link point=\"39.848,25.196\"/><link point=\"39.851,25.204\"/><link point=\"39.853,25.215\"/>"));
        Send(TeamPort, Ev("R-1", "b-m-r", 39.85, 25.2, "Route Blue", "<link uid=\"wp1\" point=\"39.847,25.205\"/><link uid=\"wp2\" point=\"39.85,25.21\"/>"));
        Send(TeamPort, Ev("M-DEL", "b-m-p-s-m", 39.852, 25.213, "Delete me"));
        Check("network", "team, hostile, marker, ellipse, rectangle, freehand and route all received",
            () => WaitFor(() => new[] { "T-A11", "T-ENEMY", "M-OBJ", "D-ELL", "D-RECT", "D-LINE", "R-1", "M-DEL" }.All(u => Get(u) != null)));
        Check("network", "ellipse keeps its size, rectangle and line keep their points",
            () => Get("D-ELL").Event.EllipseMajor > 0 && Get("D-RECT").Event.Points.Count == 4 && Get("D-LINE").Event.Points.Count == 3);
        Send(TeamPort, Ev("DEL-1", "t-x-d-d", 0, 0, "", "<link uid=\"M-DEL\" relation=\"none\" type=\"b-m-p-s-m\"/>"));
        Check("network", "delete (t-x-d-d) removes the marker", () => WaitFor(() => Get("M-DEL") == null));
        // Crowd three labels onto own position: they must be moved or hidden, never drawn on top of each other.
        Send(TeamPort, Ev("T-NEAR1", "a-f-G", 39.8533, 25.2101, "Near one"));
        Send(TeamPort, Ev("T-NEAR2", "b-m-p-s-m", 39.85335, 25.21005, "Map marker"));
        WaitFor(() => Get("T-NEAR2") != null);
        Map.CenterOn(39.8533, 25.21); Map.View.Zoom = 15; Map.ShowLabels = true;
        Pump(300); Capture("main-contacts");
        var boxes = Map.LabelBoxes.ToList();
        Check("labels", $"{boxes.Count} labels drawn and none overlap", () => boxes.Count >= 3 &&
            !boxes.Where((r, i) => boxes.Skip(i + 1).Any(q => q.IntersectsWith(r))).Any());

        // --- Top bar and left controls.
        var b = Buttons();
        Check("top bar", "menu, zoom, locate and north buttons drawn", () => new[] { "menu", "in", "out", "self", "north" }.All(b.ContainsKey));
        Check("top bar", "pinned tools drawn: " + Cfg.Toolbar, () => Cfg.Toolbar.Split(',').All(id => b.ContainsKey("tool:" + id)));
        double z0 = Map.View.Zoom; TapButton("in");
        Check("controls", "zoom + zooms in one level", () => Math.Abs(Map.View.Zoom - (z0 + 1)) < 0.01);
        TapButton("out");
        Check("controls", "zoom - zooms out one level", () => Math.Abs(Map.View.Zoom - z0) < 0.01);
        Map.CenterOn(39.0, 25.0); TapButton("self");
        Check("controls", "locate centres on own position and follows", () => Map.FollowSelf && Math.Abs(Map.View.CenterLat - Store.Self.Event.Lat) < 0.001);
        TapButton("self");
        Check("controls", "locate tapped again stops following", () => !Map.FollowSelf);
        if (Map.ShowPanPad)
        {
            double lon0 = Map.View.CenterLon; TapButton("right");
            Check("controls", "pan pad moves the map", () => Map.View.CenterLon > lon0);
        }
        bool lab = Map.ShowLabels; TapButton("tool:labels");
        Check("top bar", "Labels icon toggles labels", () => Map.ShowLabels != lab);
        TapButton("tool:labels");
        bool tr = Map.ShowTrails; TapButton("tool:trails");
        Check("top bar", "Trails icon toggles trails", () => Map.ShowTrails != tr);
        TapButton("tool:trails");
        TapButton("tool:contacts"); Pump(200);
        Check("top bar", "Contacts icon opens Contacts", () => Page == "contacts" && Map.Side.Open);
        TapButton("tool:contacts"); Pump(200);
        Check("top bar", "Contacts icon again closes the panel", () => Page == null && !Map.Side.Open);
        TapButton("menu"); Pump(200);
        Check("menu", "≡ opens the tool menu", () => Page == "menu");
        CheckPageRender("menu");

        // --- Every tile in the menu.
        var tiles = Map.Side.Items.OfType<TilesItem>().First().Tiles.Select(t => t.Name).ToList();
        Check("menu", "menu lists all 25 tools", () => tiles.Count == 25);
        var pages = new Dictionary<string, string> { { "Maps", "basemap" }, { "Contacts", "contacts" }, { "Data packages", "packages" }, { "Network", "network" }, { "TAK Server", "takserver" }, { "Settings", "settings" }, { "Report a bug", "bugreport" } };
        foreach (var kv in pages)
        {
            OpenTile(kv.Key);
            Check("menu", $"{kv.Key} tile opens its page", () => Page == kv.Value);
            CheckPageRender(kv.Value);
            Tap(new RectangleF(Map.Width - Map.SideWidth, 0, 44, 44)); Pump(200); // ◀ back
            Check("panel", $"◀ on {kv.Key} goes back to the menu", () => Page == "menu");
        }
        OpenMenu(); lab = Map.ShowLabels; Tap(TileNamed("Labels").Rect);
        Check("menu", "Labels tile toggles labels", () => Map.ShowLabels != lab);
        Tap(TileNamed("Labels").Rect);
        bool pad = Map.ShowPanPad; Tap(TileNamed("Pan buttons").Rect);
        Check("menu", "Pan buttons tile toggles the pan pad", () => Map.ShowPanPad != pad && Buttons().ContainsKey("right") == Map.ShowPanPad);
        Tap(TileNamed("Pan buttons").Rect);
        Map.View.Zoom = 5; Map.FollowSelf = true; Tap(TileNamed("Show all").Rect);
        Check("menu", "Show all fits every contact and stops following", () => Map.View.Zoom > 10 && !Map.FollowSelf);
        Tap(TileNamed("Field Tablet").Rect);
        TabletEntryChecks();
        Tap(new RectangleF(Map.Width - 44, 0, 44, 44)); Pump(200); // ✕
        Check("panel", "✕ closes the panel and the map fills the window again", () => Page == null && Map.SideWidth == 0 && Map.Bounds == Form.ClientRectangle);

        // --- Edit top bar.
        OpenMenu(); Tap(PanelButton("Edit top bar").Rect); Pump(200);
        Check("edit bar", "Edit top bar switches the menu to pin mode", () => Map.Side.Title.StartsWith("Choose"));
        CheckPageRender("edit-top-bar");
        Tap(TileNamed("Elevation").Rect); Pump(200);
        Check("edit bar", "tapping a tile pins it", () => Cfg.Toolbar.Split(',').Contains("elevation") && Buttons().ContainsKey("tool:elevation"));
        Tap(TileNamed("Elevation").Rect); Pump(200);
        Check("edit bar", "tapping it again unpins it", () => !Cfg.Toolbar.Split(',').Contains("elevation") && !Buttons().ContainsKey("tool:elevation"));
        Tap(PanelButton("Done").Rect); Pump(200);
        Check("edit bar", "Done returns to the normal menu", () => Map.Side.Title == "Tools");

        // --- Contacts and details.
        OpenTile("Contacts");
        var table = Map.Side.Items.OfType<TableItem>().First();
        // Rob (v0.9.2): only other endpoints you can message; AI (no chat endpoint), hostiles, markers and yourself are not listed.
        Send(TeamPort, Ev("T-AI", "a-f-G-U-C-I", 39.8555, 25.2065, "Rifleman (AI)"));
        Send(TeamPort, Ev("T-WINTAK", "a-f-G-U-C", 39.8545, 25.2060, "Bravo 2", "").Replace("<contact callsign=\"Bravo 2\"/>", "<contact callsign=\"Bravo 2\" endpoint=\"10.0.0.7:4242:tcp\"/><takv platform=\"WinTAK-CIV\"/>"));
        Send(TeamPort, Ev("T-HOSTEP", "a-h-G", 39.858, 25.215, "Hostile EUD", "").Replace("<contact callsign=\"Hostile EUD\"/>", "<contact callsign=\"Hostile EUD\" endpoint=\"10.0.0.9:4242:tcp\"/>"));
        WaitFor(() => Get("T-AI") != null && Get("T-WINTAK") != null && Get("T-HOSTEP") != null); Pump(300);
        var listed = table.Rows.Select(r => r.Cells[0]).ToList();
        Check("contacts", "the list shows only the other devices you can message (" + string.Join(", ", listed) + ")",
            () => listed.SequenceEqual(new[] { "Alpha 1-1", "Bravo 2" }));
        Store.Remove("T-AI"); Store.Remove("T-WINTAK"); Store.Remove("T-HOSTEP");
        Repaint();
        int ri = table.Rows.FindIndex(r => r.Cells[0] == "Alpha 1-1");
        Tap(new RectangleF(table.Rect.X, table.Rect.Y + (ri + 1) * (table.Rect.Height / (table.Rows.Count + 1)), table.Rect.Width, table.Rect.Height / (table.Rows.Count + 1))); Pump(300);
        Check("details", "tapping a row opens its details", () => Page == "details" && Map.SelectedUid == "T-A11");
        CheckPageRender("details");
        Check("details", "details show MGRS and range from me", () => Map.Side.Items.OfType<TextItem>().First().Text.Contains("From me"));
        Map.CenterOn(39.0, 25.0); Tap(PanelButton("Centre on map").Rect);
        Check("details", "Centre on map pans to it", () => Math.Abs(Map.View.CenterLat - 39.855) < 0.001);
        // Heights: CoT hae (above the ellipsoid) is shown as feet above mean sea level (EGM96, as ArmaTAK adds it).
        Check("heights", "geoid table loaded (Altis 40.4 m above the ellipsoid in ArmaTAK's EGM96)", () => Geoid.Available && Math.Abs(Geoid.Undulation(39.85, 25.2) - 40.38) < 1.0);
        var a11 = Get("T-A11").Event;
        string altLine = Units.FtMsl(Geoid.MslFromHae(a11.Hae, a11.Lat, a11.Lon));
        Check("heights", $"details show altitude in ft MSL ({altLine})", () => Map.DetailLines(Get("T-A11"), null).Contains("Altitude " + altLine) && altLine.EndsWith(" ft MSL"));
        Check("heights", "no heights in metres or HAE anywhere on the details page", () => Map.Side.Items.OfType<TextItem>().All(x => !x.Text.Contains(" m MSL") && !x.Text.Contains("HAE")));
        Call(Form, "ClosePanel"); Pump(100);
        var p = Map.View.ToScreen(39.857, 25.214); Tap(new Point((int)p.X, (int)p.Y)); Pump(300);
        Check("details", "tapping a contact on the map opens its details", () => Page == "details" && Map.SelectedUid == "T-ENEMY");
        Call(Form, "ClosePanel"); Pump(100);


        // --- Markers dropped on this map go to ArmaTAK, which draws them on the Arma map.
        Call(Form, "ClosePanel"); Pump(100);
        Map.CenterOn(39.853, 25.208); Map.View.Zoom = 15; Repaint();
        Check("markers", "Drop marker icon is on the top bar", () => Buttons().ContainsKey("tool:marker"));
        TapButton("tool:marker");
        Check("markers", "Drop marker asks for a tap on the map", () => Map.PlaceAt != null);
        Capture("marker-place-mode");
        var spot = Map.View.ToScreen(39.852, 25.2065);
        lock (Sent) Sent.Clear();
        Tap(new Point((int)spot.X, (int)spot.Y)); Pump(300);
        string mk = LastSent("b-m-p-s-m"); Keep("marker", mk);
        Check("markers", "tapping the map sends a spot marker to ArmaTAK's port", () => mk != null);
        Check("markers", "marker is where it was tapped", () =>
            Math.Abs(double.Parse(Attr(mk, "point", "lat"), System.Globalization.CultureInfo.InvariantCulture) - 39.852) < 0.0005 &&
            Math.Abs(double.Parse(Attr(mk, "point", "lon"), System.Globalization.CultureInfo.InvariantCulture) - 25.2065) < 0.0005);
        Check("markers", "marker is named and has no device/chat parts ArmaTAK would reject", () =>
            Attr(mk, "contact", "callsign") == "Marker 1" && !mk.Contains("<takv") && !mk.Contains("<__chat") && !mk.Contains("ARMATAK."));
        Check("markers", "marker opens its details with edit controls", () => Page == "details" && Map.Side.Items.OfType<ButtonItem>().Any(x => x.Text == "Rename"));
        CheckPageRender("marker-details");
        TopButtonsCheck("markers");
        string mkUid = Attr(mk, "event", "uid");
        var nameField = Map.Side.Items.OfType<FieldItem>().First();
        Tap(nameField.Rect); for (int i = 0; i < 12; i++) Type("\b"); Type("OBJ Gold\r"); Pump(300);
        string renamed = LastSent("b-m-p-s-m"); Keep("marker-renamed", renamed);
        Check("markers", "Rename re-sends it with the new name (same uid, so Arma updates it)", () => Attr(renamed, "contact", "callsign") == "OBJ Gold" && Attr(renamed, "event", "uid") == mkUid);
        Tap(PanelButton("Blue").Rect); Pump(200);
        string blue = LastSent("b-m-p-s-m");
        Check("markers", "Colour Blue re-sends it blue", () => Attr(blue, "strokeColor", "value") == unchecked((int)0xFF0060FF).ToString());
        Tap(PanelButton("Enemy").Rect); Pump(200);
        string enemy = LastSent("a-h-G"); Keep("marker-enemy", enemy);
        Check("markers", "Type Enemy re-sends it as a hostile (a-h-G)", () => enemy != null && Attr(enemy, "event", "uid") == mkUid);
        // v0.9.12: Arma unit and Arma marker types.
        Tap(PanelButton("Infantry").Rect); Pump(200);
        string inf = LastSent("a-h-G-U-C-I"); Keep("marker-arma-unit", inf);
        Check("markers", "Arma unit Infantry re-sends it as hostile infantry (a-h-G-U-C-I)", () => inf != null && Attr(inf, "event", "uid") == mkUid);
        Tap(PanelButton("Friendly").Rect); Pump(200);
        Check("markers", "Friendly keeps the unit type (a-f-G-U-C-I)", () => LastSent("a-f-G-U-C-I") != null);
        Tap(PanelButton("Objective").Rect); Pump(200);
        string obj = null;
        WaitFor(() => { lock (Sent) obj = Sent.LastOrDefault(x => x.Contains("marker=\"mil_objective\"")); return obj != null; }, 2000);
        Keep("marker-arma-icon", obj);
        Check("markers", "Arma marker Objective re-sends it as a spot with the ArmaTAK Markers icon and the Arma class",
            () => obj != null && Attr(obj, "event", "type") == "b-m-p-s-m" && Attr(obj, "usericon", "iconsetpath") == ArmaIcons.IconsetUid + "/Draw/mil_objective.png");
        Check("markers", "the tablet draws its own marker with the Arma icon", () => ArmaIcons.For(Get(mkUid).Event) != null);
        Capture("marker-arma-icon");
        Check("markers", "the marker is kept on this map and saved for next time", () => Get(mkUid) != null && File.ReadAllText(Path.Combine(Settings.UserDir, "mymarkers.cot")).Contains(mkUid));
        OpenMenu(); Tap(TileNamed("Clear contacts").Rect); Pump(200);
        Check("markers", "Clear contacts keeps your own markers", () => Get(mkUid) != null);
        Call(Form, "ClosePanel"); Pump(100); Repaint();
        var ms = Map.View.ToScreen(Get(mkUid).Event.Lat, Get(mkUid).Event.Lon); Tap(new Point((int)ms.X, (int)ms.Y)); Pump(300);
        Tap(PanelButton("Delete from both maps").Rect); Pump(300);
        string del = LastSent("t-x-d-d"); Keep("marker-delete", del);
        Check("markers", "Delete sends a delete (t-x-d-d) for that uid and removes it here", () => del != null && Attr(del, "link", "uid") == mkUid && Get(mkUid) == null);
        ShapeChecks();
        SpiChecks();
        MarkStaleChecks();
        LayerFilterChecks();
        NineLineChecks();
        EmergencyChecks();
        MedevacChecks();
        VideoChecks();
        RadioChecks();
        TakServerPageChecks();

        // --- Chat: GeoChat in and out.
        Send(TeamPort, "<?xml version=\"1.0\"?><event version=\"2.0\" uid=\"GeoChat.T-A11.T-A11.m1\" type=\"b-t-f\" time=\"2026-12-06T06:00:00.000Z\" start=\"2026-12-06T06:00:00.000Z\" stale=\"2026-12-07T06:00:00.000Z\" how=\"h-g-i-g-o\"><point lat=\"39.85\" lon=\"25.2\" hae=\"0\" ce=\"1\" le=\"1\"/><detail><__chat parent=\"RootContactGroup\" groupOwner=\"false\" messageId=\"m1\" chatroom=\"Alpha 1-1\" id=\"T-A11\" senderCallsign=\"Alpha 1-1\"><chatgrp uid0=\"T-A11\" uid1=\"T-A11\" id=\"T-A11\"/></__chat><link uid=\"T-A11\" type=\"a-f-G-U-C\" relation=\"p-p\"/><remarks source=\"ARMATAK.T-A11\" to=\"T-A11\">Moving to OBJ Iron</remarks></detail></event>");
        Check("chat", "a GeoChat message arrives and is counted unread", () => WaitFor(() => Store.Chat.Unread == 1));
        Check("chat", "the chat icon shows the unread count and a notice appears", () => { Repaint(); return Map.Toast != null && Map.Toast.Contains("Moving to OBJ Iron"); });
        Capture("chat-notice");
        OpenTile("Chat");
        Check("chat", "Chat page lists the conversation", () => Page == "chat" && Map.Side.Items.OfType<ButtonItem>().Any(x => x.Text.StartsWith("Alpha 1-1")));
        CheckPageRender("chat");
        Tap(PanelButton("Alpha 1-1").Rect); Pump(300);
        Check("chat", "opening it shows the message and clears unread", () => Page == "conv:T-A11" && Store.Chat.Unread == 0 && Map.Side.Items.OfType<TextItem>().Any(x => x.Text == "Moving to OBJ Iron"));
        lock (Sent) Sent.Clear();
        var box = Map.Side.Items.OfType<FieldItem>().First();
        Tap(box.Rect); Type("Copy, on my way\r"); Pump(300);
        string reply = LastSent("b-t-f"); Keep("chat-direct", reply);
        Check("chat", "typing and Enter sends a direct GeoChat to that player", () => reply != null && Attr(reply, "__chat", "id") == "T-A11" && reply.Contains(">Copy, on my way</remarks>"));
        Check("chat", "sent chat avoids ArmaTAK's echo filter (no ARMATAK. source)", () => !reply.Contains("source=\"ARMATAK."));
        CheckPageRender("conversation");
        Tap(PanelButton("Roger").Rect); Pump(300);
        Check("chat", "quick reply Roger sends", () => (LastSent("b-t-f") ?? "").Contains(">Roger</remarks>"));
        Tap(new RectangleF(Map.Width - Map.SideWidth, 0, 44, 44)); Pump(200); // back to the menu
        OpenTile("Chat"); Tap(PanelButton("All Chat Rooms").Rect); Pump(300);
        lock (Sent) Sent.Clear();
        Tap(Map.Side.Items.OfType<FieldItem>().First().Rect); Type("Radio check\r"); Pump(300);
        string all = LastSent("b-t-f"); Keep("chat-all", all);
        Check("chat", "All Chat Rooms sends to the All Chat Rooms room", () => Attr(all, "__chat", "id") == "All Chat Rooms" && Attr(all, "__chat", "chatroom") == "All Chat Rooms");
        Call(Form, "ClosePanel"); Pump(100);

        // --- Player chat relay: what ArmaTAK sends a player's tablet for another player's message,
        // byte for byte as ArmaTAK's own MessageCot::to_xml writes it (tests/data/armatak-*.xml).
        Send(TeamPort, File.ReadAllText(Path.Combine(Repo, "tests", "data", "armatak-room.xml")));
        Check("chat relay", "another player's All Chat Rooms message (ArmaTAK's format) arrives in All Chat Rooms",
            () => WaitFor(() => Store.Chat.Messages(CotWriter.AllChatRooms).Any(m => m.From == "Alpha 1-2 <Lee>" && m.Text == "Moving to \"OBJ\" & holding")));
        Send(TeamPort, File.ReadAllText(Path.Combine(Repo, "tests", "data", "armatak-direct.xml")));
        Check("chat relay", "another player's direct message arrives as a conversation with that player",
            () => WaitFor(() => Store.Chat.Messages("ARMA-UID-LEE").Count == 1 && Store.Chat.Title("ARMA-UID-LEE") == "Alpha 1-2 <Lee>"));
        OpenTile("Chat"); Tap(PanelButton("Alpha 1-2 <Lee>").Rect); Pump(300);
        lock (Sent) Sent.Clear();
        Tap(Map.Side.Items.OfType<FieldItem>().First().Rect); Type("Wilco\r"); Pump(300);
        string back = LastSent("b-t-f"); Keep("chat-relay-reply", back);
        Check("chat relay", "the reply is addressed to that player's contact, so ArmaTAK relays it back to them",
            () => back != null && Attr(back, "__chat", "id") == "ARMA-UID-LEE" && back.Contains(">Wilco</remarks>"));
        Store.Chat.MarkRead(CotWriter.AllChatRooms); Map.Toast = null;
        Call(Form, "ClosePanel"); Pump(100);

        ChatScrollChecks();

        // --- Online tiles from an ATAK customMapSource XML, served locally.
        string tileRoot = Path.Combine(Repo, "tests", "data", "tiles");
        var http = new HttpListener(); http.Prefixes.Add("http://127.0.0.1:18765/"); http.Start();
        int served = 0;
        new Thread(() =>
        {
            while (http.IsListening)
            {
                try
                {
                    var ctx = http.GetContext();
                    string f = Path.Combine(tileRoot, ctx.Request.Url.AbsolutePath.TrimStart('/').Replace('/', Path.DirectorySeparatorChar));
                    if (File.Exists(f)) { var bytes = File.ReadAllBytes(f); ctx.Response.ContentType = "image/png"; ctx.Response.OutputStream.Write(bytes, 0, bytes.Length); Interlocked.Increment(ref served); }
                    else ctx.Response.StatusCode = 404;
                    ctx.Response.Close();
                }
                catch { }
            }
        }) { IsBackground = true }.Start();
        string xml = Path.Combine(Out, "Gate_Tiles.xml");
        File.WriteAllText(xml, "<customMapSource><name>Gate Tiles</name><minZoom>12</minZoom><maxZoom>14</maxZoom><tileType>png</tileType>" +
            "<url>http://127.0.0.1:18765/{$z}/{$x}/{$y}.png</url><backgroundColor>#000000</backgroundColor></customMapSource>");
        Map.CenterOn(39.853, 25.208); Map.View.Zoom = 14;
        Check("online maps", "customMapSource XML loads", () => (bool)Call(Form, "TryLoadImagery", xml, true));
        Check("online maps", "tiles are downloaded and drawn", () => WaitFor(() => { Repaint(); return served > 0; }, 8000));
        Pump(1000); Capture("online-tiles");
        string cache = Path.Combine(Settings.UserDir, "tilecache", "Gate_Tiles");
        Check("online maps", "downloaded tiles are cached on disk for offline use", () => Directory.Exists(cache) && Directory.GetFiles(cache, "*", SearchOption.AllDirectories).Length > 0);
        http.Stop();

        // --- Offline imagery, tile folder, elevation.
        Check("imagery", "georeferenced PNG + world file loads", () => (bool)Call(Form, "TryLoadImagery", Path.Combine(Repo, "tests", "data", "img", "demo.png"), true) && Map.Layers.Any(l => l is GeoImageLayer));
        Check("imagery", "z/x/y tile folder loads", () => (bool)Call(Form, "TryLoadImagery", tileRoot, true) && Map.Layers.Any(l => l is TileFolderLayer));
        Check("elevation", "ESRI ASCII grid loads", () => (bool)Call(Form, "TryLoadElevation", Path.Combine(Repo, "tests", "data", "demo_dem.asc"), true) && Map.Layers.Any(l => l is ReliefLayer));
        Check("elevation", "GeoTIFF (LZW) loads", () => (bool)Call(Form, "TryLoadElevation", Path.Combine(Repo, "tests", "data", "dem_lzw_pred.tif"), true));
        DtedChecks();
        Call(Form, "TryLoadElevation", Path.Combine(Repo, "tests", "data", "demo_dem.asc"), true);
        Send(TeamPort, Ev("T-HGT", "a-f-G-U-C", 39.86, 25.21, "Height check")); // inside demo_dem.asc
        Check("heights", "ground elevation is shown in ft MSL", () => WaitFor(() => Get("T-HGT") != null) && Map.DetailLines(Get("T-HGT"), null).Any(l => l.StartsWith("Ground ") && l.EndsWith(" ft MSL")));
        OpenTile("Maps");
        Check("heights", "Maps page gives the elevation range in ft MSL", () => Map.Side.Items.OfType<TextItem>().Any(x => x.Text.Contains(" ft MSL")));
        Call(Form, "ClosePanel"); Pump(100);

        // --- MBTiles (plain table + index, and the deduplicated map/images layout).
        foreach (var name in new[] { "plain", "dedup" })
        {
            string f = Path.Combine(Repo, "tests", "data", name + ".mbtiles");
            Check("mbtiles", $"{name}.mbtiles opens as the basemap", () => (bool)Call(Form, "TryLoadImagery", f, true) && Map.Layers.Any(l => l is MbTilesLayer));
            var mbl = Map.Layers.OfType<MbTilesLayer>().FirstOrDefault();
            if (mbl == null) continue;
            int compared = 0, wrong = 0;
            foreach (var z in Directory.GetDirectories(tileRoot))
                foreach (var x in Directory.GetDirectories(z))
                    foreach (var y in Directory.GetFiles(x))
                    {
                        compared++;
                        var got = mbl.TileBytes(int.Parse(Path.GetFileName(z)), int.Parse(Path.GetFileName(x)), int.Parse(Path.GetFileNameWithoutExtension(y)));
                        if (got == null || !got.SequenceEqual(File.ReadAllBytes(y))) wrong++;
                    }
            Check("mbtiles", $"{name}: all {compared} tiles read back byte for byte (TMS rows flipped to XYZ)", () => compared > 0 && wrong == 0);
            if (name == "plain") Check("mbtiles", "plain: 3082 tiles indexed across a multi-page b-tree", () => mbl.TileCount == 3082);
            Check("mbtiles", $"{name}: zoom range and bounds known", () => mbl.MinZoom >= 12 && mbl.Bounds != null);
            Map.CenterOn(39.853, 25.208); Map.View.Zoom = 13.5; Pump(200);
            var mshot = Capture("mbtiles-" + name);
            Check("mbtiles", $"{name}: tiles drawn on the map", () => Fraction(mshot, new Rectangle(0, 80, mshot.Width / 2, mshot.Height - 160), c => !Same(c, Color.FromArgb(28, 34, 44)) && !Same(c, WorldLayer.Water) && !Same(c, WorldLayer.Land)) > 0.5);
        }
        WorldChecks();
        File.WriteAllText(Path.Combine(Out, "not-sqlite.mbtiles"), "hello");
        Check("mbtiles", "a file that is not SQLite is refused", () => !(bool)Call(Form, "TryLoadImagery", Path.Combine(Out, "not-sqlite.mbtiles"), true));
        Call(Form, "TryLoadImagery", tileRoot, true);
        Call(Form, "TryLoadElevation", Path.Combine(Repo, "tests", "data", "demo_dem.asc"), true);
        OpenTile("Maps");
        Check("maps page", "Maps page lists the online source and the elevation file", () =>
            Map.Side.Items.OfType<ButtonItem>().Any(x => x.Text.Contains("Gate Tiles") || x.Text.Contains("Demo")) || Map.Side.Items.OfType<TextItem>().Any(x => x.Text.Contains("demo_dem")));
        CheckPageRender("basemap-loaded");
        Tap(PanelButton("Advanced settings").Rect); Pump(200);
        Tap(PanelButton("Remove basemap").Rect); Pump(200);
        Check("maps page", "Remove basemap and elevation (now under Advanced settings) clears the layers", () => Map.Layers.Count == 0);
        TerrainChecks();
        TerrainElevationChecks();

        // --- Data packages.
        string pkg = Path.Combine(Repo, "tests", "data", "test_package.zip");
        int before = Store.Snapshot().Count;
        // v0.9.27: an import first asks: open locally, or open and publish to the Data Sync mission.
        Call(Form, "AskImport", (IEnumerable<string>)new[] { pkg }); Pump(300);
        Check("packages", "import asks first: Open locally / Open and publish to the mission", () => Page == "import-choice"
            && PanelButton("Open locally") != null && Map.Side.Items.OfType<HeadingItem>().Any(h => h.Text == "Open and publish to the mission"));
        Check("packages", "publish is not offered without a TAK Server, with a hint", () => !Map.Side.Items.OfType<ButtonItem>().Any(x => x.Text.StartsWith("Open and publish"))
            && Map.Side.Items.OfType<TextItem>().Any(x => x.Text.StartsWith("Not available: connect to a TAK Server first")));
        Check("packages", "nothing opened before the choice", () => Store.Snapshot().Count == before);
        CheckPageRender("import-choice");
        Tap(PanelButton("Open locally").Rect); Pump(300);
        Check("packages", "data package import adds its items", () => Store.Snapshot().Count > before && Store.Snapshot().Any(t => t.Package != null));
        Check("packages", "package is kept for the next start", () => Directory.GetFiles(Path.Combine(Settings.UserDir, "datapackages")).Length > 0);
        Check("packages", "Data packages page opens after import", () => Page == "packages");
        CheckPageRender("packages-loaded");
        Call(Form, "ClosePanel"); Pump(100);
        OpenMenu(); Tap(TileNamed("Clear contacts").Rect); Pump(200);
        Check("menu", "Clear contacts keeps package items, drops live ones", () => Store.Snapshot().All(t => t.Package != null) && Store.Snapshot().Any(t => t.Package != null && t.Package != "__mine"));
        OpenTile("Data packages"); Tap(PanelButton("Remove").Rect); Pump(300);
        Check("packages", "Remove takes the package off the map", () => Store.Snapshot().All(t => t.Package == null || t.Package == "__mine"));

        // --- Settings: type new ports, apply, receive on the new port.
        OpenTile("Settings");
        var fields = Map.Side.Items.OfType<FieldItem>().ToList();
        Tap(fields[1].Rect);
        for (int i = 0; i < 6; i++) Type("\b");
        Type("24343");
        Tap(PanelButton("Apply ports").Rect); Pump(400);
        Check("settings", "typing a port and Apply saves it", () => Cfg.TeamPort == 24343 && File.ReadAllText(Cfg.Path).Contains("TeamPort=24343"));
        Send(24343, Ev("T-NEWPORT", "a-f-G", 39.854, 25.207, "New port"));
        Check("settings", "the app listens on the new port", () => WaitFor(() => Get("T-NEWPORT") != null));
        Check("network", "Network page reached after Apply", () => Page == "network");
        CheckPageRender("network-after-apply");
        Check("network", "Network page shows the window/map size line", () => Map.Side.Items.OfType<TextItem>().Any(x => x.Text.Contains("Window ")));

        SymbolChecks();
        TacticalGraphicChecks();
        ArmaMarkerChecks();
        IconPackChecks();
        PluginChecks();
        PointerChecks();
        RangeBearingChecks();
        MgrsChecks();
        VersionChecks();
        RenameChecks();
        PerformanceChecks();
        SecurityInputChecks();
        Capture("final");
        try { GuideShots(); } catch (Exception ex) { Results.Add("NOTE  guide shots failed: " + ex.Message); }
    }

}
