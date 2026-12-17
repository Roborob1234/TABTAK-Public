using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;

namespace ArmaTakMap
{
    /// <summary>
    /// v0.9.36 (Rob: "My TABTAK only has the DCS and Salkhad imagery, where is the imagery for the other maps?"). The
    /// Maps page lists only the terrain ArmaTAK last reported, and a terrain's maps were fetched from the map list
    /// (terrains.json) only once ArmaTAK reported that terrain, so the 31 other terrains on the map server never showed
    /// until you loaded them in Arma. Maps > "Maps for other terrains…" now lists every terrain on the map list and on
    /// this PC; picking one downloads its map sources if needed and lists its maps. A map picked there stays up until
    /// ArmaTAK reports another terrain (as one picked under Advanced settings).
    /// </summary>
    public partial class MainForm
    {
        Terrain.Catalog _catalog;
        string _catalogErr;
        bool _catalogLoading;
        readonly HashSet<string> _fetchingWorlds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        readonly Dictionary<string, string> _worldNotes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        /// <summary>Fetches the map list in the background; the terrains page is rebuilt when it arrives.</summary>
        void LoadCatalog()
        {
            if (_catalogLoading || string.IsNullOrWhiteSpace(_settings.TerrainCatalog)) return;
            _catalogLoading = true; _catalogErr = null;
            string url = _settings.TerrainCatalog;
            new System.Threading.Thread(() =>
            {
                Terrain.Catalog cat = null; string err = null;
                try { cat = Terrain.FetchCatalog(url); }
                catch (Exception ex) { err = ex.Message; }
                try
                {
                    BeginInvoke((Action)(() =>
                    {
                        _catalogLoading = false;
                        if (cat != null) _catalog = cat;
                        _catalogErr = err;
                        if (err != null) AppLog.Add("Map list " + url + ": " + err);
                        if (_page == "mapsterrains") ShowPageNow("mapsterrains");
                    }));
                }
                catch (InvalidOperationException) { }
            }) { IsBackground = true }.Start();
        }

        /// <summary>Every terrain with maps: on the map list or on this PC, by name.</summary>
        List<KeyValuePair<string, string>> KnownTerrains(List<Tileset> all)
        {
            var d = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var t in _catalog?.Terrains ?? new List<Terrain.CatalogTerrain>())
                if (!string.IsNullOrEmpty(t.World)) d[t.World.ToLowerInvariant()] = string.IsNullOrWhiteSpace(t.Name) ? Terrain.Pretty(t.World) : t.Name;
            foreach (var t in all)
                if (t.World.Length > 0 && !d.ContainsKey(t.World)) d[t.World] = Terrain.Pretty(t.World);
            return d.OrderBy(kv => kv.Value, StringComparer.OrdinalIgnoreCase).ToList();
        }

        void BuildOtherTerrainsPage()
        {
            Side.Title = "Maps for other terrains";
            if (_catalog == null && !_catalogLoading && _catalogErr == null) LoadCatalog();
            var all = AllMaps();
            string world = CurrentWorld;
            Side.Text("Every Arma terrain with maps on the map server or on this PC. Pick one to see its maps. A map picked here stays up until ArmaTAK reports another terrain.", Color.Gray, 12);
            if (_catalogLoading) Side.Text("Loading the map list…", Color.Gray, 12);
            else if (_catalogErr != null)
            {
                Side.Text("Could not reach the map list (" + _catalogErr + "). Only the terrains on this PC are listed.", Color.Orange, 12);
                Side.Button("Try again", () => { LoadCatalog(); ShowPageNow("mapsterrains"); });
            }
            foreach (var kv in KnownTerrains(all))
            {
                string w = kv.Key;
                int n = all.Count(t => Terrain.IsFor(t, w));
                string tag = string.Equals(w, world, StringComparison.OrdinalIgnoreCase) ? "  (in Arma now)" : n > 0 ? "  (" + n + " on this PC)" : "";
                Side.Button(kv.Value + tag, () => OpenTerrainMaps(w));
            }
            Side.Button("< Back to Maps", () => ShowPage("basemap"));
        }

        /// <summary>Shows a terrain's maps, downloading its map sources from the map list first when this PC has none.</summary>
        void OpenTerrainMaps(string world)
        {
            if (!AllMaps().Any(t => Terrain.IsFor(t, world))) FetchTerrain(world);
            ShowPage("mapsterrain:" + world);
        }

        void FetchTerrain(string world)
        {
            if (string.IsNullOrWhiteSpace(_settings.TerrainCatalog) || !_fetchingWorlds.Add(world)) return;
            _worldNotes.Remove(world);
            string url = _settings.TerrainCatalog, dir = Path.Combine(Settings.UserDir, "mapsources");
            new System.Threading.Thread(() =>
            {
                List<string> got = null; string err = null, pretty = null;
                try { got = Terrain.Download(url, world, dir, out pretty); }
                catch (Exception ex) { err = ex.Message; }
                try
                {
                    BeginInvoke((Action)(() =>
                    {
                        _fetchingWorlds.Remove(world);
                        if (got == null || got.Count == 0)
                            _worldNotes[world] = "No maps for " + (pretty ?? Terrain.Pretty(world)) + " on the map list" + (err != null ? " (could not reach it: " + err + ")" : "") + ".";
                        else AppLog.Add("Downloaded " + got.Count + " map sources for " + (pretty ?? world) + ".");
                        if (_page == "mapsterrain:" + world) ShowPageNow(_page);
                    }));
                }
                catch (InvalidOperationException) { }
            }) { IsBackground = true }.Start();
        }

        void BuildTerrainMapsPage(string world)
        {
            string pretty = KnownTerrains(new List<Tileset>()).FirstOrDefault(kv => kv.Key == world).Value ?? Terrain.Pretty(world);
            Side.Title = "Maps: " + pretty;
            var maps = AllMaps().Where(t => Terrain.IsFor(t, world)).OrderBy(t => Terrain.IsSatellite(t) ? 0 : 1).ThenBy(t => t.Name).ToList();
            foreach (var t in maps)
            {
                var tt = t;
                bool current = IsCurrent(t);
                Side.Button((current ? "● " : "○ ") + t.Name, () =>
                {
                    UseMap(tt, true);
                    if (IsCurrent(tt)) { _map.ZoomToImagery(); _dirty = true; Toast("Maps: " + tt.Name + "."); }
                    ShowPageNow("mapsterrain:" + world);
                }, current);
            }
            if (_fetchingWorlds.Contains(world)) Side.Text("Downloading the maps for " + pretty + "…", Color.Gray, 12);
            else if (maps.Count == 0)
            {
                Side.Text(_worldNotes.TryGetValue(world, out var note) ? note : "No maps for " + pretty + " on this PC.", Color.Gray, 12);
                Side.Button("Try again", () => { FetchTerrain(world); ShowPageNow("mapsterrain:" + world); });
            }
            if (maps.Any(IsCurrent)) Side.Button("Zoom to imagery", () => { _map.ZoomToImagery(); _dirty = true; });
            Side.Button("< Other terrains", () => ShowPage("mapsterrains"));
            Side.Button("< Back to Maps", () => ShowPage("basemap"));
        }
    }
}
