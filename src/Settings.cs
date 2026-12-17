using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;

namespace ArmaTakMap
{
    /// <summary>
    /// key=value settings. A settings.ini beside the EXE wins (portable, e.g. shipped in a mod folder);
    /// otherwise %LOCALAPPDATA%\TABTAK\settings.ini.
    /// </summary>
    public class Settings
    {
        public int SelfPort = 4349;
        public int TeamPort = 4242;
        public string ExtraPorts = "";          // comma-separated extra UDP ports
        public bool ListenSaMulticast = false;  // 239.2.3.1:6969, the TAK "SA" group
        public int TileMaxAgeDays = 30;         // cached map tiles older than this are downloaded again (0 = never)
        public int TileCacheMB = 2048;          // the tile cache on disk is trimmed to stay under this
        public string AllowedSources = "";      // other hosts that may send CoT (IPs, comma separated, or "any"); this PC always may
        public string Imagery = "";
        public string ImageryTms = "auto";      // auto | true | false
        /// <summary>Elevation: "terrain" follows the Arma terrain from ElevationFolder (the default since v0.9.1),
        /// "builtin" is the Salkhad DTED inside the EXE, anything else is a file.</summary>
        public string Elevation = "terrain";
        /// <summary>Folder of per-terrain DTED (&lt;worldName&gt;/DTED/..., index.json); empty = "Elevation" beside TABTAK.exe.</summary>
        public string ElevationFolder = "";
        public double Lat = 39.85, Lon = 25.2, Zoom = 10; // Altis per ArmaTAK's calibration, roughly
        public bool Labels = true, Trails = true, ShowList = false, PanPad = true;
        /// <summary>v0.9.31: the layer filter's hidden layers, comma separated (see LayerFilter).</summary>
        public string HiddenLayers = "";
        /// <summary>Tablet pointer drawn by the map: auto, on or off (see MapView.PointerMode).</summary>
        public string Pointer = "auto";
        /// <summary>Range and bearing line from own position to the cursor (top-bar tool), remembered between sessions.</summary>
        public bool RangeBearing = false;
        /// <summary>Where the range and bearing readout goes: corner (bottom left, above the grid readout) or cursor.</summary>
        public string RangeBearingLabel = "corner";
        /// <summary>v0.9.22: bearings and headings shown "true" (default) or "magnetic" (DCS's WMM model, see Magnetic).</summary>
        public string Bearings = "true";
        /// <summary>v0.9.22: date for magnetic declination, YYYY-MM-DD (e.g. the DCS mission date); empty = today.</summary>
        public string MagneticDate = "";

