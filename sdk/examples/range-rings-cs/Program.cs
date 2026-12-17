// Range rings: the TABTAK Plugin SDK example, in C# (MIT licence).
// Shows every kind of thing a plugin can add: a menu tile, a page with text boxes, buttons and a tick box,
// a map layer, right-click entries, a details-page button, a banner, and (with permission) a shared marker.
using System;
using System.Collections.Generic;
using System.Globalization;
using Tabtak.PluginSdk;

static class Program
{
    static Plugin tak;
    static double spacing = 500, centreLat, centreLon;
    static int count = 3;
    static bool labels = true, hasCentre;
    static string centreName = "";

    static void Main()
    {
        using (tak = Plugin.Connect())
        {
            tak.AddTile("rings", "Range rings", glyph: "rangebearing");
            tak.AddContextEntry("here", "Range rings here", target: "map");
            tak.AddContextEntry("on", "Range rings on this", target: "contact");
            tak.AddDetailsButton("on", "Range rings on this", types: "a-h");
            ShowPage();
            Draw();

            tak.TileTapped += id => tak.OpenPage("main");
            tak.Clicked += (page, id) =>
            {
                if (id == "onme")
                {
                    if (tak.Self == null) { tak.Banner("No own position yet: join Arma with ArmaTAK, or right-click the map."); return; }
                    Centre(tak.Self.Lat, tak.Self.Lon, "me");
                }
                else if (id == "clear") { hasCentre = false; Draw(); ShowPage(); }
                else if (id == "share" && hasCentre)
                {
                    tak.SendMarker(centreLat, centreLon, "Rings centre", remarks: $"Range rings: {count} x {spacing} m");
                    tak.Banner("Shared the rings' centre as a marker.");
                }
            };
            tak.FieldChanged += (page, id, value, enter) =>
            {
                if (!double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out double v)) return;
                if (id == "spacing" && v >= 1 && v <= 100000) spacing = v;
                if (id == "count" && v >= 1 && v <= 10) count = (int)v;
                Draw();
                if (enter) ShowPage();
            };
            tak.Checked += (page, id, value) => { labels = value; Draw(); };
            tak.ContextChosen += (id, uid, lat, lon, callsign) => { Centre(lat, lon, callsign ?? "spot"); tak.OpenPage("main"); };
            tak.DetailsButton += (id, uid, lat, lon, callsign) => { Centre(lat, lon, callsign ?? ""); tak.OpenPage("main"); };

            tak.Run();   // until TABTAK closes or the plugin is turned off
        }
    }

    static void Centre(double lat, double lon, string name)
    {
        centreLat = lat; centreLon = lon; centreName = name; hasCentre = true;
        Draw(); ShowPage();
    }

    static void Draw()
    {
        var items = new List<MapItem>();
        if (hasCentre)
        {
            items.Add(MapItem.Point("centre", centreLat, centreLon).Glyph("locate").Color("#ffd040").Size(20));
            for (int i = 1; i <= count; i++)
            {
                double r = spacing * i;
                items.Add(MapItem.Circle("ring" + i, centreLat, centreLon, r, "#ffd040").Width(1.5).Dashed(i % 2 == 0));
                if (labels)
                {
                    var (lat, lon) = Geo.Offset(centreLat, centreLon, 0, r);
                    items.Add(MapItem.Text("label" + i, lat, lon, r < 1000 ? r + " m" : (r / 1000) + " km", "#ffd040").Size(18));
                }
            }
        }
        tak.SetLayer("rings", "Range rings", items);
    }

    static void ShowPage()
    {
        var page = new Page()
            .Text("Rings every set distance around a centre. Right-click (or long-press) the map or a contact to put rings there.")
            .Field("spacing", spacing.ToString(CultureInfo.InvariantCulture), label: "Ring spacing (m)", numeric: true)
            .Field("count", count.ToString(CultureInfo.InvariantCulture), label: "Number of rings (1-10)", numeric: true)
            .Check("labels", "Show distances", labels)
            .Button("onme", "Rings on me", accent: true);
        if (hasCentre)
        {
            page.Text($"Centre: {centreName} {centreLat:0.00000}, {centreLon:0.00000}", "#ffd040")
                .Button("clear", "Clear rings", half: true);
            if (tak.Has(Permissions.CotSend)) page.Button("share", "Share centre as marker", half: true);
        }
        tak.SetPage("main", "Range rings", page);
    }
}
