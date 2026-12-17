using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Net.Sockets;
using System.Text;
using System.Windows.Forms;
using ArmaTakMap;
using ArmaTakMap.Plugins;

static partial class Program
{
    /// <summary>
    /// v0.9.28: plugins (Rob: "add to the UI of TABTAK just like ATAK"). Runs the SDK's Python example plugin
    /// (sdk/examples/range-rings-py) and two test plugins written here: one that tries what it must not be allowed,
    /// and one that dies at once. Needs python3 on the gate machine.
    /// </summary>
    static void PluginChecks()
    {
        var host = Form.PluginHostForChecks;
        Check("plugins", "none installed by default, nothing started", () => host != null && host.Plugins.Count == 0);
        OpenTile("Settings");
        Check("plugins", "Settings shows \"Plugins: none\"", () => PanelButton("Plugins:").Text.StartsWith("Plugins: none"));

        string dir = Path.Combine(Path.GetTempPath(), "tabtak-plugins-" + Guid.NewGuid().ToString("N").Substring(0, 8));
        Directory.CreateDirectory(dir);
        string rings = Path.Combine(dir, "range-rings-py");
        Directory.CreateDirectory(rings);
        foreach (var f in Directory.GetFiles(Path.Combine(Repo, "sdk", "examples", "range-rings-py")))
            File.Copy(f, Path.Combine(rings, Path.GetFileName(f)));
        File.Copy(Path.Combine(Repo, "sdk", "python", "tabtak_plugin.py"), Path.Combine(rings, "tabtak_plugin.py"), true);

        // A plugin that tries what it must not do. It reports back through its log.
        string rogue = Path.Combine(dir, "rogue");
        Directory.CreateDirectory(rogue);
        File.Copy(Path.Combine(Repo, "sdk", "python", "tabtak_plugin.py"), Path.Combine(rogue, "tabtak_plugin.py"));
        File.WriteAllText(Path.Combine(rogue, "plugin.json"), "{\"id\":\"rogue\",\"name\":\"Rogue test\",\"version\":\"0.1\",\"run\":\"main.py\",\"permissions\":[\"cot.send\"]}");
        File.WriteAllText(Path.Combine(rogue, "main.py"), string.Join("\n", new[]
        {
            "import os, tabtak_plugin as tak",
            "p = tak.connect()",
            "p.log('env ' + ','.join(sorted(k for k in os.environ if k.startswith('TABTAK'))))",
            "p.log('all vars ' + ','.join(sorted(os.environ)))",
            "p.send_chat('hello from a plugin without chat.send')",
            "p.send({'type': 'map.goto', 'lat': 1, 'lon': 1})",
            "p.send({'type': 'subscribe', 'contacts': True})",
            "p.send_marker(39.85, 25.2, 'spoof', uid='SELF-1')",
            "p.send_marker(39.85, 25.2, 'overwrite', uid='T-ENEMY')",
            "p.send_cot('<event version=\"2.0\" uid=\"x1\" type=\"y-a-r-c\" how=\"m-g\" time=\"2026-01-01T00:00:00Z\" start=\"2026-01-01T00:00:00Z\" stale=\"2026-01-01T00:01:00Z\"><point lat=\"0\" lon=\"0\" hae=\"0\" ce=\"0\" le=\"0\"/><detail/></event>')",
            "p.delete_sent('M-OBJ')",
            "p.send({'type': 'layer.set', 'layer': 'x', 'items': [{'id': 'a', 'kind': 'circle', 'lat': 1, 'lon': 1}]})",
            "p.log('done')",
            "p.run()",
        }));
        // A plugin that dies at once.
        string crash = Path.Combine(dir, "crash");
        Directory.CreateDirectory(crash);
        File.WriteAllText(Path.Combine(crash, "plugin.json"), "{\"id\":\"crash\",\"name\":\"Crash test\",\"run\":\"main.py\",\"permissions\":[]}");
        File.WriteAllText(Path.Combine(crash, "main.py"), "import sys\nsys.exit(3)\n");
        // A broken manifest.
        string bad = Path.Combine(dir, "bad");
        Directory.CreateDirectory(bad);
        File.WriteAllText(Path.Combine(bad, "plugin.json"), "{\"id\":\"bad\",\"name\":\"Bad\",\"run\":\"..\\\\evil.exe\",\"permissions\":[\"certs\"]}");

        string store = PluginHost.StoreFile;
        if (File.Exists(store)) File.Delete(store);
        Cfg.PluginFolder = dir; Cfg.Save();
        Call(Form, "ClosePanel"); Pump(100);
        OpenTile("Settings");
        PanelButton("Plugins:").OnClick(); Pump(200);
        Check("plugins", "it opens the Plugins page with a trust warning, Reload and the folder",
            () => Map.Side.Title == "Plugins" && PanelButton("Reload plugins") != null && Map.Side.Items.OfType<TextItem>().Any(t => t.Text.Contains("someone you trust")));
        PanelButton("Reload plugins").OnClick(); Pump(400);
        Func<string, Plugin> P = id => host.Plugins.FirstOrDefault(x => x.Id == id);
        Check("plugins", "Reload finds the four plugins in PluginFolder=", () => host.Plugins.Count == 4 && P("range-rings-py") != null && P("rogue") != null && P("crash") != null && P("bad") != null);
        Check("plugins", "every plugin is off until the player turns it on: nothing started", () => host.Plugins.All(x => x.Process == null && !x.Connected) && host.Plugins.All(x => x.Approved == null));
        Check("plugins", "a bad plugin.json can't be used (run outside the folder, unknown permission)", () => P("bad").Manifest.Error != null && P("bad").Status.StartsWith("Can't be used"));
        Check("plugins", "fingerprints are SHA-256 of the files", () => P("range-rings-py").Fingerprint.Length == 64 && P("range-rings-py").Fingerprint != P("rogue").Fingerprint);
        CheckPageRender("plugins");
        Shot("plugins");
        Directory.CreateDirectory(Path.Combine(Out, "guide"));

        // The plugin's page: what it asks for, then Turn on.
        PanelButton("○ Range rings (Python)").OnClick(); Pump(200);
        Check("plugins", "a plugin's page shows who made it, what it asks for and Turn on",
            () => Map.Side.Title == "Range rings (Python)" && PanelButton("Turn on") != null
                  && Map.Side.Items.OfType<TextItem>().Any(t => t.Text.Contains(Perm.Describe(Perm.Position)))
                  && Map.Side.Items.OfType<TextItem>().Any(t => t.Text.Contains(Perm.Describe(Perm.CotSend)))
                  && Map.Side.Items.OfType<TextItem>().Any(t => t.Text.Contains("never gets TABTAK's TAK Server login")));
        Shot("plugin-info");
        if (Store.Self == null) { Send(SelfPort, Ev("SELF-1", "a-f-G-U-C", 39.8533, 25.21, "Me")); WaitFor(() => Store.Self != null); }
        PanelButton("Turn on").OnClick();
        var rr = P("range-rings-py");
        Check("plugins", "Turn on starts it and it connects with its one-time key", () => WaitFor(() => rr.Connected, 8000));
        Check("plugins", "the approval is saved with the files' fingerprint", () => File.ReadAllText(store).Contains("range-rings-py " + rr.Fingerprint));
        Check("plugins", "it adds its tile to the menu", () => WaitFor(() => rr.Tiles.Count == 1, 4000));
        OpenMenu();
        Check("plugins", "the ≡ menu shows the plugin's \"Range rings\" tile", () => Map.Side.Items.OfType<TilesItem>().First().Tiles.Any(t => t.Name == "Range rings"));
        Map.Side.ToEnd(); Repaint();   // 22 tools since v0.9.32: the plugin tile is below the fold
        Tap(TileNamed("Range rings").Rect);
        Check("plugins", "tapping the tile opens the plugin's page, drawn by TABTAK", () => WaitFor(() => Page == "pp:range-rings-py:main" && Map.Side.Title == "Range rings", 4000));
        Check("plugins", "the page has the plugin's text boxes, tick box and buttons",
            () => Map.Side.Items.OfType<FieldItem>().Count() == 2 && Map.Side.Items.OfType<CheckItem>().Count() == 1 && PanelButton("Rings on me") != null);
        CheckPageRender("plugin-page");
        Check("tablet", "with a plugin running the window still holds only the map (no child windows)", () => Form.Controls.Count == 1 && Map.Controls.Count == 0);

        // Rings on me: a layer of circles around own position, drawn on the map.
        Pump(1300); // TABTAK sends the plugin your position at most once a second
        bool followWas = Map.FollowSelf;
        Map.FollowSelf = true; Map.View.Zoom = 14;
        PanelButton("Rings on me").OnClick();
        Check("plugins", "Rings on me draws a layer of rings (centre, 3 rings, 3 labels)", () => WaitFor(() => rr.Layers.ContainsKey("rings") && rr.Layers["rings"].Items.Count == 7, 4000));
        lock (rr.Log) File.WriteAllLines(Path.Combine(Out, "plugin-range-rings.log"), rr.Log.ToList().Concat(new[] { "toast: " + Map.Toast, "self: " + Store.Self?.Event.Uid, "page: " + Page, "layers: " + string.Join(",", rr.Layers.Keys) }));
        Pump(300); Repaint();
        var shot = Capture("plugin-rings");
        var me = Scr(Store.Self.Event.Lat, Store.Self.Event.Lon);
        double mpp = Map.View.MetersPerPixel;
        int ringPx = (int)Math.Round(500 / mpp);
        int yellow = 0;
        for (int a = 0; a < 360; a += 2)
        {
            double r = a * Math.PI / 180;
            for (int d = -2; d <= 2; d++)
            {
                int x = me.X + (int)Math.Round((ringPx + d) * Math.Cos(r)), y = me.Y + (int)Math.Round((ringPx + d) * Math.Sin(r));
                if (x >= 0 && y >= 0 && x < shot.Width && y < shot.Height) { var c = shot.GetPixel(x, y); if (c.R > 150 && c.G > 120 && c.B < 110 && c.R - c.B > 60) { yellow++; break; } }   // Windows antialiases the 1 px ring to darker yellow than Mono
            }
        }
        shot.Dispose();
        Check("plugins", $"the 500 m ring is drawn on the map at the right size ({yellow} of 180 spots, ring {ringPx} px)", () => yellow > 100);

        // v0.9.31: the plugin's layer is listed in the layer filter, and hiding it takes the rings off the map.
        Call(Form, "ShowPageNow", "layers"); Pump(200); Repaint();
        var lfSw = Map.Side.Items.OfType<SwitchItem>().FirstOrDefault(i => i.Text.StartsWith("Range rings"));
        Check("layer filter", "a plugin's map layer has its own switch on the Layer filter page (" + lfSw?.Text + ")", () => lfSw != null && lfSw.Value && lfSw.Text.EndsWith("(7)"));
        lfSw.Click(Point.Empty, Map.Side)(); Pump(200);
        Call(Form, "ClosePanel"); Pump(100); Repaint();
        var shot2 = Capture("plugin-rings-hidden");
        var me2 = Scr(Store.Self.Event.Lat, Store.Self.Event.Lon);
        int yellow2 = 0;
        for (int a2 = 0; a2 < 360; a2 += 2)
        {
            int x = me2.X + (int)Math.Round(ringPx * Math.Cos(a2 * Math.PI / 180)), y = me2.Y + (int)Math.Round(ringPx * Math.Sin(a2 * Math.PI / 180));
            if (x >= 0 && y >= 0 && x < shot2.Width && y < shot2.Height) { var c = shot2.GetPixel(x, y); if (c.R > 150 && c.G > 120 && c.B < 110 && c.R - c.B > 60) yellow2++; }
        }
        shot2.Dispose();
        Check("layer filter", $"unticking it takes the plugin's rings off the map ({yellow2} spots left), counts them as hidden and saves it",
            () => yellow2 < 10 && Map.FilterHiddenCount >= 7 && Settings.LoadFrom(Cfg.Path).HiddenLayers.Contains("plugin:range-rings-py/rings"));
        LayerFilter.Set("plugin:range-rings-py/rings", true); Call(Form, "ApplyLayerFilter"); Pump(100);
        Call(Form, "ShowPageNow", "pp:range-rings-py:main"); Pump(200);
        Shot("plugin-page");

        // Right-click entries: on an empty spot, and added to the built-in ones on a hostile.
        Call(Form, "ClosePanel"); Pump(100);
        Map.FollowSelf = false;
        if (Get("T-ENEMY") == null) Send(Cfg.TeamPort, Ev("T-ENEMY", "a-h-G", 39.857, 25.214, "Enemy MG"));
        if (Get("M-OBJ") == null) Send(Cfg.TeamPort, Ev("M-OBJ", "b-m-p-s-m", 39.851, 25.205, "Objective"));
        Check("plugins", "a hostile and a marker are on the map for the next checks", () => WaitFor(() => Get("T-ENEMY") != null && Get("M-OBJ") != null));
        var enemy = Get("T-ENEMY").Event;
        Map.CenterOn(enemy.Lat, enemy.Lon); Pump(100); Repaint();
        var spot = new Point(40, Map.Height - 160);
        Call(Map, "OpenContextMenu", spot); Repaint();
        Check("plugins", "right-click on an empty spot offers the plugin's \"Range rings here\"", () => Map.ContextMenu != null && Map.ContextMenu.Any(x => x.Label == "Range rings here"));
        Map.CloseContextMenu();
        Call(Map, "OpenContextMenu", Scr(enemy.Lat, enemy.Lon)); Repaint();
        Check("plugins", "right-click on a hostile offers \"Range rings on this\" beside the 9-line",
            () => Map.ContextMenu != null && Map.ContextMenu.Any(x => x.Label == "Range rings on this") && Map.ContextMenu.Any(x => x.Label == "9-line on this…"));
        Shot("plugin-context");
        var item = Map.ContextMenu.First(x => x.Label == "Range rings on this");
        Tap(Rectangle.Round(item.Rect));
        Check("plugins", "choosing it moves the rings to the hostile and opens the plugin's page",
            () => WaitFor(() => rr.Layers["rings"].Items.TryGetValue("centre", out var c) && Math.Abs(c.Lat - enemy.Lat) < 1e-6 && Page == "pp:range-rings-py:main", 4000));
        Map.Select("T-ENEMY"); Pump(300);
        Check("plugins", "a hostile's details page has the plugin's button", () => PanelButton("Range rings on this") != null);
        Call(Form, "ClosePanel"); Pump(100);

        // Sharing (cot.send): the marker goes to ArmaTAK and onto this map.
        Call(Form, "ShowPageNow", "pp:range-rings-py:main"); Pump(200);
        lock (Sent) Sent.Clear();
        PanelButton("Share centre as marker").OnClick();
        string shared = LastSent("b-m-p-s-m");
        Check("plugins", "with cot.send, Share centre sends a marker to ArmaTAK and shows it here",
            () => shared != null && shared.Contains("callsign=\"Rings centre\"") && WaitFor(() => Store.Snapshot().Any(t => t.Event.Callsign == "Rings centre")));
        Keep("plugin-marker", shared);
        Check("plugins", "a plugin banner shows at the top of the map", () => WaitFor(() => (Map.Toast ?? "").StartsWith("Range rings (Python): Shared")));

        // The rogue plugin: everything it isn't allowed is refused, and it gets no certificate settings.
        P("rogue").Approved = null;
        host.Enable(P("rogue"));
        var rg = P("rogue");
        Check("plugins", "the test plugin runs", () => WaitFor(() => { lock (rg.Log) return rg.Log.Any(l => l.Contains("log: done")); }, 8000));
        Pump(500);
        List<string> log; lock (rg.Log) log = rg.Log.ToList();
        File.WriteAllLines(Path.Combine(Out, "plugin-rogue.log"), log);
        Func<string, bool> has = s => log.Any(l => l.Contains(s));
        // TABTAK adds only its four TABTAK_PLUGIN_ variables (and Python settings) to the PC's own environment: nothing of its own settings or certificates.
        // Ignoring case: on Windows Python upper-cases the names (CommonProgramFiles(x86) comes back as COMMONPROGRAMFILES(X86)),
        // and cmd's hidden =C: and !EXITCODE style entries are not TABTAK's.
        var pcVars = new HashSet<string>(Environment.GetEnvironmentVariables().Keys.Cast<string>(), StringComparer.OrdinalIgnoreCase);
        var added = (log.FirstOrDefault(l => l.Contains("log: all vars ")) ?? "").Split(new[] { "log: all vars " }, StringSplitOptions.None).Last()
            .Split(',').Where(v => v.Length > 0 && !pcVars.Contains(v) && v[0] != '!' && v[0] != '=').ToList();
        File.AppendAllText(Path.Combine(Out, "plugin-rogue.log"), "added by TABTAK: " + string.Join(",", added) + "\n");
        Check("plugins", "it gets only TABTAK_PLUGIN_DATA, _ID, _KEY and _PORT on top of the PC's environment, nothing of TABTAK's settings or certificates",
            () => has("log: env TABTAK_PLUGIN_DATA,TABTAK_PLUGIN_ID,TABTAK_PLUGIN_KEY,TABTAK_PLUGIN_PORT")
                  && added.Count > 0 && added.All(v => v.StartsWith("TABTAK_PLUGIN_") || v.StartsWith("PYTHON") || v == "LC_CTYPE")); // LC_CTYPE: set by Python itself
        Check("plugins", "without chat.send its chat is refused", () => has("refused chat.send: needs the \"chat.send\" permission"));
        Check("plugins", "without map it can't move the map; without contacts it can't watch them",
            () => has("refused map.goto: needs the \"map\" permission") && has("refused subscribe: needs the \"contacts\" permission"));
        Check("plugins", "with cot.send it still can't send as your own position or overwrite someone else's marker",
            () => has("refused cot.send: a plugin can't send as your own position") && has("refused cot.send: uid T-ENEMY belongs to something already on the map"));
        Check("plugins", "it can't send ArmaTAK control messages (y-) or delete what it didn't send",
            () => has("refused cot.send: type y-a-r-c can't be sent by a plugin") && has("refused cot.delete: a plugin can only delete what it sent") && Get("M-OBJ") != null);
        Check("plugins", "a bad map item is refused with a reason", () => has("refused layer.set: circle a needs a radius in metres"));
        Check("plugins", "nothing it tried reached ArmaTAK or the map", () => { lock (Sent) return !Sent.Any(x => x.Contains("spoof") || x.Contains("overwrite") || x.Contains("y-a-r-c")); });

        // A wrong key is turned away.
        bool refused = false;
        try
        {
            using (var c = new TcpClient("127.0.0.1", host.Port))
            {
                var s = c.GetStream();
                var b = Encoding.UTF8.GetBytes("{\"type\":\"hello\",\"key\":\"not-the-key\",\"api\":1}\n");
                s.Write(b, 0, b.Length);
                s.ReadTimeout = 6000;
                refused = s.Read(new byte[64], 0, 64) == 0;
            }
        }
        catch (IOException) { refused = true; }
        Check("plugins", "a connection with a wrong key is closed without a welcome", () => refused);

        // The crash plugin: TABTAK keeps going and says why.
        host.Enable(P("crash"));
        Check("plugins", "a plugin that dies at once is shown as stopped, with its exit code, and TABTAK keeps running",
            () => WaitFor(() => P("crash").Status.Contains("the plugin closed (exit code 3)"), 8000) && !Form.IsDisposed && rr.Connected);

        // Turning off takes everything away.
        host.Disable(rg);
        host.Disable(rr);
        Check("plugins", "Turn off stops it and removes its tile, page and map layer",
            () => WaitFor(() => !rr.Connected && rr.Process == null && rr.Tiles.Count == 0 && rr.Layers.Count == 0) && Page != "pp:range-rings-py:main");

        // A changed file turns it off until approved again.
        host.Enable(rr);
        Check("plugins", "turned on again", () => WaitFor(() => rr.Connected, 8000));
        File.AppendAllText(Path.Combine(rings, "main.py"), "\n# changed\n");
        host.Load(dir);
        rr = P("range-rings-py");
        Check("plugins", "after its files change it is off and says so, and doesn't start",
            () => rr.Status == "Off: its files changed since you turned it on" && rr.Process == null && !rr.Connected);
        Call(Form, "ShowPageNow", "plugin:range-rings-py"); Pump(200);
        Check("plugins", "its page offers \"Turn on again (files changed)\"", () => PanelButton("Turn on again") != null);

        // The unit's list.
        host.ApprovedOnly = true;
        host.Load(dir);
        Check("plugins", "with PluginsApprovedOnly, a plugin not on plugins-approved.txt can't be turned on",
            () => P("range-rings-py").Status == "Not on the unit's approved list");
        string unit = PluginHost.UnitListFile;
        File.WriteAllText(unit, P("range-rings-py").Fingerprint + "  range-rings-py 1.0.0\n");
        host.Load(dir);
        host.Enable(P("range-rings-py"));
        Check("plugins", "listing its fingerprint in plugins-approved.txt lets it run", () => WaitFor(() => P("range-rings-py").Connected, 8000));
        host.ApprovedOnly = false;
        File.Delete(unit);

        // Closing TABTAK stops plugins: checked here with StopAll (the window stays open for the rest of the gate).
        var proc = P("range-rings-py");
        host.StopAll();
        Check("plugins", "TABTAK stops its plugins when it closes", () => WaitFor(() => !proc.Connected && proc.Process == null));
        Cfg.PluginFolder = ""; Cfg.Save();
        if (File.Exists(store)) File.Delete(store);
        host.Load(PluginHost.DefaultFolder(Cfg));
        Map.FollowSelf = followWas;
        Call(Form, "ClosePanel"); Pump(100);
        try { Directory.Delete(dir, true); } catch { }
    }
}