        public static bool TryMagneticDate(string v, out DateTime d)
            => DateTime.TryParseExact((v ?? "").Trim(), "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.AssumeUniversal | System.Globalization.DateTimeStyles.AdjustToUniversal, out d)
               && d.Year >= 1900 && d.Year <= 2100;

        /// <summary>Puts Bearings and MagneticDate into effect.</summary>
        public void ApplyBearings()
        {
            ArmaTakMap.Bearings.UseMagnetic = Bearings == "magnetic";
            Magnetic.ModelDate = TryMagneticDate(MagneticDate, out var d) ? d.AddHours(12) : (DateTime?)null;
        }
        /// <summary>World basemap (Natural Earth) behind the imagery, and the imagery's coverage outline.</summary>
        public bool WorldMap = true, ImageryOutline = true;
        /// <summary>v0.9.33: MGRS grid lines on the map, and their colour (white, black, yellow or cyan).</summary>
        public bool MgrsGrid = false;
        public string GridColour = "white";
        public string Toolbar = "basemap,contacts,chat,marker,shapes,rangebearing,mgrsgrid,labels,trails,fit,network,emergency";
        public static readonly string[] GridColours = { "white", "black", "yellow", "cyan" };
        /// <summary>The last terrain ArmaTAK reported (Arma worldName), and whether the Maps page shows only its maps.</summary>
        public string Terrain = "";
        public bool TerrainMaps = true;
        /// <summary>Where maps for a terrain are found when none is on this PC (terrains.json).</summary>
        public string TerrainCatalog = "https://tiles.clearedhot.ca/armatak/terrains.json";
        /// <summary>Imagery opened under Advanced settings (images, MBTiles, tile folders), offered again later. Separated by |.</summary>
        public string MyMaps = "";
        /// <summary>A map picked under Advanced settings for a terrain it isn't made for (kept until the terrain changes).</summary>
        public string MapPin = "", MapPinTerrain = "";
        /// <summary>Open on the terrain's satellite imagery every time, whatever map was up last (Rob, v0.9.5).</summary>
        public bool StartOnSatellite = true;
        /// <summary>v0.9.35: video player for streams on map items (a pilot's TGP); empty = VLC, else ffplay, else Windows.</summary>
        public string VideoPlayer = "";
        /// <summary>v0.9.25: folder of icon packs (ATAK iconset zips/folders); empty = Iconsets beside TABTAK.exe.</summary>
        public string IconsetFolder = "";
        /// <summary>v0.9.25: draw 2525C symbols from an installed icon pack (when it has them) instead of the built-in ones.</summary>
        public bool IconPackSymbols = true;
        /// <summary>v0.9.28: folder of plugins (one folder each, with a plugin.json); empty = Plugins beside TABTAK.exe.</summary>
        public string PluginFolder = "";
        /// <summary>v0.9.28: only offer plugins whose fingerprint is in plugins-approved.txt beside TABTAK.exe (the unit's list).</summary>
        public bool PluginsApprovedOnly = false;
        /// <summary>v0.9.28: for plugin makers. A plugin that is on stays on when its files change (rebuilds).</summary>
        public bool PluginDevMode = false;
        /// <summary>v0.9.28: program that runs .py plugins; empty = the Python launcher (py -3) on Windows, python3 elsewhere.</summary>
        public string PluginPython = "";
        /// <summary>The last shape drawn with the Shapes tool: circle, rectangle, ellipse, polyline or free.</summary>
        public string Shape = "circle";
        /// <summary>Chat panel: on since v0.7 (ArmaTAK's player chat relay; no cTab needed).</summary>
        public bool Chat = true;
        /// <summary>ArmaTAK's "TAK chat input port": chat and markers sent from here go there (UDP).</summary>
        public string ChatHost = "127.0.0.1";
        public int ChatPort = 17013;
        /// <summary>Name on chat messages and markers sent from here; empty = your callsign from ArmaTAK.</summary>
        public string ChatName = "";
        /// <summary>Connect to the TAK Server with the account ArmaTAK hands out for this player's side or Zeus slot.</summary>
        public bool TakServer = true;
        /// <summary>TAK Server typed in by hand (TAK Server page). Used when ArmaTAK hands out no account; empty = none.</summary>
        public string TakHost = "", TakUser = "", TakPassword = "";
        public int TakEnrollPort = 8446, TakStreamPort = 8089;
        /// <summary>
        /// The BLUFOR TAK Server account built into TABTAK (v0.9.20, Rob): "outside" = use it whenever TABTAK isn't
        /// fed by Arma (plan without joining the Arma server), "always" = also in Arma when ArmaTAK hands out no
        /// account, "off" = never.
        /// </summary>
        public string TakBuiltIn = "outside";
        /// <summary>v0.9.24: GitHub repository (owner/name) that Report a bug opens a new issue on.</summary>
        public string BugReportRepo = BugReport.DefaultRepo;
        /// <summary>v0.9.24 (Rob): true = every marker or shape made here also goes into the side's TAK Data Sync
        /// mission at once; false = it goes out live only, and into the mission when Publish is pressed.</summary>
        public bool AutoPublish = true;
        /// <summary>v0.9.37 (Rob): look for a newer TABTAK at start and once a day (UpdateCheck=), from UpdateUrl=
        /// (a latest.json, or a GitHub releases/latest answer).</summary>
        public bool UpdateCheck = true;
        public string UpdateUrl = ArmaTakMap.UpdateCheck.DefaultUrl;

        public string Path { get; private set; }

        public static string ExeDir => System.IO.Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location);
        public const string AppName = "TABTAK";
        /// <summary>The release number (from the project's Version), e.g. "0.8.3": shown in the title, menu, Settings and hint.</summary>
        public static string AppVersion
        {
            get { var v = typeof(Settings).Assembly.GetName().Version; return v.Build > 0 || v.Revision <= 0 ? v.ToString(3) : v.ToString(4); }
        }
        public static string AppTitle => AppName + " " + AppVersion;
        /// <summary>%LOCALAPPDATA%, or TABTAK_LOCALAPPDATA when set. The release check sets it on Windows so a test run
        /// never touches the real settings, markers or Rabbit Field Tablet entries (Windows ignores the HOME trick Linux uses).</summary>
        public static string LocalAppData
        {
            get { var o = Environment.GetEnvironmentVariable("TABTAK_LOCALAPPDATA"); return string.IsNullOrEmpty(o) ? Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData) : o; }
        }
        public static string UserDir => System.IO.Path.Combine(LocalAppData, AppName);
        /// <summary>Where versions up to 0.6 (named "ArmaTAK Map") kept their files.</summary>
        public static string OldUserDir => System.IO.Path.Combine(LocalAppData, "ArmaTAK CoT Map");

