using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using ArmaTakMap;

/// <summary>v0.9.33: MGRS grid lines (top-bar toggle, spacing by zoom, labels, colour) and Go to.</summary>
static partial class Program
{
    static void MgrsChecks()
    {
        Check("mgrs grid", "on the default top bar, off by default", () => new Settings().Toolbar.Split(',').Contains("mgrsgrid") && !new Settings().MgrsGrid);
        string ini = Path.Combine(Out, "grid-upgrade.ini");
        File.WriteAllText(ini, "SettingsVersion=11\nToolbar=basemap,contacts,rangebearing,labels\n");
        string up = Settings.LoadFrom(ini).Toolbar;
        File.WriteAllText(ini, "SettingsVersion=12\nToolbar=basemap,contacts\n");
        string kept = Settings.LoadFrom(ini).Toolbar;
        Check("mgrs grid", "an older top bar gets it once, after Range & bearing (" + up + "); one saved without it stays so",
            () => up == "basemap,contacts,rangebearing,mgrsgrid,labels" && kept == "basemap,contacts");

        if (Map.Side.Open) { Call(Form, "ClosePanel"); Pump(200); }
        var tb = Cfg.Toolbar.Split(',').ToList();
        if (!tb.Contains("mgrsgrid")) { Cfg.Toolbar = string.Join(",", tb.Concat(new[] { "mgrsgrid" })); Call(Form, "ApplyToolbar"); Pump(200); Repaint(); }
        Check("mgrs grid", "MGRS grid icon on the top bar", () => Buttons().ContainsKey("tool:mgrsgrid"));
        Map.FollowSelf = false;
        Map.ShowRangeBearing = false;
        Map.CenterOn(39.853, 25.208); Map.View.Zoom = 15; Repaint();
        var before = Capture("mgrs-off");
        if (Map.ShowMgrsGrid) TapButton("tool:mgrsgrid");
        TapButton("tool:mgrsgrid");
        Check("mgrs grid", "tapping it turns the grid on and saves that at once", () => Map.ShowMgrsGrid && Settings.LoadFrom(Cfg.Path).MgrsGrid);
        Repaint();
        var shot = Capture("mgrs-grid-1km");
        Check("mgrs grid", $"1 km lines at zoom 15 ({Map.LastGrid?.Spacing} m, {Map.LastGrid?.Lines.Count} lines)",
            () => Map.LastGrid != null && Map.LastGrid.Spacing == 1000 && Map.LastGrid.Lines.Count(l => l.Level > 0) >= 6);
        // The lines are really drawn: white pixels along the screen path of a vertical (easting) line near the middle.
        var mid = Map.LastGrid.Lines.Where(l => l.Easting && l.Level > 0 && l.Parts.Count > 0)
            .Select(l => l.Parts[0].Select(q => Map.View.ToScreen(q.Lat, q.Lon)).ToArray())
            .OrderBy(p => Math.Abs(p[0].X - (Map.Width - Map.SideWidth) / 2f)).First();
        // Compared with the same view before the grid went on: pixels on the line got lighter.
        int hits = 0, tries = 0;
        for (int i = 1; i < mid.Length; i++)
        {
            float y = (mid[i - 1].Y + mid[i].Y) / 2, x = (mid[i - 1].X + mid[i].X) / 2;
            if (y < 120 || y > shot.Height - 150 || x < 3 || x > shot.Width - 4) continue;
            tries++;
            bool lighter = false;
            for (int dx = -2; dx <= 2; dx++)
            {
                var c = shot.GetPixel((int)Math.Round(x) + dx, (int)y); var c0 = before.GetPixel((int)Math.Round(x) + dx, (int)y);
                if ((c.R + c.G + c.B) - (c0.R + c0.G + c0.B) > 150) lighter = true;
            }
            if (lighter) hits++;
        }
        Check("mgrs grid", $"lines are drawn on the map ({hits} of {tries} samples on a line are clearly lighter than without the grid)", () => tries > 3 && hits >= tries * 0.6);
        var labels = Map.GridLabels.ToList();
        Check("mgrs grid", $"edge labels drawn ({string.Join(" ", labels.Select(l => l.Text).Take(12))}), all two figures at 1 km, inside the map, none overlapping",
            () => labels.Count >= 5 && labels.All(l => l.Text.Length == 2 && l.Text.All(char.IsDigit))
                  && labels.All(l => l.Rect.Left >= 0 && l.Rect.Right <= Map.Width - Map.SideWidth && l.Rect.Top >= 56 && l.Rect.Bottom <= Map.Height)
                  && !labels.Where((r, i) => labels.Skip(i + 1).Any(q => q.Rect.IntersectsWith(r.Rect))).Any());
        // The label above a line is that line's easting: the one nearest the middle.
        {
            var line = Map.LastGrid.Lines.Where(l => l.Easting && l.Level > 0).OrderBy(l => Math.Abs(Map.View.ToScreen(l.Parts[0][0].Lat, l.Parts[0][0].Lon).X - (Map.Width - Map.SideWidth) / 2f)).First();
            string want = MgrsGrid.EdgeLabel(line.Value, 1000);
            // Where the line crosses the label row.
            var pts = line.Parts[0].Select(q => Map.View.ToScreen(q.Lat, q.Lon)).ToArray();
            float lx = pts.OrderBy(p => Math.Abs(p.Y - 70)).First().X;
            var lab = labels.Where(l => l.Rect.Top < 100).OrderBy(l => Math.Abs(l.Rect.X + l.Rect.Width / 2 - lx)).FirstOrDefault();
            // The grid readout at the map centre shows the same easting figures.
            string centreGrid = Mgrs.FromLatLon(Map.View.CenterLat, Map.View.CenterLon);
            Check("mgrs grid", $"the label over an easting line is its figures ({lab.Text} for easting {line.Value}; centre {centreGrid})",
                () => lab.Text == want && Math.Abs(lab.Rect.X + lab.Rect.Width / 2 - lx) < 4);
        }
        Directory.CreateDirectory(Path.Combine(Out, "guide"));
        Map.View.Zoom = 14.2; Shot("mgrs-grid"); Map.View.Zoom = 15; Repaint();
        Check("mgrs grid", "nothing undrawn with the grid on", () => Fraction(shot, new Rectangle(0, 0, shot.Width, shot.Height), c => Same(c, Color.Magenta)) < 0.001);
        before.Dispose(); shot.Dispose();

        foreach (var (zoom, spacing) in new[] { (18.4, 100.0), (12.0, 10000.0), (8.6, 100000.0), (5.0, 0.0) })
        {
            Map.View.Zoom = zoom; Repaint();
            var g = Map.LastGrid;
            Check("mgrs grid", $"zoom {zoom}: lines every {(spacing == 0 ? "grid zone only" : spacing + " m")} (got {g?.Spacing}), {Map.GridLabels.Count} labels",
                () => g != null && g.Spacing == spacing && Map.GridLabels.Count > 0);
            if (spacing == 100) Check("mgrs grid", "100 m labels have three figures", () => Map.GridLabels.Where(l => l.Rect.Top < 100).All(l => l.Text.Length == 3));
            if (spacing == 100000)
            {
                string sq = Mgrs.FromLatLon(39.853, 25.208).Substring(4, 2);
                Check("mgrs grid", "zoomed out: the 100 km square letters are shown (" + sq + " for Altis)", () => g.Cells.Any(c => c.Text == sq) && Map.GridLabels.Any(l => l.Text == sq));
                Capture("mgrs-grid-100km");
            }
            if (spacing == 0) Check("mgrs grid", "far out: the grid zones are named (35S for Altis)", () => Map.GridLabels.Any(l => l.Text == "35S"));
        }
        Map.View.Zoom = 15; Repaint();

        // Colour, on the Maps page.
        OpenTile("Maps");
        Tap(PanelButton("○ Yellow").Rect); Pump(200);
        Check("mgrs grid", "Maps > MGRS grid > Yellow colours the grid and is saved", () => Map.GridColor.R == 255 && Map.GridColor.B < 100 && Settings.LoadFrom(Cfg.Path).GridColour == "yellow");
        Call(Form, "ClosePanel"); Pump(100); Repaint();
        Capture("mgrs-grid-yellow");
        OpenTile("Maps");
        Tap(PanelButton("○ White").Rect); Pump(200);
        Check("mgrs grid", "and back to White", () => Map.GridColor.ToArgb() == Color.White.ToArgb() && Cfg.GridColour == "white");
        Tap(PanelButton("● MGRS grid lines").Rect); Pump(200);
        Check("mgrs grid", "Maps > MGRS grid lines turns it off", () => !Map.ShowMgrsGrid && !Cfg.MgrsGrid);
        Tap(PanelButton("○ MGRS grid lines").Rect); Pump(200);
        Check("mgrs grid", "and on again", () => Map.ShowMgrsGrid);

        GotoChecks();

        Call(Form, "ClosePanel"); Pump(100);
        TapButton("tool:mgrsgrid");
        Check("mgrs grid", "the top-bar icon turns it off again", () => !Map.ShowMgrsGrid && Map.LastGrid == null && !Settings.LoadFrom(Cfg.Path).MgrsGrid);
        Map.GotoMark = null;
    }