        static string StartupNoteFile => System.IO.Path.Combine(UserDir, "startup-note.txt");

        /// <summary>
        /// Keeps a note for the next time the window opens. The move can happen in a run that shows no window
        /// (TABTAK.exe --register), so the note waits in a file until a window shows it.
        /// </summary>
        public static void AddStartupNote(string note)
        {
            try { Directory.CreateDirectory(UserDir); File.AppendAllText(StartupNoteFile, note.Trim() + " "); } catch { }
        }

        /// <summary>The waiting startup note, or null. It is shown once.</summary>
        public static string TakeStartupNote()
        {
            try
            {
                if (!File.Exists(StartupNoteFile)) return null;
                string note = File.ReadAllText(StartupNoteFile).Trim();
                File.Delete(StartupNoteFile);
                return note.Length == 0 ? null : note;
            }
            catch { return null; }
        }

        /// <summary>
        /// One-time move from the old "ArmaTAK CoT Map" folder: settings (with paths that pointed into the old
        /// folder rewritten), your markers, map sources and data packages are copied, and the tile cache is moved.
        /// The old folder and the old EXE are left alone. Returns a note for the user, or null when nothing was done.
        /// </summary>
        public static string MigrateFromOldName()
        {
            try
            {
                string oldDir = OldUserDir, newDir = UserDir;
                if (!Directory.Exists(oldDir) || File.Exists(System.IO.Path.Combine(newDir, "settings.ini"))
                    || File.Exists(System.IO.Path.Combine(newDir, "migrated.txt"))) return null;
                Directory.CreateDirectory(newDir);
                var done = new List<string>();
                string oldIni = System.IO.Path.Combine(oldDir, "settings.ini");
                if (File.Exists(oldIni))
                {
                    var text = File.ReadAllText(oldIni);
                    int i;
                    while ((i = text.IndexOf(oldDir, StringComparison.OrdinalIgnoreCase)) >= 0)
                        text = text.Substring(0, i) + newDir + text.Substring(i + oldDir.Length);
                    File.WriteAllText(System.IO.Path.Combine(newDir, "settings.ini"), text.Replace("# ArmaTAK CoT Map settings", "# " + AppName + " settings"));
                    done.Add("settings");
                }
                string oldMarkers = System.IO.Path.Combine(oldDir, "mymarkers.cot");
                if (File.Exists(oldMarkers)) { if (!File.Exists(System.IO.Path.Combine(newDir, "mymarkers.cot"))) File.Copy(oldMarkers, System.IO.Path.Combine(newDir, "mymarkers.cot")); done.Add("your markers"); }
                foreach (var sub in new[] { "mapsources", "datapackages" })
                {
                    string from = System.IO.Path.Combine(oldDir, sub);
                    if (!Directory.Exists(from)) continue;
                    foreach (var f in Directory.GetFiles(from, "*", SearchOption.AllDirectories))
                    {
                        string to = System.IO.Path.Combine(newDir, sub, f.Substring(from.Length).TrimStart('\\', '/'));
                        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(to));
                        if (!File.Exists(to)) File.Copy(f, to);
                    }
                    done.Add(sub == "mapsources" ? "map sources" : "data packages");
                }
                string oldCache = System.IO.Path.Combine(oldDir, "tilecache"), newCache = System.IO.Path.Combine(newDir, "tilecache");
                if (Directory.Exists(oldCache) && !Directory.Exists(newCache))
                {
                    try { Directory.Move(oldCache, newCache); done.Add("tile cache"); } catch { /* in use: tiles download again */ }
                }
                File.WriteAllText(System.IO.Path.Combine(newDir, "migrated.txt"),
                    "Copied from " + oldDir + " on " + DateTime.Now.ToString("yyyy-MM-dd HH:mm") + ": " + string.Join(", ", done) + "\r\n" +
                    "The old folder and ArmaTakMap.exe were left in place. Delete them once " + AppName + " works.\r\n");
                if (done.Count == 0) return null;
                string note = "Moved over from ArmaTAK Map: " + string.Join(", ", done) + ".";
                AddStartupNote(note);
                return note;
            }
            catch { return null; }
        }

        public static Settings Load()
        {
            string portable = System.IO.Path.Combine(ExeDir, "settings.ini");
            string user = System.IO.Path.Combine(UserDir, "settings.ini");
            return LoadFrom(File.Exists(portable) ? portable : user);
        }

        public static Settings LoadFrom(string path)
        {
            var s = new Settings { Path = path };
            if (!File.Exists(s.Path)) return s;
            var d = File.ReadAllLines(s.Path)
                .Select(l => l.Trim()).Where(l => l.Length > 0 && !l.StartsWith("#") && !l.StartsWith(";") && l.Contains("="))
                .Select(l => l.Split(new[] { '=' }, 2))
                .GroupBy(p => p[0].Trim(), StringComparer.OrdinalIgnoreCase)
                .ToDictionary(gp => gp.Key, gp => gp.Last()[1].Trim(), StringComparer.OrdinalIgnoreCase);
            int I(string k, int def) => d.TryGetValue(k, out var v) && int.TryParse(v, out int r) ? r : def;
            double Dv(string k, double def) => d.TryGetValue(k, out var v) && double.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out double r) ? r : def;
            bool B(string k, bool def) => d.TryGetValue(k, out var v) ? v.Equals("true", StringComparison.OrdinalIgnoreCase) || v == "1" : def;
            string Str(string k, string def) => d.TryGetValue(k, out var v) ? v : def;
            s.SelfPort = I("SelfPort", s.SelfPort);
            s.TeamPort = I("TeamPort", s.TeamPort);
            s.ExtraPorts = Str("ExtraPorts", s.ExtraPorts);
            s.AllowedSources = Str("AllowedSources", s.AllowedSources).Trim();
            s.TileMaxAgeDays = Math.Max(0, I("TileMaxAgeDays", s.TileMaxAgeDays)); s.TileCacheMB = Math.Max(0, I("TileCacheMB", s.TileCacheMB));
            s.ListenSaMulticast = B("ListenSaMulticast", s.ListenSaMulticast);
            s.Imagery = Environment.ExpandEnvironmentVariables(Str("Imagery", s.Imagery));
            s.ImageryTms = Str("ImageryTms", s.ImageryTms);
            s.Elevation = Environment.ExpandEnvironmentVariables(Str("Elevation", s.Elevation));
            s.ElevationFolder = Environment.ExpandEnvironmentVariables(Str("ElevationFolder", s.ElevationFolder));
            s.Lat = Dv("Lat", s.Lat); s.Lon = Dv("Lon", s.Lon); s.Zoom = Dv("Zoom", s.Zoom);
            s.Labels = B("Labels", s.Labels); s.Trails = B("Trails", s.Trails); s.ShowList = B("ShowList", s.ShowList);
            s.PanPad = B("PanPad", s.PanPad); s.HiddenLayers = Str("HiddenLayers", s.HiddenLayers).Trim();
            s.Pointer = Str("Pointer", s.Pointer).Trim().ToLowerInvariant();
            if (s.Pointer != "on" && s.Pointer != "off") s.Pointer = "auto";
            s.Toolbar = Str("Toolbar", s.Toolbar);
            s.RangeBearing = B("RangeBearing", s.RangeBearing);
            s.Terrain = Str("Terrain", s.Terrain).Trim().ToLowerInvariant(); s.TerrainMaps = B("TerrainMaps", s.TerrainMaps);
            s.TerrainCatalog = Str("TerrainCatalog", s.TerrainCatalog).Trim(); s.MyMaps = Str("MyMaps", s.MyMaps);
            s.MapPin = Str("MapPin", s.MapPin); s.MapPinTerrain = Str("MapPinTerrain", s.MapPinTerrain);
            s.StartOnSatellite = B("StartOnSatellite", s.StartOnSatellite);
            s.VideoPlayer = Str("VideoPlayer", s.VideoPlayer).Trim();
            s.IconsetFolder = Environment.ExpandEnvironmentVariables(Str("IconsetFolder", s.IconsetFolder)).Trim();
            s.IconPackSymbols = B("IconPackSymbols", s.IconPackSymbols);
            s.PluginFolder = Environment.ExpandEnvironmentVariables(Str("PluginFolder", s.PluginFolder)).Trim();
            s.PluginsApprovedOnly = B("PluginsApprovedOnly", s.PluginsApprovedOnly);
            s.PluginDevMode = B("PluginDevMode", s.PluginDevMode);
            s.PluginPython = Environment.ExpandEnvironmentVariables(Str("PluginPython", s.PluginPython)).Trim();
            s.Shape = Str("Shape", s.Shape).Trim().ToLowerInvariant();
            if (!new[] { "circle", "rectangle", "ellipse", "polyline", "free" }.Contains(s.Shape)) s.Shape = "circle";
            s.WorldMap = B("WorldMap", s.WorldMap); s.ImageryOutline = B("ImageryOutline", s.ImageryOutline);
            s.MgrsGrid = B("MgrsGrid", s.MgrsGrid);
            s.GridColour = Str("GridColour", s.GridColour).Trim().ToLowerInvariant();
            if (!GridColours.Contains(s.GridColour)) s.GridColour = "white";
            s.RangeBearingLabel = Str("RangeBearingLabel", s.RangeBearingLabel).Trim().ToLowerInvariant() == "cursor" ? "cursor" : "corner";
            s.Bearings = Str("Bearings", s.Bearings).Trim().ToLowerInvariant() == "magnetic" ? "magnetic" : "true";
            s.MagneticDate = Str("MagneticDate", s.MagneticDate).Trim();
            if (s.MagneticDate.Length > 0 && !TryMagneticDate(s.MagneticDate, out _)) s.MagneticDate = "";
            s.ApplyBearings();
            s.ChatHost = Str("ChatHost", s.ChatHost); s.ChatPort = I("ChatPort", s.ChatPort); s.ChatName = Str("ChatName", s.ChatName); s.Chat = B("Chat", s.Chat);
            s.TakServer = B("TakServer", s.TakServer);
            s.TakHost = Str("TakHost", s.TakHost).Trim(); s.TakUser = Str("TakUser", s.TakUser).Trim(); s.TakPassword = Str("TakPassword", s.TakPassword);
            s.TakEnrollPort = I("TakEnrollPort", s.TakEnrollPort); s.TakStreamPort = I("TakStreamPort", s.TakStreamPort);
            s.TakBuiltIn = Str("TakBuiltIn", s.TakBuiltIn).Trim().ToLowerInvariant();
            if (!new[] { "outside", "always", "off" }.Contains(s.TakBuiltIn)) s.TakBuiltIn = "outside";
            s.BugReportRepo = Str("BugReportRepo", s.BugReportRepo).Trim();
            s.AutoPublish = B("AutoPublish", s.AutoPublish);
            s.UpdateCheck = B("UpdateCheck", s.UpdateCheck);
            s.UpdateUrl = Str("UpdateUrl", s.UpdateUrl).Trim();
            if (!ArmaTakMap.UpdateCheck.SafeSource(s.UpdateUrl)) s.UpdateUrl = ArmaTakMap.UpdateCheck.DefaultUrl;
            if (!BugReport.ValidRepo(s.BugReportRepo)) s.BugReportRepo = BugReport.DefaultRepo;
            // v0.6 added chat and markers: put them on a top bar saved by an older version once.
            if (I("SettingsVersion", 0) < 6)
                foreach (var id in new[] { "marker" })
                    if (!s.Toolbar.Split(',').Contains(id)) s.Toolbar = s.Toolbar.Length == 0 ? id : s.Toolbar + "," + id;
            // v0.7: chat works without cTab (ArmaTAK's player chat relay), so turn it on once for older settings.
            if (I("SettingsVersion", 0) < 7)
            {
                s.Chat = true;
                if (!s.Toolbar.Split(',').Contains("chat")) s.Toolbar = s.Toolbar.Length == 0 ? "chat" : "chat," + s.Toolbar;
            }
            // v0.8.4 added range and bearing: put it on a top bar saved by an older version once.
            if (I("SettingsVersion", 0) < 8 && !s.Toolbar.Split(',').Contains("rangebearing"))
            {
                var t = s.Toolbar.Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries).ToList();
                int at = t.IndexOf("marker"); t.Insert(at >= 0 ? at + 1 : t.Count, "rangebearing");
                s.Toolbar = string.Join(",", t);
            }
            // v0.8.8: Salkhad DTED is built in and the default elevation (Rob); older settings with none get it once.
            if (I("SettingsVersion", 0) < 9 && string.IsNullOrWhiteSpace(s.Elevation)) s.Elevation = "builtin";
            // v0.8.8 added shapes: put them on a top bar saved by an older version once, after Drop marker.
            if (I("SettingsVersion", 0) < 9 && !s.Toolbar.Split(',').Contains("shapes"))
            {
                var t = s.Toolbar.Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries).ToList();
                int at = t.IndexOf("marker"); t.Insert(at >= 0 ? at + 1 : t.Count, "shapes");
                s.Toolbar = string.Join(",", t);
            }
            // v0.9.1: elevation follows the terrain (Rob); settings still on the built-in Salkhad DTED move to it once.
            // On Salkhad, with no elevation folder, it is the same built-in DTED.
            if (I("SettingsVersion", 0) < 10 && s.Elevation == "builtin") s.Elevation = "terrain";
            // v0.9.32 added the emergency / TIC alert: put it on a top bar saved by an older version once, last (the
            // last tool is drawn next to the menu button, so a narrow window never hides it).
            if (I("SettingsVersion", 0) < 11 && !s.Toolbar.Split(',').Contains("emergency"))
                s.Toolbar = s.Toolbar.Trim().Length == 0 ? "emergency" : s.Toolbar.TrimEnd(',') + ",emergency";
            // v0.9.33 added the MGRS grid toggle: put it on a top bar saved by an older version once, after Range & bearing.
            if (I("SettingsVersion", 0) < 12 && !s.Toolbar.Split(',').Contains("mgrsgrid"))
            {
                var t = s.Toolbar.Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries).ToList();
                int at = t.IndexOf("rangebearing");
                at = at >= 0 ? at + 1 : t.IndexOf("emergency") >= 0 ? t.IndexOf("emergency") : t.Count;   // Emergency stays last
                t.Insert(at, "mgrsgrid");
                s.Toolbar = string.Join(",", t);
            }
            return s;
        }

        public void Save()
        {
            try
            {
                Directory.CreateDirectory(System.IO.Path.GetDirectoryName(Path));
                var inv = CultureInfo.InvariantCulture;
                // A value with a line break (e.g. a terrain name from the network) must not add lines (security review S1).
                File.WriteAllLines(Path, OneLineEach(new[]
                {
                    "# " + AppName + " settings",
                    "SettingsVersion=12",
                    "# UDP port ArmaTAK sends your own position to (Connect to EUD > Network GNSS Port)",
                    "SelfPort=" + SelfPort,
                    "# UDP port ArmaTAK sends team members and map markers to (Connect to EUD > CoT Port)",
                    "TeamPort=" + TeamPort,
                    "ExtraPorts=" + ExtraPorts,
                    "# Other computers allowed to send CoT here (IP addresses, comma separated, or any). This PC always may.",
                    "AllowedSources=" + AllowedSources,
                    "# Map tiles: download cached tiles again after this many days (0 = never), and keep the cache under this many MB",
                    "TileMaxAgeDays=" + TileMaxAgeDays,
                    "TileCacheMB=" + TileCacheMB,
                    "ListenSaMulticast=" + (ListenSaMulticast ? "true" : "false"),
                    "# Basemap: a tile folder ({z}/{x}/{y}.png) or a georeferenced image (GeoTIFF, or PNG/JPG + world file)",
                    "Imagery=" + Imagery,
                    "ImageryTms=" + ImageryTms,
                    "# Elevation: terrain (follow the Arma terrain from ElevationFolder), builtin (Salkhad DTED in the EXE),",
                    "# a DTED (.dt0/.dt1/.dt2), GeoTIFF or ESRI ASCII grid (.asc) file; empty = none",
                    "Elevation=" + Elevation,
                    "# Folder with one sub-folder of DTED per terrain (worldName), e.g. C:\\TABTAK\\Elevation; empty = Elevation beside TABTAK.exe",
                    "ElevationFolder=" + ElevationFolder,
                    "Lat=" + Lat.ToString("0.000000", inv),
                    "Lon=" + Lon.ToString("0.000000", inv),
                    "Zoom=" + Zoom.ToString("0.00", inv),
                    "Labels=" + Labels.ToString().ToLowerInvariant(),
                    "Trails=" + Trails.ToString().ToLowerInvariant(),
                    "ShowList=" + ShowList.ToString().ToLowerInvariant(),
                    "PanPad=" + PanPad.ToString().ToLowerInvariant(),
                    "# Layer filter: what is hidden from the map, comma separated (friendly, hostile, neutral, unknown, players, units, mine,",
                    "# markers, drawings, arma, api, api:<mod>, spi, plugin:<plugin>/<layer>); empty = everything shown",
                    "HiddenLayers=" + HiddenLayers,
                    "# World map (Natural Earth) behind the imagery, and the outline of the imagery's coverage",
                    "WorldMap=" + WorldMap.ToString().ToLowerInvariant(),
                    "ImageryOutline=" + ImageryOutline.ToString().ToLowerInvariant(),
                    "# MGRS grid lines on the map (true/false) and their colour: white, black, yellow or cyan",
                    "MgrsGrid=" + MgrsGrid.ToString().ToLowerInvariant(),
                    "GridColour=" + GridColour,
                    "# Pointer drawn by the map inside the tablet (its own pointer is hidden behind Windows apps): auto, on or off",
                    "Pointer=" + Pointer,
                    "# Range and bearing from your position to the cursor (top-bar tool)",
                    "RangeBearing=" + RangeBearing.ToString().ToLowerInvariant(),
                    "# Where its readout goes: corner (bottom left, above the grid readout) or cursor",
                    "RangeBearingLabel=" + RangeBearingLabel,
                    "# Bearings and headings: true or magnetic (NOAA WMM picked by date, the same way DCS World does)",
                    "Bearings=" + Bearings,
                    "# Date for magnetic declination, YYYY-MM-DD (e.g. the DCS mission date); empty = today",
                    "MagneticDate=" + MagneticDate,
                    "# Terrain last reported by ArmaTAK (Arma worldName). TerrainMaps=true lists only the maps made for it.",
                    "Terrain=" + Terrain,
                    "TerrainMaps=" + TerrainMaps.ToString().ToLowerInvariant(),
                    "# Catalog of maps per terrain, downloaded when this PC has none for the terrain",
                    "TerrainCatalog=" + TerrainCatalog,
                    "# Imagery opened under Maps > Advanced settings, and a map picked there for another terrain",
                    "MyMaps=" + MyMaps,
                    "MapPin=" + MapPin,
                    "MapPinTerrain=" + MapPinTerrain,
                    "# Open on the terrain's satellite imagery every time (false = open on the map that was up last)",
                    "StartOnSatellite=" + (StartOnSatellite ? "true" : "false"),
                    "# Video player for streams on map items, e.g. a pilot's TGP (full path to vlc.exe or ffplay.exe); empty = VLC if installed, else ffplay, else Windows' own",
                    "VideoPlayer=" + VideoPlayer,
                    "# Icon packs (ATAK iconset .zip files or folders, e.g. the GPL-3 icon pack from ATAK-CIV); empty = Iconsets beside TABTAK.exe",
                    "IconsetFolder=" + IconsetFolder,
                    "# Draw 2525C symbols from an installed icon pack instead of the built-in ones",
                    "IconPackSymbols=" + (IconPackSymbols ? "true" : "false"),
                    "# Plugins (one folder each with a plugin.json; turned on one by one under Settings > Plugins); empty = Plugins beside TABTAK.exe",
                    "PluginFolder=" + PluginFolder,
                    "# Only offer plugins listed in plugins-approved.txt beside TABTAK.exe (the unit's vetted list)",
                    "PluginsApprovedOnly=" + (PluginsApprovedOnly ? "true" : "false"),
                    "# For plugin makers: a plugin that is on stays on when its files change",
                    "PluginDevMode=" + (PluginDevMode ? "true" : "false"),
                    "# Program that runs .py plugins; empty = py -3 on Windows",
                    "PluginPython=" + PluginPython,
                    "# The last shape drawn with the Shapes tool: circle, rectangle, ellipse, polyline or free",
                    "Shape=" + Shape,
                    "# Tools on the top bar, left to right: basemap, contacts, chat, marker, shapes, rangebearing, import, labels, trails, elevation, fit, network, settings, tablet, clear, pan",
                    "Toolbar=" + Toolbar,
                    "# Chat and markers go to ArmaTAK's TAK chat input port (Addon Options > ArmaTAK, default 17013)",
                    "ChatHost=" + ChatHost,
                    "ChatPort=" + ChatPort,
                    "ChatName=" + ChatName,
                    "# Chat panel (players' tablets and EUDs, through ArmaTAK's player chat relay or the TAK Server)",
                    "Chat=" + (Chat ? "true" : "false"),
                    "# Connect to the TAK Server with the account ArmaTAK gives this player's side or Zeus slot; while connected, markers and chat go through the TAK Server",
                    "TakServer=" + (TakServer ? "true" : "false"),
                    "# A TAK Server typed in on the TAK Server page (used when ArmaTAK gives no account)",
                    "TakHost=" + TakHost,
                    "TakEnrollPort=" + TakEnrollPort,
                    "TakStreamPort=" + TakStreamPort,
                    "TakUser=" + TakUser,
                    "TakPassword=" + TakPassword,
                    "# Built-in BLUFOR TAK Server account: outside = when not in Arma (plan without joining), always = also in Arma when ArmaTAK gives no account, off = never",
                    "TakBuiltIn=" + TakBuiltIn,
                    "# Report a bug opens a new issue on this GitHub repository (owner/name)",
                    "BugReportRepo=" + BugReportRepo,
                    "# Markers and shapes made here go into the TAK Server's Data Sync mission at once (true), or only with Publish (false)",
                    "AutoPublish=" + (AutoPublish ? "true" : "false"),
                    "# Look for a newer TABTAK at start and once a day (only tells you; nothing is downloaded)",
                    "UpdateCheck=" + (UpdateCheck ? "true" : "false"),
                    "UpdateUrl=" + UpdateUrl,
                }));
            }
            catch { /* read-only folder: keep running with in-memory settings */ }
        }

        static IEnumerable<string> OneLineEach(IEnumerable<string> lines)
            => lines.Select(l => l == null ? "" : l.Replace("\r", " ").Replace("\n", " "));

        public string[] AllowedSourceList()
            => (AllowedSources ?? "").Split(new[] { ',', ';', ' ' }, StringSplitOptions.RemoveEmptyEntries);

        public IEnumerable<int> ExtraPortList()
            => ExtraPorts.Split(new[] { ',', ';', ' ' }, StringSplitOptions.RemoveEmptyEntries)
                .Select(p => int.TryParse(p, out int v) ? v : 0).Where(v => v > 0 && v < 65536);
    }

    /// <summary>Registers this EXE as a Rabbit Field Tablet app (a JSON manifest in the tablet's personal Applications folder).</summary>
    /// <summary>
    /// Registers this EXE as a Rabbit Field Tablet app: Applications\tabtak.json in the tablet's documented
    /// manifest form. Found on Rob's PC: the tablet uses the file name as the app id and ignores ids with a
    /// hyphen (the old "armatak-cot-map.json" never showed), and a second entry for the same EXE made the
    /// tablet report "Executable not found on this PC". So there is exactly one entry, with a plain id.
    /// </summary>
    public static class FieldTablet
    {
        public static string ManifestDir => System.IO.Path.Combine(
            Settings.LocalAppData, "Rabbit Field Tablet", "Applications");

        /// <summary>The tablet only launches personal apps from the entries its own "Add Windows app"
        /// writes: custom_ + 24 lowercase hex digits. Other ids (tabtak.json) are listed but not launched,
        /// and ids with a hyphen (armatak-cot-map.json) are ignored.</summary>
        public const string Prefix = "custom_";

        public static bool IsTabletId(string fileName) =>
            Regex.IsMatch(fileName ?? "", "^custom_[0-9a-f]{24}\\.json$");

        static string Exe(string json) => Regex.Match(json ?? "", "\"executable\"\\s*:\\s*\"([^\"]*)\"").Groups[1].Value;
        static IEnumerable<string> Manifests() => Directory.Exists(ManifestDir) ? Directory.GetFiles(ManifestDir, "*.json") : new string[0];
        static string Read(string f) { try { return File.ReadAllText(f); } catch { return ""; } }
        static string FileName(string p) => p.Substring(p.LastIndexOfAny(new[] { '\\', '/' }) + 1);
        static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

        /// <summary>What Register would do: the entry to keep or write, and the files to delete.
        /// Only entries whose executable is this EXE's file name are ever touched.</summary>
        public class Plan { public string Keep; public bool Write; public bool Create; public List<string> Delete = new List<string>(); }

        public static Plan Check(string exe)
        {
            var plan = new Plan();
            string exeName = FileName(exe);
            var ours = new List<string>();
            foreach (var f in Manifests())
            {
                if (!Same(Exe(Read(f)), exeName)) continue;          // another app's entry: leave it alone
                if (IsTabletId(FileName(f))) ours.Add(f);
                else plan.Delete.Add(f);                              // e.g. v0.8's tabtak.json: listed but never launched
            }
            // Reuse the newest tablet entry for this EXE (keeps its id and App Library install); one entry only.
            ours = ours.OrderByDescending(f => File.GetLastWriteTimeUtc(f)).ToList();
            if (ours.Count > 0) { plan.Keep = ours[0]; plan.Delete.AddRange(ours.Skip(1)); plan.Write = Read(plan.Keep) != ManifestJson(exe); }
            else { plan.Keep = System.IO.Path.Combine(ManifestDir, NewId() + ".json"); plan.Create = plan.Write = true; }
            return plan;
        }

        static string NewId()
        {
            var b = new byte[12];
            using (var r = System.Security.Cryptography.RandomNumberGenerator.Create()) r.GetBytes(b);
            return Prefix + string.Concat(b.Select(x => x.ToString("x2")));
        }

        /// <summary>The tablet's own format: one line, every key, nulls for unset values.</summary>
        public static string ManifestJson(string exePath)
        {
            string Esc(string v) => v.Replace("\\", "\\\\").Replace("\"", "\\\"");
            return "{\"name\":\"" + Settings.AppName + "\",\"executable\":\"" + Esc(FileName(exePath)) +
                "\",\"locations\":[\"" + Esc(exePath) + "\"],\"arguments\":null,\"windowClass\":null,\"packageFamily\":null," +
                "\"reuseExisting\":null,\"sharedInput\":null,\"shellOpen\":null}";
        }

        public static string Register() => Register(Assembly.GetExecutingAssembly().Location);

        public static string Register(string exe)
        {
            Directory.CreateDirectory(ManifestDir);
            var plan = Check(exe);
            foreach (var f in plan.Delete)
                try { File.Delete(f); } catch { }
            if (plan.Write)
                File.WriteAllText(plan.Keep, ManifestJson(exe), new UTF8Encoding(false));
            return plan.Keep;
        }
    }
}