    static void GotoType(string text)
    {
        var field = Map.Side.Items.OfType<FieldItem>().First();
        Tap(field.Rect);
        for (int i = 0; i < 60; i++) Type("\b");
        Type(text + "\r"); Pump(300); Repaint();
    }

    static string GotoMsg => (string)Field(Form, "_gotoMsg");

    static void GotoChecks()
    {
        OpenTile("Go to");
        Check("go to", "Go to tile opens its page with a text box", () => Page == "goto" && Map.Side.Items.OfType<FieldItem>().Any());
        CheckPageRender("goto");

        // A full 10-figure grid near Altis.
        double tla = 39.8612, tlo = 25.2234;
        string grid = Mgrs.FromLatLon(tla, tlo);
        Map.CenterOn(39.0, 25.0); Map.View.Zoom = 9; Map.FollowSelf = true;
        GotoType(grid);
        var m = Map.GotoMark;
        Check("go to", $"a full grid ({grid}) centres the map there, marks it and stops following",
            () => m != null && GeoMath.Distance(tla, tlo, Map.View.CenterLat, Map.View.CenterLon) < 1.5 && !Map.FollowSelf && Page == "goto");
        Check("go to", $"it zooms in close for a 10-figure grid (zoom {Map.View.Zoom:0.0})", () => Map.View.Zoom > 15);
        Check("go to", "the page shows what was found, with its lat/lon and range from me",
            () => Map.Side.Items.OfType<TextItem>().Any(t => t.Text.Contains(m.Text) && t.Text.Contains("From me") && t.Text.Contains("39.86")));
        Capture("goto-10fig");

        // A 4-figure grid (1 km square) without zone or letters: the square nearest own position.
        string digits = grid.Substring(7, 2) + grid.Substring(13, 2);
        GotoType(digits);
        m = Map.GotoMark;
        Check("go to", $"4 figures alone ({digits}) find the 1 km square nearest own position",
            () => m != null && m.Precision == 1000 && GeoMath.Distance(tla, tlo, m.Lat, m.Lon) < 1000 && Map.View.Zoom < 15);
        Repaint(); Capture("goto-4fig");
        Directory.CreateDirectory(Path.Combine(Out, "guide")); Shot("goto");
        // With the 100 km letters.
        string sq = grid.Substring(4, 2) + " " + grid.Substring(7, 3) + " " + grid.Substring(13, 3);
        GotoType(sq);
        Check("go to", $"6 figures with the square letters ({sq})", () => Map.GotoMark != null && Map.GotoMark.Precision == 100 && GeoMath.Distance(tla, tlo, Map.GotoMark.Lat, Map.GotoMark.Lon) < 100);

        GotoType("39.8500, 25.2000");
        Check("go to", "decimal lat/lon", () => Map.GotoMark != null && Math.Abs(Map.View.CenterLat - 39.85) < 1e-6 && Math.Abs(Map.View.CenterLon - 25.2) < 1e-6);
        GotoType("39°51'N 25°12'E");
        Check("go to", "degrees and minutes", () => Math.Abs(Map.View.CenterLat - 39.85) < 1e-6 && Math.Abs(Map.View.CenterLon - 25.2) < 1e-6);

        GotoType("35S AJ 123 456");
        Check("go to", "a wrong grid says why (" + GotoMsg + ")", () => Page == "goto" && (GotoMsg ?? "").Contains("not a 100 km square") && Map.Side.Items.OfType<TextItem>().Any(t => t.Text == GotoMsg));
        GotoType("Nobody here");
        Check("go to", "an unknown name says so", () => (GotoMsg ?? "").Contains("Nothing called"));

        // A callsign opens its details (a fresh contact: Clear contacts ran earlier in the gate).
        Send(Cfg.TeamPort, Ev("T-GOTO", "a-f-G-U-C-I", 39.856, 25.211, "Charlie 3"));
        WaitFor(() => Get("T-GOTO") != null);
        GotoType("charlie 3");
        bool opened = WaitFor(() => { Pump(50); return Page == "details" && Map.SelectedUid == "T-GOTO"; }, 1500);
        Check("go to", $"a callsign opens that contact (any case) (page {Page}, selected {Map.SelectedUid}, message {GotoMsg}, contact {(Get("T-GOTO") != null ? "here" : "missing")})", () => opened);

        // Tap the grid readout to open Go to.
        Call(Form, "ClosePanel"); Pump(100); Repaint();
        Check("go to", "the grid readout (bottom left) is a button", () => Buttons().ContainsKey("goto"));
        TapButton("goto"); Pump(200);
        Check("go to", "tapping the grid readout opens Go to", () => Page == "goto");
        GotoType(grid);
        Tap(PanelButton("Clear").Rect); Pump(200);
        Check("go to", "Clear takes the mark off the map", () => Map.GotoMark == null && Page == "goto");
        Check("go to", "the window still holds only the map (no child windows)", () => Form.Controls.Count == 1 && Map.Controls.Count == 0);
    }
}
