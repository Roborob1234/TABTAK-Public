using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;

namespace ArmaTakMap
{
    /// <summary>
    /// ATAK-style layout: the map fills the window, pinned tools sit along the top, and the menu
    /// button opens a side panel with every tool plus the tool pages (contacts, basemaps, settings ...).
    /// </summary>
    public partial class MainForm : Form
    {
        readonly Settings _settings;
        readonly TrackStore _store = new TrackStore();
        readonly List<UdpFeed> _feeds = new List<UdpFeed>();
        readonly MapView _map = new MapView();
        readonly Timer _timer = new Timer { Interval = 250 };
        readonly List<ToolDef> _tools = new List<ToolDef>();
        int _drawnVersion = -1;
        volatile bool _dirty = true;
        string _page;                 // which side-panel page is showing, or null when closed
        bool _editToolbar;
        Action _refreshPage;          // refreshes the visible page on the timer
        float _dpi = 1f;

        static readonly Color PanelBg = SidePanel.PanelBg;
        SidePanel Side => _map.Side;

        /// <summary>The TABTAK icon (all sizes, 16-256) for the title bar and taskbar; the EXE carries the same
        /// file as its Win32 icon for Explorer and the Field Tablet desktop.</summary>
        internal static Icon AppIcon()
        {
            try
            {
                using (var s = typeof(MainForm).Assembly.GetManifestResourceStream("ArmaTakMap.tabtak.ico"))
                    return s == null ? null : new Icon(s);
            }
            catch { return null; }
        }

        public MainForm(Settings settings)
        {
            _settings = settings;
            Text = Settings.AppTitle;
            Icon = AppIcon() ?? Icon;
            Width = 1100; Height = 760;
            MinimumSize = new Size(420, 320);
            BackColor = PanelBg;
            KeyPreview = true;
            using (var g = CreateGraphics()) _dpi = g.DpiX / 96f;

            _map.Dock = DockStyle.None;
            _map.Store = _store;
            _map.View.CenterLat = settings.Lat; _map.View.CenterLon = settings.Lon; _map.View.Zoom = settings.Zoom;
            _map.ShowLabels = settings.Labels; _map.ShowTrails = settings.Trails; _map.ShowPanPad = settings.PanPad; _map.PointerMode = settings.Pointer; _map.ShowRangeBearing = settings.RangeBearing; _map.RbLabelPlace = settings.RangeBearingLabel;
            // v0.9.25: icon packs (separate downloads with their own licences) from the Iconsets folder.
            Iconsets.UseSymbols = settings.IconPackSymbols;
            Iconsets.Load(Iconsets.Folder(settings));
            LayerFilter.Load(settings.HiddenLayers);   // v0.9.31
            _map.ShowWorld = settings.WorldMap; _map.ShowImageryOutline = settings.ImageryOutline;
            _map.ShowMgrsGrid = settings.MgrsGrid; _map.GridColor = GridColourOf(settings.GridColour);
            _map.GotoClicked += () => ShowPage("goto");   // v0.9.33: tap the grid readout to type a grid
            _map.Tag = $"{settings.SelfPort} / CoT port {settings.TeamPort}";
            // Rob: always open locked to self. The map centres on the first own-position fix and follows it;
            // panning unlocks, the locate button locks again.
            _map.FollowSelf = true;
            // Tile cache: re-fetch tiles older than TileMaxAgeDays, and keep the disk cache under TileCacheMB.
            OnlineTileLayer.MaxAgeDays = settings.TileMaxAgeDays;
            long cacheBytes = (long)settings.TileCacheMB << 20;
            new System.Threading.Thread(() => TileCache.TrimDisk(Path.Combine(Settings.UserDir, "tilecache"), cacheBytes)) { IsBackground = true, Priority = System.Threading.ThreadPriority.BelowNormal }.Start();
            _map.MenuClicked += () => { if (_page == null) ShowPage("menu"); else ClosePanel(); };
            _map.FilterClicked += () => ShowPage("layers");
            _map.SelectionChanged += () =>
            {
                _dirty = true;
                if (_map.SelectedUid != null) ShowPage("details");
                else if (_page == "details") ClosePanel();
            };

            // Rob (v0.9.15): right-click (or long press) on a hostile offers the 9-line.
            _map.ContextItems = ev => VideoContextItems(ev).Concat(NineLineContextItems(ev) ?? new List<(string Label, Action Run)>()).Concat(PluginContactItems(ev)).ToList();
            Side.Back = () => { if (_page == "menu") { if (_editToolbar) { _editToolbar = false; ShowPage("menu"); } else ClosePanel(); } else ShowPage("menu"); };
            Side.Close = ClosePanel;
            Controls.Add(_map);

            DefineTools();
            ApplyToolbar();

            _store.Changed += () => _dirty = true;
            // Marker relay: our own markers keep their "mine" status when copies come back from ArmaTAK, and a delete
            // made on another of this player's devices removes them here and from mymarkers.cot.
            _store.OwnPackage = MinePackage;
            _store.OwnDeleted += uid => { if (IsHandleCreated) BeginInvoke((Action)(() => { SaveMarkers(); if (_map.SelectedUid == uid) _map.Select(null); _dirty = true; })); else SaveMarkers(); };
            _store.Chat.Received += OnChatReceived;
            InitEmergency();
            _tak = new TakServerLink(_store, Path.Combine(Settings.UserDir, "takserver"));
            _tak.ClientUid = () => _store.SelfUid ?? ("TABTAK-" + Environment.MachineName);
            _store.TakServerAccount += ev => { _armaAccount = TakServerProfile.FromEvent(ev); _armaAccountAt = DateTime.UtcNow; UseTakServer(); };
            _timer.Tick += OnTick;
            AllowDrop = true;
            _map.AllowDrop = true;
            DragEventHandler enter = (s, e) => e.Effect = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
            DragEventHandler drop = (s, e) => { if (e.Data.GetData(DataFormats.FileDrop) is string[] files) AskImport(files); };
            DragEnter += enter; DragDrop += drop;
            _map.DragEnter += enter; _map.DragDrop += drop;
            Load += OnLoad;
            Load += (s, e) => UseTakServer();
            FormClosing += OnClosing;
            Resize += (s, e) => LayoutChildren();
        }

        int Px(float v) => (int)Math.Round(v * _dpi);

        /// <summary>Shows a message box. The release checks swap this out so nothing modal blocks them.</summary>
        public static Action<IWin32Window, string, string> Notifier =
            (owner, text, title) => MessageBox.Show(owner, text, title, MessageBoxButtons.OK, MessageBoxIcon.Information);

        void Notify(string text, string title) { AppLog.Info("Message box \"" + title + "\": " + text); Notifier(this, text, title); }

        /// <summary>
        /// Places the map and side panel from the window's real client size. Field Tablet re-parents and
        /// resizes this window from outside; docking alone has been seen to leave the map at an old width.
        /// </summary>
        void LayoutChildren()
        {
            var cs = ClientRectangle;
            if (cs.Width <= 0 || cs.Height <= 0) return;
            if (_map.Bounds != cs) _map.Bounds = cs;
            _map.Invalidate();
        }

        protected override void OnLayout(LayoutEventArgs e)
        {
            base.OnLayout(e);
            LayoutChildren();
        }

        protected override void WndProc(ref Message m)
        {
            base.WndProc(ref m);
            const int WM_SIZE = 0x0005, WM_WINDOWPOSCHANGED = 0x0047, WM_DPICHANGED = 0x02E0, WM_PARENTNOTIFY = 0x0210;
            if (m.Msg == WM_SIZE || m.Msg == WM_WINDOWPOSCHANGED || m.Msg == WM_DPICHANGED || m.Msg == WM_PARENTNOTIFY)
                if (IsHandleCreated && !IsDisposed) BeginInvoke((Action)LayoutChildren);
        }

        // ---------- tools ----------

        void DefineTools()
        {
            void T(string id, string name, string glyph, Action run, Func<bool> active = null)
                => _tools.Add(new ToolDef { Id = id, Name = name, Glyph = glyph, Run = run, IsActive = active });
            T("basemap", "Maps", "layers", () => TogglePage("basemap"), () => _page == "basemap");
            T("contacts", "Contacts", "contacts", () => TogglePage("contacts"), () => _page == "contacts");
            if (_settings.Chat)
            {
                T("chat", "Chat", "chat", () => TogglePage("chat"), () => _page == "chat" || (_page ?? "").StartsWith("conv:"));
                _tools.Last().Badge = () => _store.Chat.Unread;
            }
            T("marker", "Drop marker", "marker", StartPlacing, () => _map.PlaceAt != null);
            T("shapes", "Shapes", "shapes", ToggleShapes, () => _map.Drawing != null);
            T("nineline", "9-line", "nineline", OpenNineLineTool, () => (_page ?? "").StartsWith("nineline"));
            T("medevac", "MEDEVAC", "medevac", OpenMedevacTool, () => (_page ?? "").StartsWith("medevac"));
            T("rangebearing", "Range & bearing", "rangebearing", () =>
            {
                _map.ShowRangeBearing = !_map.ShowRangeBearing;
                _settings.RangeBearing = _map.ShowRangeBearing; _settings.RangeBearingLabel = _map.RbLabelPlace; _settings.Save();   // remembered even if TABTAK is killed with Arma
                _dirty = true;
            }, () => _map.ShowRangeBearing);
            T("mgrsgrid", "MGRS grid", "grid", ToggleGrid, () => _map.ShowMgrsGrid);
            T("goto", "Go to", "goto", () => TogglePage("goto"), () => _page == "goto");
            T("labels", "Labels", "labels", () => { _map.ShowLabels = !_map.ShowLabels; _dirty = true; }, () => _map.ShowLabels);
            T("trails", "Trails", "trails", () => { _map.ShowTrails = !_map.ShowTrails; _dirty = true; }, () => _map.ShowTrails);
            T("layers", "Layer filter", "filter", () => TogglePage("layers"), () => _page == "layers" || LayerFilter.Hidden.Count > 0);
            T("import", "Data packages", "import", () => TogglePage("packages"), () => _page == "packages");
            T("elevation", "Elevation", "elevation", OpenElevation);
            T("fit", "Show all", "fit", () => { _map.FollowSelf = false; _map.FitAll(); });
            T("network", "Network", "network", () => TogglePage("network"), () => _page == "network");
            T("takserver", "TAK Server", "takserver", () => TogglePage("takserver"), () => _page == "takserver");
            T("settings", "Settings", "settings", () => TogglePage("settings"), () => _page == "settings");
            T("bugreport", "Report a bug", "bug", OpenBugReport, () => _page == "bugreport" || _page == "bugreport-done");
            T("radios", "Radios", "radios", () => TogglePage("radios"), () => _page == "radios" || _page == "harris" || _page == "harris-ch" || _page == "waverelay" || _page == "waverelay-mesh");
            T("emergency", "Emergency", "emergency", () => TogglePage("emergency"), () => _sos != null);
            T("tablet", "Field Tablet", "tablet", RegisterTablet);
            T("clear", "Clear contacts", "clear", () => { _store.Clear(); _map.Select(null); });
            T("pan", "Pan buttons", "pan", () => { _map.ShowPanPad = !_map.ShowPanPad; _dirty = true; }, () => _map.ShowPanPad);
        }

        List<string> Pinned => _settings.Toolbar.Split(new[] { ',', ' ' }, StringSplitOptions.RemoveEmptyEntries)
            .Where(id => _tools.Any(t => t.Id == id)).Distinct().ToList();

        void ApplyToolbar()
        {
            _map.TopTools = Pinned.Select(id => _tools.First(t => t.Id == id)).ToList();
            _map.Invalidate();
        }

        void TogglePin(string id)
        {
            var list = Pinned;
            if (list.Contains(id)) list.Remove(id); else list.Add(id);
            _settings.Toolbar = string.Join(",", list);
            ApplyToolbar();
        }

        // ---------- side panel (drawn by the map control, see SidePanel.cs) ----------

        void TogglePage(string page)
        {
            if (_page == page) ClosePanel(); else ShowPage(page);
        }

        void ClosePanel()
        {
            _page = null;
            _refreshPage = null;
            _editToolbar = false;
            _builtPage = null;    // a page opened again starts at the top (the menu has 19 tiles and scrolls since v0.9.15)
            Side.Open = false;
            Side.Clear();
            if (_map.SelectedUid != null) { _map.SelectedUid = null; }
            _map.Invalidate();
        }

        /// <summary>
        /// Shows a side-panel page. Deferred to the next message so the tap that asked for it has
        /// finished before the page's items are replaced.
        /// </summary>
        void ShowPage(string page)
        {
            _page = page;
            if (IsHandleCreated) BeginInvoke((Action)(() => { if (_page == page) ShowPageNow(page); }));
            else ShowPageNow(page);
        }

        string _builtPage;
        bool _stickToLatest = true, _forceLatest;

        void ShowPageNow(string page)
        {
            _page = page;
            _refreshPage = null;
            // A conversation stays at the newest message unless the user has scrolled up to read.
            _stickToLatest = _builtPage != page || Side.AtBottom || _forceLatest;
            _forceLatest = false;
            if (_builtPage != page) Side.Scroll = 0;
            _builtPage = page;
            Side.Clear();
            switch (page)
            {
                case "menu": BuildMenuPage(); break;
                case "contacts": BuildContactsPage(); break;
                case "basemap": BuildBasemapPage(); break;
                case "network": BuildNetworkPage(); break;
                case "takserver": BuildTakServerPage(); break;
                case "settings": BuildSettingsPage(); break;
                case "bugreport": BuildBugReportPage(); break;
                case "bugreport-done": BuildBugReportDonePage(); break;
                case "bearings": BuildBearingsPage(); break;
                case "goto": BuildGotoPage(); break;
                case "layers": BuildLayerFilterPage(); break;
                case "iconpacks": BuildIconPacksPage(); break;
                case "details": BuildDetailsPage(); break;
                case "chat": BuildChatPage(); break;
                case "emergency": BuildEmergencyPage(); break;
                default: if (page.StartsWith("conv:")) BuildConversationPage(page.Substring(5)); else if (page.StartsWith("emergency-confirm:")) BuildEmergencyConfirmPage(page.Substring(18)); else if (page.StartsWith("mapsterrain:")) BuildTerrainMapsPage(page.Substring(12)); else if (page.StartsWith("medevac-zmist:")) BuildMedevacZMistPage(int.TryParse(page.Substring(14), out int zi) ? zi : -1); else BuildPluginPages(page); break;
                case "packages": BuildPackagesPage(); break;
                case "import-choice": BuildImportChoicePage(); break;
                case "shapes": BuildShapesPage(); break;
                case "mapsadvanced": BuildMapsAdvancedPage(); break;
                case "mapsterrains": BuildOtherTerrainsPage(); break;
                case "update": BuildUpdatePage(); break;
                case "radios": BuildRadiosPage(); break;
                case "harris": BuildHarrisPage(); break;
                case "harris-ch": BuildHarrisChannelsPage(); break;
                case "waverelay": BuildWaveRelayPage(); break;
                case "waverelay-mesh": BuildWaveRelayMeshPage(); break;
                case "nineline": BuildNineLinePage(); break;
                case "nineline-mark": BuildNineLineMarkPage(); break;
                case "nineline-munition": BuildNineLineMunitionPage(); break;
                case "medevac": BuildMedevacPage(); break;
            }
            if (page != "details" && _map.SelectedUid != null) { _map.SelectedUid = null; }
            Side.Open = true;
            _map.Invalidate();
        }

        void BuildMenuPage()
        {
            Side.Title = _editToolbar ? "Choose top-bar tools" : "Tools";
            var pinned = Pinned;
            var grid = Side.Add(new TilesItem());
            foreach (var t in _tools)
            {
                string id = t.Id;
                grid.Tiles.Add(new Tile
                {
                    Name = t.Name, Glyph = t.Glyph, On = t.IsActive?.Invoke() ?? false,
                    Outlined = _editToolbar && pinned.Contains(id),
                    OnClick = () =>
                    {
                        if (_editToolbar) { TogglePin(id); ShowPage("menu"); return; }
                        _tools.First(x => x.Id == id).Run();
                        if (_page == "menu") ShowPage("menu"); // refresh toggle states
                    },
                });
            }
            AddPluginTiles(grid);   // v0.9.28: tiles added by plugins (not pinnable to the top bar)
            Side.Text(_editToolbar
                ? "Tap a tool to add it to the top bar or take it off. Tools with a green border are on the top bar."
                : "Tools not on the top bar are always here.");
            Side.Button(_editToolbar ? "Done" : "Edit top bar…", () => { _editToolbar = !_editToolbar; ShowPage("menu"); }, _editToolbar);
            Side.Text(Settings.AppTitle, Color.Gray, 12);
        }

        void BuildContactsPage()
        {
            Side.Title = "Contacts";
            var table = Side.Add(new TableItem
            {
                Columns = new[] { "Callsign", "Type", "Dist", "Age" }, Weights = new[] { 34f, 34f, 18f, 14f },
                Empty = "No one to message yet. Players show up here when their ArmaTAK has player chat on, and so do ATAK and WinTAK devices on the network.",
            });
            _refreshPage = () => FillContacts(table);
            FillContacts(table);
        }

        void OpenTrack(string uid)
        {
            var t = _store.Snapshot().FirstOrDefault(x => x.Event.Uid == uid);
            if (t == null) return;
            _map.FollowSelf = false;
            _map.CenterOn(t.Event.Lat, t.Event.Lon);
            _map.Select(uid);
        }

        void FillContacts(TableItem table)
        {
            var self = _store.Self?.Event;
            // Rob (v0.9.2): only the other CoT endpoints you can message: players' tablets, ATAK and WinTAK. AI units,
            // hostiles, markers and drawings stay on the map but not in this list.
            var tracks = _store.Snapshot().Where(t => IsContact(t.Event)).OrderBy(t => t.Event.DisplayName).ToList();
            table.Rows.Clear();
            foreach (var tr in tracks)
            {
                var t = tr.Event;
                string dist = self != null && self.Uid != t.Uid ? GeoMath.FormatDistance(GeoMath.Distance(self.Lat, self.Lon, t.Lat, t.Lon)) : "";
                string type = MapView.Describe(t.Type);
                int bracket = type.IndexOf("  [");
                if (bracket > 0) type = type.Substring(0, bracket);
                string uid = t.Uid;
                table.Rows.Add(new TableRow
                {
                    Cells = new[] { t.DisplayName, type, dist, $"{(DateTime.UtcNow - tr.ReceivedUtc).TotalSeconds:0}s" },
                    Color = Color.Gainsboro,
                    OnClick = () => OpenTrack(uid),
                });
            }
        }

        /// <summary>Another TAK endpoint: a unit with a chat endpoint (ArmaTAK gives one to players), not hostile, not us.</summary>
        bool IsContact(CotEvent e) => !string.IsNullOrEmpty(e.Endpoint) && e.Uid != _store.SelfUid && e.Type.StartsWith("a-")
                                      && e.Affiliation != 'h' && e.Affiliation != 's' && e.Affiliation != 'j' && e.Affiliation != 'k' && !e.IsDrawing;

        void BuildDetailsPage()
        {
            var t = _store.Snapshot().FirstOrDefault(x => x.Event.Uid == _map.SelectedUid);
            if (t == null) { ShowPage("menu"); return; }
            Side.Title = t.Event.DisplayName;
            bool nineLine = t.Event.NineLine != null;
            bool medevac = t.Event.Medevac != null;
            if (nineLine) AddNineLineDetails(t);   // Rob (v0.9.15): a CAS 9-line on its target
            else if (medevac) AddMedevacDetails(t);   // Rob (v0.9.34): a MEDEVAC / CASEVAC request
            else if (t.Package == MinePackage) AddMarkerTopButtons(t.Event);   // Rob (v0.8.8): Move and Publish first, side by side
            else if (t.Event.IsSpi)
            {
                // Rob (v0.8.11): mark the laser spot, like ATAK. Uses where the SPI is now.
                string spiUid = t.Event.Uid;
                Side.Button("Drop marker here", () =>
                {
                    var now = _store.Snapshot().FirstOrDefault(x => x.Event.Uid == spiUid)?.Event ?? t.Event;
                    DropMarker(now.Lat, now.Lon, now.Hae);
                }, true);
            }
            if (t.Event.Video != null) AddVideoButtons(t.Event);   // Rob (v0.9.35): a pilot's TGP stream on their icon
            var text = Side.Text("", Color.Gainsboro, 14);
            string uid = t.Event.Uid;
            Side.Button("Centre on map", () =>
            {
                var tt = _store.Snapshot().FirstOrDefault(x => x.Event.Uid == uid);
                if (tt != null) { _map.FollowSelf = false; _map.CenterOn(tt.Event.Lat, tt.Event.Lon); }
            });
            if (!nineLine && t.Package != MinePackage && uid != _store.SelfUid && (t.Event.Type.StartsWith("a-h") || t.Event.IsSpi || t.Event.Type.StartsWith("b-m-p-s-m")) && !t.Event.IsDrawing)
                Side.Button("9-line on this…", () => { var tt = _store.Snapshot().FirstOrDefault(x => x.Event.Uid == uid)?.Event ?? t.Event; NewNineLine(tt); ShowPage("nineline"); });
            if (nineLine && t.Package == MinePackage)
            {
                var ev9 = t.Event;
                Side.Button("Delete 9-line from all maps", () => DeleteNineLine(ev9));
            }
            else if (medevac && t.Package == MinePackage)
            {
                var evm = t.Event;
                Side.Button("Delete request from all maps", () => DeleteMarker(evm));
            }
            else if (t.Package == MinePackage) { Side.Button("9-line on this…", () => { NewNineLine(t.Event); ShowPage("nineline"); }); AddMarkerEditor(t.Event); }
            else if (_settings.Chat && t.Package == null && uid != _store.SelfUid && t.Event.Type.StartsWith("a-f") && !t.Event.IsDrawing)
            {
                string name = t.Event.DisplayName;
                Side.Button("Message " + name + "…", () => { _store.Chat.SetTitle(uid, name); ShowPage("conv:" + uid); }, true);
            }
            if (t.Package == null && uid != _store.SelfUid && !t.Event.IsLive)
            {
                // Rob (v0.9.23): marks from others no longer go stale, so a leftover one can be taken off this map by hand.
                Side.Button("Remove from this map", () => { _store.Remove(uid); _map.Select(null); _dirty = true; ShowPage("menu"); });
                Side.Text("Marks stay until their owner deletes them. This removes it here only; it comes back if its owner sends it again.", Color.Gray, 12);
            }
            AddPluginDetailButtons(t.Event);   // v0.9.28: plugins' buttons
            _refreshPage = () =>
            {
                var tt = _store.Snapshot().FirstOrDefault(x => x.Event.Uid == uid);
                text.Text = tt == null ? "No longer on the map." : string.Join("\n", _map.DetailLines(tt, _store.Self?.Event));
            };
            _refreshPage();
        }

        // ---------- maps per terrain (v0.8.9) ----------

        List<Tileset> AllMaps() => Terrain.All(MapSourceDirs, _settings.MyMaps.Split(new[] { '|' }, StringSplitOptions.RemoveEmptyEntries));
        /// <summary>The terrain ArmaTAK reports, or the last one it reported.</summary>
        string CurrentWorld => _store.World ?? (_settings.Terrain.Length > 0 ? _settings.Terrain : null);
        string _appliedWorld;
        bool _downloading;
        string _terrainNote;

        bool IsCurrent(Tileset t) => string.Equals(t.Path, _settings.Imagery, StringComparison.OrdinalIgnoreCase);

        void UseMap(Tileset t, bool pin)
        {
            if (!TryLoadImagery(t.Path, false)) return;
            _settings.Imagery = t.Path;
            // A map picked for another terrain stays until the terrain changes.
            if (pin && CurrentWorld != null && !Terrain.IsFor(t, CurrentWorld)) { _settings.MapPin = t.Path; _settings.MapPinTerrain = CurrentWorld; }
            else { _settings.MapPin = ""; _settings.MapPinTerrain = ""; }
            _settings.Save();
        }

        /// <summary>
        /// Rob (v0.9.5): TABTAK opens on satellite imagery: the Sat map for the last terrain ArmaTAK reported (or for the
        /// terrain of the map that was up, or any Sat map when no terrain is known yet). Returns true when it put one up.
        /// Off with StartOnSatellite=false; nothing changes when there is no satellite map for the terrain.
        /// </summary>
        bool OpenOnSatellite()
        {
            if (!_settings.StartOnSatellite) return false;
            var all = AllMaps();
            string world = CurrentWorld ?? all.FirstOrDefault(IsCurrent)?.World;
            if (string.IsNullOrEmpty(world)) world = null;
            var sat = Terrain.Satellite(all, world, _settings.Imagery);
            if (sat == null) return false;
            if (!TryLoadImagery(sat.Path, true)) return false;
            _settings.Imagery = sat.Path; _settings.MapPin = ""; _settings.MapPinTerrain = "";
            _settings.Save();
            return true;
        }

        /// <summary>ArmaTAK said which terrain is loaded: show a map made for it (Rob, v0.8.9).</summary>
        void FollowTerrain(string world)
        {
            if (world != _appliedWorld) AppLog.Info("Terrain: " + world + (world != _settings.Terrain ? " (was " + (_settings.Terrain.Length > 0 ? _settings.Terrain : "none") + ")" : ""));
            _appliedWorld = world;
            bool changed = world != _settings.Terrain;
            _settings.Terrain = world;
            if (changed || (_settings.MapPinTerrain.Length > 0 && _settings.MapPinTerrain != world)) { _settings.MapPin = ""; _settings.MapPinTerrain = ""; }
            _settings.Save();
            FollowElevation(false);
            if (!_settings.TerrainMaps || _settings.MapPin.Length > 0) return;
            var all = AllMaps();
            var cur = all.FirstOrDefault(IsCurrent);
            if (cur != null && Terrain.IsFor(cur, world)) { _terrainNote = null; return; }
            var best = Terrain.Best(all, world);
            if (best != null) { UseMap(best, false); _terrainNote = null; Toast("Maps: " + best.Name + " for " + Terrain.Pretty(world) + "."); return; }
            ShowNoMap(world);
            DownloadTerrainMaps(world);
        }

        // Elevation that follows the terrain (Rob, v0.9.1): one terrain's DTED from the elevation folder at a time.
        string _elevKey, _elevNote;
        DateTime _elevChecked;
        TerrainElevation.Entry _elevEntry;

        /// <summary>
        /// In Elevation=terrain mode, loads the DTED for the terrain ArmaTAK names; with no name (older ArmaTAK), the
        /// terrain whose bounds hold our position. Salkhad, or nothing known yet, uses the built-in Salkhad DTED. A
        /// terrain with no DTED in the folder gets no elevation: another terrain's heights would be wrong.
        /// </summary>
        void FollowElevation(bool force)
        {
            if (_settings.Elevation != TerrainElevation.Mode) return;
            string root = TerrainElevation.Root(_settings);
            var list = TerrainElevation.Index(root);
            string world = CurrentWorld;
            var e = TerrainElevation.ForWorld(list, world);
            if (e == null && world == null && _store.Self?.Event is CotEvent me) e = TerrainElevation.ForPosition(list, me.Lat, me.Lon);
            string key = e != null ? "dted:" + e.Dir : world == null || world == "salkhad" ? "builtin" : "none:" + world;
            if (!force && key == _elevKey) return;
            _elevKey = key; _elevEntry = e; _elevNote = null;
            if (e != null)
            {
                _elevNote = "Loading " + e.Name + " elevation…";
                var entry = e;
                System.Threading.Tasks.Task.Run(() =>
                {
                    ReliefLayer layer = null; string err = null;
                    try { layer = new ReliefLayer(TerrainElevation.Load(entry), entry.Name + " DTED"); }
                    catch (Exception ex) { err = ex.Message; }
                    void Done()
                    {
                        if (_elevKey != key) { layer?.Dispose(); return; }   // the terrain changed meanwhile
                        if (layer != null) { SetRelief(layer); _elevNote = null; }
                        else { SetRelief(null); _elevNote = "Could not load the " + entry.Name + " elevation: " + err; }
                        if (_page == "basemap") ShowPage("basemap");
                    }
                    if (IsHandleCreated && !IsDisposed) BeginInvoke((Action)Done); else Done();
                });
            }
            else if (key == "builtin" && ElevationGrid.HasBuiltIn) TryLoadElevation(ElevationGrid.BuiltIn, true);
            else { SetRelief(null); _elevNote = "No elevation for " + Terrain.Pretty(world) + " in " + root + "."; }
        }

        void SetRelief(ReliefLayer layer)
        {
            foreach (var old in _map.Layers.OfType<ReliefLayer>().ToList()) { _map.Layers.Remove(old); old.Dispose(); }
            if (layer != null) _map.Layers.Add(layer);
            _map.Elevation = layer?.Grid;
            _dirty = true;
        }

        void UseElevation(string value)
        {
            _settings.Elevation = value; _settings.Save();
            if (value == TerrainElevation.Mode) FollowElevation(true);
            else { _elevKey = null; _elevNote = null; TryLoadElevation(value, false); }
        }

        void ShowNoMap(string world)
        {
            // Imagery made for another terrain would be in the wrong place: only the world map stays.
            var cur = AllMaps().FirstOrDefault(IsCurrent);
            if (_settings.Imagery.Length > 0 && (cur == null || !Terrain.IsFor(cur, world)))
            {
                foreach (var l in _map.Layers.Where(l => !(l is ReliefLayer)).ToList()) { _map.Layers.Remove(l); l.Dispose(); }
                _settings.Imagery = ""; _settings.Save();
            }
            _terrainNote = "No maps for " + Terrain.Pretty(world) + " on this PC yet.";
            _dirty = true;
            if (_page == "basemap") ShowPageNow("basemap");
        }

        void Toast(string text) { AppLog.Add(text); _map.Toast = text; _map.ToastUntil = DateTime.UtcNow.AddSeconds(8); _map.ToastClicked = null; _map.Invalidate(); }

        /// <summary>Fetches the maps for a terrain from the catalog (terrains.json) in the background.</summary>
        void DownloadTerrainMaps(string world)
        {
            if (_downloading || string.IsNullOrWhiteSpace(_settings.TerrainCatalog)) return;
            _downloading = true;
            _terrainNote = "Looking for maps for " + Terrain.Pretty(world) + "…";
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
                        _downloading = false;
                        if (world != CurrentWorld) return;
                        if (got != null && got.Count > 0)
                        {
                            var best = Terrain.Best(AllMaps(), world);
                            if (best != null && _settings.TerrainMaps && _settings.MapPin.Length == 0) UseMap(best, false);
                            _terrainNote = null;
                            Toast("Downloaded " + got.Count + " map" + (got.Count == 1 ? "" : "s") + " for " + (pretty ?? Terrain.Pretty(world)) + ".");
                        }
                        else _terrainNote = "No maps for " + Terrain.Pretty(world) + " yet" + (err != null ? " (could not reach the map list: " + err + ")" : "") + ". The world map is shown.";
                        _dirty = true;
                        if (_page == "basemap") ShowPageNow("basemap");
                    }));
                }
                catch (InvalidOperationException) { }
            }) { IsBackground = true }.Start();
        }

        void AddMyMap(string path)
        {
            var list = _settings.MyMaps.Split(new[] { '|' }, StringSplitOptions.RemoveEmptyEntries).ToList();
            if (!list.Contains(path, StringComparer.OrdinalIgnoreCase)) list.Add(path);
            _settings.MyMaps = string.Join("|", list);
            _settings.Save();
        }

        void BuildBasemapPage()
        {
            Side.Title = "Maps";
            string world = CurrentWorld;
            var all = AllMaps();
            bool filter = _settings.TerrainMaps && world != null;
            Side.Heading(filter ? "Maps for " + Terrain.Pretty(world) : "Maps");
            if (world == null) Side.Text("Waiting for ArmaTAK to say which terrain is loaded. All maps are listed until then.", Color.Gray, 12);
            var shown = filter ? all.Where(t => Terrain.IsFor(t, world) || IsCurrent(t)).ToList() : all;
            foreach (var t in shown)
            {
                var tt = t;
                bool current = IsCurrent(t);
                string tag = filter && !Terrain.IsFor(t, world) ? "  (picked in Advanced)" : !filter && t.World.Length > 0 ? "  (" + Terrain.Pretty(t.World) + ")" : "";
                Side.Button((current ? "● " : "○ ") + t.Name + tag, () => { UseMap(tt, false); ShowPage("basemap"); }, current);
            }
            if (shown.Count == 0)
                Side.Text(_terrainNote ?? (filter ? "No maps for " + Terrain.Pretty(world) + " on this PC yet." : "No maps yet. Add one under Advanced settings."));
            else if (_terrainNote != null) Side.Text(_terrainNote, Color.Gray, 12);
            if (filter && !all.Any(t => Terrain.IsFor(t, world)))
                Side.Button("Look for maps for " + Terrain.Pretty(world), () => { DownloadTerrainMaps(world); ShowPage("basemap"); });
            Side.Button("Maps for other terrains…", () => ShowPage("mapsterrains"));
            var img = _map.Layers.FirstOrDefault(l => !(l is ReliefLayer));
            if (img != null)
                Side.Button("Zoom to imagery", () => { _map.ZoomToImagery(); _dirty = true; });
            Side.Button((_settings.StartOnSatellite ? "● " : "○ ") + "Open on satellite imagery", () =>
            {
                _settings.StartOnSatellite = !_settings.StartOnSatellite; _settings.Save(); ShowPage("basemap");
            }, _settings.StartOnSatellite);

            Side.Heading("Elevation");
            var dem = _map.Layers.OfType<ReliefLayer>().FirstOrDefault();
            Side.Text(dem == null ? (_elevNote ?? "None loaded.") : $"{dem.Name}: {Units.Ft(dem.Grid.Min)} to {Units.FtMsl(dem.Grid.Max)}");
            if (dem != null && _elevNote != null) Side.Text(_elevNote, Color.Gray, 12);
            bool follow = _settings.Elevation == TerrainElevation.Mode;
            Side.Button((follow ? "● " : "○ ") + "Follow the terrain", () => { UseElevation(TerrainElevation.Mode); ShowPage("basemap"); }, follow);
            if (follow)
            {
                int n = TerrainElevation.Index(TerrainElevation.Root(_settings)).Count;
                Side.Text(n == 0 ? "No terrain elevation in " + TerrainElevation.Root(_settings) + (ElevationGrid.HasBuiltIn ? ": the built-in Salkhad DTED is used" : "") + ". Put the per-terrain DTED there, or choose its folder under Advanced settings."
                                 : $"DTED for {n} terrains in {TerrainElevation.Root(_settings)}. TABTAK loads the one for the terrain ArmaTAK reports.", Color.Gray, 12);
            }
            if (_settings.Elevation != ElevationGrid.BuiltIn && ElevationGrid.HasBuiltIn)
                Side.Button("Use built-in Salkhad DTED", () => { UseElevation(ElevationGrid.BuiltIn); ShowPage("basemap"); });

            Side.Heading("World map");
            Side.Button((_map.ShowWorld ? "● " : "○ ") + "World map behind the imagery", () =>
            {
                _map.ShowWorld = !_map.ShowWorld; _settings.WorldMap = _map.ShowWorld; _settings.Save(); _dirty = true; ShowPage("basemap");
            }, _map.ShowWorld);
            Side.Button((_map.ShowImageryOutline ? "● " : "○ ") + "Outline of the imagery", () =>
            {
                _map.ShowImageryOutline = !_map.ShowImageryOutline; _settings.ImageryOutline = _map.ShowImageryOutline; _settings.Save(); _dirty = true; ShowPage("basemap");
            }, _map.ShowImageryOutline);
            Side.Text("Land, borders and place names from Natural Earth (public domain), built in and offline. It fills in wherever the imagery has no tiles.", Color.Gray, 12);

            // v0.9.33: MGRS grid lines and their colour.
            Side.Heading("MGRS grid");
            Side.Button((_map.ShowMgrsGrid ? "● " : "○ ") + "MGRS grid lines", () => { ToggleGrid(); ShowPage("basemap"); }, _map.ShowMgrsGrid);
            foreach (var col in Settings.GridColours)
            {
                string c = col;
                Side.Button((_settings.GridColour == c ? "● " : "○ ") + char.ToUpperInvariant(c[0]) + c.Substring(1), () =>
                {
                    _settings.GridColour = c; _map.GridColor = GridColourOf(c); _settings.Save(); _dirty = true; ShowPage("basemap");
                }, _settings.GridColour == c, half: true);
            }
            Side.Text("Lines every 100 km, 10 km, 1 km or 100 m, the finest that fits as you zoom. Eastings are labelled along the top, northings down the right edge, and each 100 km square's letters sit in its middle when zoomed out.", Color.Gray, 12);
            Side.Button("Go to a grid…", () => ShowPage("goto"));
            Side.Button("Advanced settings…", () => ShowPage("mapsadvanced"));
        }

        /// <summary>Rob (v0.8.9): import your own imagery, tilesets and XMLs, and pick any map on this PC.</summary>
        void BuildMapsAdvancedPage()
        {
            Side.Title = "Maps: advanced";
            string world = CurrentWorld;
            Side.Heading("All maps on this PC");
            if (world != null) Side.Text("Picking a map made for another terrain keeps it until the terrain changes.", Color.Gray, 12);
            var all = AllMaps();
            foreach (var t in all)
            {
                var tt = t;
                bool current = IsCurrent(t);
                string tag = t.World.Length > 0 ? "  (" + Terrain.Pretty(t.World) + ")" : "";
                Side.Button((current ? "● " : "○ ") + t.Name + tag, () => { UseMap(tt, true); ShowPageNow("mapsadvanced"); }, current);
            }
            if (all.Count == 0) Side.Text("None yet.");
            Side.Button((_settings.TerrainMaps ? "● " : "○ ") + "Show only the maps for the terrain ArmaTAK reports", () =>
            {
                _settings.TerrainMaps = !_settings.TerrainMaps; _settings.Save();
                if (_settings.TerrainMaps && CurrentWorld != null) FollowTerrain(CurrentWorld);
                ShowPageNow("mapsadvanced");
            }, _settings.TerrainMaps);

            Side.Heading("Add your own");
            Side.Button("+ Add online map source (XML)…", () => { AddMapSource(); ShowPage("mapsadvanced"); });
            Side.Button("Open georeferenced image…", () => { OpenImagery(); ShowPage("mapsadvanced"); });
            Side.Button("Open MBTiles file…", () => { OpenMbTiles(); ShowPage("mapsadvanced"); });
            Side.Button("Open tile folder…", () => { OpenTileFolder(); ShowPage("mapsadvanced"); });
            Side.Button("Open elevation…", () => { OpenElevation(); ShowPage("mapsadvanced"); });
            Side.Button("Choose elevation folder (DTED per terrain)…", () => { ChooseElevationFolder(); ShowPage("mapsadvanced"); });
            Side.Text("Name a map <terrain>_<layer> (for example altis_Sat.xml or Salkhad_Topo.mbtiles) and it is shown automatically on that terrain. The terrain is Arma's worldName, which ArmaTAK sends.", Color.Gray, 12);

            Side.Heading("More");
            // v0.9.10: the DCS-derived maps (DCS Syria, Salkhad + DCS) are served only to TABTAK's client certificate.
            Side.Text(ClientCert.Describe() + " DCS maps need it.", Color.Gray, 12);
            Side.Button("Remove basemap and elevation", () => { ClearLayers(); ShowPage("mapsadvanced"); });
            Side.Button("Show map sources folder", () =>
            {
                string d = Path.Combine(Settings.UserDir, "mapsources");
                Directory.CreateDirectory(d);
                System.Diagnostics.Process.Start("explorer.exe", "\"" + d + "\"");
            });
            Side.Button("< Back to Maps", () => ShowPage("basemap"));
        }

        /// <summary>
        /// v0.9.22 (Rob: "apply magnetic declination and have mag headings, use the DCS magnetic variations"): range and
        /// bearing, course on contacts and own position, From me and Lased by in degrees true or magnetic.
        /// </summary>
        void BuildBearingsPage()
        {
            Side.Title = "Bearings";
            Side.Heading("Show bearings and headings in");
            Side.Button((Bearings.UseMagnetic ? "○ " : "● ") + "True (°T)", () => { SetBearings(false); ShowPageNow("bearings"); }, !Bearings.UseMagnetic);
            Side.Button((Bearings.UseMagnetic ? "● " : "○ ") + "Magnetic (°M), like the DCS cockpits", () => { SetBearings(true); ShowPageNow("bearings"); }, Bearings.UseMagnetic);
            Side.Text("Range & bearing, course on your own position and on contacts, and From me / Lased by on details pages. Arrows on the map still point along the true heading.", Color.Gray, 12);

            Side.Heading("Magnetic date (YYYY-MM-DD, empty = today)");
            var date = Side.Add(new FieldItem { Value = _settings.MagneticDate, FreeText = true, WidthFraction = 0.6f });
            Side.Button("Apply date", () =>
            {
                string v = date.Value.Trim();
                if (v.Length > 0 && !Settings.TryMagneticDate(v, out _)) { Notify("Type the date as YYYY-MM-DD, for example 2016-06-21, or leave it empty for today.", "Magnetic date"); return; }
                _settings.MagneticDate = v; _settings.ApplyBearings(); _settings.Save();
                _dirty = true; ShowPage("bearings");
            }, true);
            Side.Text("Set it to the DCS mission date so TABTAK's magnetic bearings match DCS. DCS picks the NOAA World Magnetic Model for the date (1985, 1990 … 2025) the same way TABTAK does.", Color.Gray, 12);

            double lat = _store.Self?.Event.Lat ?? _map.View.CenterLat, lon = _store.Self?.Event.Lon ?? _map.View.CenterLon;
            Side.Heading(_store.Self != null ? "At your position" : "At the map centre");
            Side.Text("Declination " + Bearings.DeclinationText(lat, lon) + "  (" + Magnetic.ModelName() + ", " + Magnetic.Now.ToString("yyyy-MM-dd") + ")", Color.White, 13);
            Side.Text("Magnetic = true − declination (east is +). The 9-line is always magnetic, ATAK-MIL's format, and uses this same date.", Color.Gray, 12);
            Side.Button("< Back to Settings", () => ShowPage("settings"));
        }

        void SetBearings(bool magnetic)
        {
            _settings.Bearings = magnetic ? "magnetic" : "true";
            _settings.ApplyBearings(); _settings.Save();
            _dirty = true; _map.Invalidate();
        }

        void BuildNetworkPage()
        {
            Side.Title = "Network";
            var text = Side.Text("", Color.Gainsboro, 13.5f);
            Side.Text("ArmaTAK sends here by itself once the mission starts. If it doesn't: ACE self-interaction > ArmaTAK > Connect to tablet map, or Connect to EUD with address 127.0.0.1 and the ports above.");
            Side.Button("Change ports…", () => ShowPage("settings"));
            // Security review S3: only this PC may send, unless another computer is allowed.
            string refused = UdpFeed.LastRefusedSource;
            var allowed = _settings.AllowedSourceList();
            Side.Text(allowed.Length == 0 ? "Only this PC can send to TABTAK." : "This PC and " + string.Join(", ", allowed) + " can send to TABTAK.", Color.Gray, 12);
            if (refused != null && !allowed.Contains(refused))
            {
                Side.Text($"Refused {System.Threading.Interlocked.Read(ref UdpFeed.RefusedPackets)} packets from other computers, last from {refused}. Allow it only if that is your own ArmaTAK or TAK device.", Color.Gainsboro, 12);
                Side.Button($"Allow {refused}", () =>
                {
                    _settings.AllowedSources = string.Join(",", allowed.Concat(new[] { refused }));
                    _settings.Save(); StartFeeds(); ShowPage("network");
                });
            }
            if (allowed.Length > 0)
                Side.Button("Only this PC", () => { _settings.AllowedSources = ""; _settings.Save(); StartFeeds(); ShowPage("network"); });
            _refreshPage = () =>
            {
                var lines = _feeds.Select(f => f.Describe() + (f.LastPacketUtc > DateTime.MinValue ? $", last {(DateTime.UtcNow - f.LastPacketUtc).TotalSeconds:0} s ago" : "")).ToList();
                lines.Add($"{_store.Snapshot().Count} items on the map");
                lines.Add(!_settings.TakServer ? "TAK Server: off (TakServer=false)"
                    : $"TAK Server: {_tak.Status}" + (_tak.Connected ? $", {_tak.Received} in, {_tak.Sent} out" : ""));
                lines.AddRange(_map.Layers.OfType<OnlineTileLayer>().Select(l => l.Describe()));
                lines.Add($"Window {ClientSize.Width}×{ClientSize.Height}, map {_map.Width}×{_map.Height} (panel {_map.SideWidth}), scale {_dpi * 100:0}%");
                text.Text = string.Join("\n\n", lines);
            };
            _refreshPage();
        }

        void BuildSettingsPage()
        {
            Side.Title = "Settings";
            Side.Heading("Own position port (Network GNSS Port)");
            var self = Side.Add(new FieldItem { Value = _settings.SelfPort.ToString(), Numeric = true, WidthFraction = 0.45f });
            Side.Heading("Team and markers port (CoT Port)");
            var team = Side.Add(new FieldItem { Value = _settings.TeamPort.ToString(), Numeric = true, WidthFraction = 0.45f });
            Side.Heading("Extra ports, comma separated");
            var extra = Side.Add(new FieldItem { Value = _settings.ExtraPorts ?? "" });
            var sa = Side.Add(new CheckItem { Text = "Also listen to TAK SA multicast 239.2.3.1:6969", Value = _settings.ListenSaMulticast });
            Side.Heading(_settings.Chat ? "Chat and markers go to (ArmaTAK's TAK chat input port)" : "Markers go to (ArmaTAK's TAK chat input port)");
            var chatPort = Side.Add(new FieldItem { Value = _settings.ChatPort.ToString(), Numeric = true, WidthFraction = 0.45f });
            Side.Heading(_settings.Chat ? "Your name on chat and markers (empty = your callsign)" : "Your name on markers (empty = your callsign)");
            var chatName = Side.Add(new FieldItem { Value = _settings.ChatName ?? "", FreeText = true });
            Side.Button("Apply ports", () =>
            {
                if (int.TryParse(chatPort.Value, out int cp) && cp > 0 && cp < 65536) _settings.ChatPort = cp;
                _settings.ChatName = chatName.Value.Trim();
                if (int.TryParse(self.Value, out int sp) && sp > 0 && sp < 65536) _settings.SelfPort = sp;
                if (int.TryParse(team.Value, out int tp) && tp > 0 && tp < 65536) _settings.TeamPort = tp;
                _settings.ExtraPorts = extra.Value.Trim(); _settings.ListenSaMulticast = sa.Value;
                _settings.Save();
                StartFeeds();
                ShowPage("network");
            }, true);
            Side.Text("Tap a box, then type. If typing doesn't reach the app inside the tablet, choose Start > Use tablet keyboard.", Color.Gray, 12);
            Side.Heading("Display");
            Side.Button("Choose top-bar tools…", () => { _editToolbar = true; ShowPage("menu"); });
            Side.Button((_map.ShowPanPad ? "Hide" : "Show") + " pan buttons", () => { _map.ShowPanPad = !_map.ShowPanPad; ShowPage("settings"); });
            Side.Button("Range & bearing readout: " + (_map.RbLabelPlace == "cursor" ? "by the cursor" : "bottom left"), () =>
            {
                _map.RbLabelPlace = _map.RbLabelPlace == "cursor" ? "corner" : "cursor";
                _settings.RangeBearingLabel = _map.RbLabelPlace; _settings.Save();
                _dirty = true; ShowPage("settings");
            });
            Side.Button("Bearings: " + (Bearings.UseMagnetic ? "magnetic (°M, DCS model)" : "true (°T)") + "  ›", () => ShowPage("bearings"));
            Side.Button("Icon packs: " + IconPacksSummary() + "  ›", () => ShowPage("iconpacks"));
            Side.Button("Plugins: " + PluginsSummary() + "  ›", () => ShowPage("plugins"));
            Side.Button("Tablet pointer: " + PointerLabel(_map.PointerMode), () =>
            {
                _map.PointerMode = _map.PointerMode == "auto" ? "on" : _map.PointerMode == "on" ? "off" : "auto";
                if (_map.PointerMode == "off") _map.HidePointer();
                _dirty = true; ShowPage("settings");
            });
            Side.Text("TABTAK draws the pointer itself, because the tablet's own pointer is hidden behind Windows apps. Auto shows it while Arma has focus.", Color.Gray, 12);
            Side.Heading("TAK Server mission");
            Side.Button("Auto-publish markers: " + (_settings.AutoPublish ? "on" : "off"), () =>
            {
                _settings.AutoPublish = !_settings.AutoPublish; _settings.Save();
                AppLog.Info("AutoPublish " + (_settings.AutoPublish ? "on" : "off"));
                ShowPage("settings");
            }, _settings.AutoPublish);
            Side.Text(_settings.AutoPublish
                ? "On: every marker and shape you place also goes into your side's Data Sync mission on the TAK Server, so people who join later get it."
                : "Off: markers and shapes you place go out live only. Press Publish on one to put it into your side's Data Sync mission.", Color.Gray, 12);
            Side.Heading("Rabbit Field Tablet");
            Side.Button("Add to Field Tablet", () => RegisterTablet());
            Side.Heading("About");
            Side.Text(Settings.AppTitle + " (TABTAK.exe version " + Settings.AppVersion + ")", Color.White, 13);
            Side.Text("Program: " + Application.ExecutablePath, Color.Gray, 12);
            Side.Text("Settings file: " + _settings.Path, Color.Gray, 12);
            Side.Text("Log: " + (AppLog.FilePath ?? "(not started)"), Color.Gray, 12);
            Side.Text(UpdateStatus(), UpdateCheck.IsNewer(_update, Settings.AppVersion) ? Color.Orange : Color.Gray, 12);
            Side.Button("Check for updates…", () => ShowPage("update"));
            Side.Button("Open the log folder", () =>
            {
                try { System.Diagnostics.Process.Start("explorer.exe", "\"" + AppLog.Dir + "\""); }
                catch (Exception ex) { Toast("Could not open the folder: " + ex.Message); }
            }, half: true);
            Side.Button("Report a bug…", OpenBugReport, half: true);
        }

        // ---------- Report a bug (v0.9.24, Rob) ----------

        BugReport _bug;           // the report being filled in (kept while the page is rebuilt)
        string _bugZip, _bugUrl;  // the last saved report
        string _lastCrash;        // the crash the last run left, offered once

        void OpenBugReport()
        {
            if (_bug == null) _bug = new BugReport { Reporter = MyName == "TABTAK" ? "" : MyName, Crash = _lastCrash };
            ShowPage("bugreport");
        }

        void BuildBugReportPage()
        {
            Side.Title = "Report a bug";
            var b = _bug ?? (_bug = new BugReport());
            Side.Text("Tell us what went wrong. TABTAK adds its version, what it is connected to, a picture of the map and its log files, so you only need to say what you saw.", Color.Gainsboro, 12.5f);
            FieldItem F(string heading, string value, int max, Action<string> set)
            {
                Side.Heading(heading);
                var f = Side.Add(new FieldItem { Value = value ?? "", FreeText = true, MaxLength = max });
                f.Changed = () => set(f.Value);
                return f;
            }
            F("Short title", b.Title, 100, v => b.Title = v);
            F("What happened?", b.What, 1500, v => b.What = v);
            F("How can we make it happen again? (steps)", b.Steps, 1500, v => b.Steps = v);
            F("What did you expect?", b.Expected, 800, v => b.Expected = v);
            F("Your name or callsign (optional)", b.Reporter, 60, v => b.Reporter = v);
            var shot = Side.Add(new CheckItem { Text = "Add a picture of the map (without this panel)", Value = b.IncludeScreenshot });
            var log = Side.Add(new CheckItem { Text = "Add my settings (passwords are taken out)", Value = b.IncludeSettings });
            if (!string.IsNullOrEmpty(b.Crash)) Side.Text("TABTAK closed with an error last time. That error is added to this report.", Color.FromArgb(255, 190, 90), 12);
            Side.Button("Save report and open GitHub", () =>
            {
                b.IncludeScreenshot = shot.Value; b.IncludeSettings = log.Value;
                if (string.IsNullOrWhiteSpace(b.What) && string.IsNullOrWhiteSpace(b.Title))
                { Toast("Say what happened first (What happened?)."); return; }
                SaveBugReport(openBrowser: true);
            }, true);
            Side.Button("Save report only", () =>
            {
                b.IncludeScreenshot = shot.Value; b.IncludeSettings = log.Value;
                if (string.IsNullOrWhiteSpace(b.What) && string.IsNullOrWhiteSpace(b.Title))
                { Toast("Say what happened first (What happened?)."); return; }
                SaveBugReport(openBrowser: false);
            });
            Side.Text("Tap a box, then type (Ctrl+V pastes). Nothing is sent by TABTAK: the report is saved on this PC and GitHub opens with it filled in. Sign in to GitHub and press Submit new issue there.", Color.Gray, 12);
        }

        /// <summary>The state lines a report carries (also on the Network page).</summary>
        List<string> BugStateLines()
        {
            var lines = new List<string>();
            try
            {
                lines.AddRange(_feeds.Select(f => "Feed: " + f.Describe() + (f.LastPacketUtc > DateTime.MinValue ? $", last {(DateTime.UtcNow - f.LastPacketUtc).TotalSeconds:0} s ago" : ", nothing received")));
                lines.Add("In an Arma mission: " + (InArma ? "yes" : "no") + (string.IsNullOrEmpty(_settings.Terrain) ? "" : ", terrain " + _settings.Terrain));
                lines.Add($"Items on the map: {_store.Snapshot().Count}");
                lines.Add(!_settings.TakServer ? "TAK Server: off" : $"TAK Server: {_tak.Status}" + (_tak.Connected ? $", {_tak.Received} in, {_tak.Sent} out" : ""));
                foreach (var l in _map.Layers) lines.Add("Map layer: " + (l is OnlineTileLayer o ? o.Describe() : l.GetType().Name));
                lines.Add($"Window {ClientSize.Width}×{ClientSize.Height}, scale {_dpi * 100:0}%, Arma in front: {(ArmaInFront() ? "yes" : "no")}");
                if (_map.Warning != null) lines.Add("Warning shown: " + _map.Warning);
            }
            catch (Exception ex) { lines.Add("State not read: " + ex.Message); }
            return lines;
        }

        /// <summary>An error on the window's thread (Program): logged, kept for the next start, and offered as a report.</summary>
        public void OnAppError(Exception ex)
        {
            AppLog.Crash(ex);
            _lastCrash = ex.ToString();
            if (_bug != null) _bug.Crash = _lastCrash;
            try
            {
                _map.Toast = "TABTAK hit an error (" + ex.GetType().Name + "). Tap here to report it.";
                _map.ToastUntil = DateTime.UtcNow.AddSeconds(30);
                _map.ToastClicked = OpenBugReport;
                _map.Invalidate();
            }
            catch { }
        }

        static bool ArmaInFront() { try { return MapView.GameHasFocus(); } catch { return false; } }

        /// <summary>The map as the player sees it, without the side panel.</summary>
        Bitmap MapPicture()
        {
            bool open = Side.Open;
            try
            {
                Side.Open = false;
                var bmp = new Bitmap(Math.Max(1, _map.Width), Math.Max(1, _map.Height));
                _map.DrawToBitmap(bmp, new Rectangle(0, 0, bmp.Width, bmp.Height));
                return bmp;
            }
            catch { return null; }
            finally { Side.Open = open; }
        }

        void SaveBugReport(bool openBrowser)
        {
            var b = _bug;
            b.CreatedUtc = DateTime.UtcNow;
            b.State = BugStateLines();
            b.Log = AppLog.Lines();
            AppLog.Info("Saving bug report: " + b.IssueTitle);
            b.LogFiles = AppLog.ReadFiles();
            try { b.SettingsText = BugReport.Redact(File.Exists(_settings.Path) ? File.ReadAllText(_settings.Path) : ""); } catch { b.SettingsText = ""; }
            try
            {
                byte[] png = null;
                using (var pic = b.IncludeScreenshot ? MapPicture() : null)
                    if (pic != null) using (var ms = new MemoryStream()) { pic.Save(ms, System.Drawing.Imaging.ImageFormat.Png); png = ms.ToArray(); }
                _bugZip = b.Save(png);
                _bugUrl = b.IssueUrl(_settings.BugReportRepo);
            }
            catch (Exception ex) { Toast("Could not save the report: " + ex.Message); return; }
            _lastCrash = null;
            try { if (File.Exists(AppLog.CrashFile)) File.Delete(AppLog.CrashFile); } catch { }   // reported now
            if (openBrowser) OpenBugOnGitHub();
            ShowPage("bugreport-done");
        }

        void OpenBugOnGitHub()
        {
            if (_bugUrl == null) return;
            try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(_bugUrl) { UseShellExecute = true }); }
            catch (Exception ex) { Toast("Could not open the browser: " + ex.Message + ". Use Copy report instead."); }
            ShowBugZip();
        }

        void ShowBugZip()
        {
            if (_bugZip == null) return;
            try { System.Diagnostics.Process.Start("explorer.exe", "/select,\"" + _bugZip + "\""); } catch { }
        }

        void BuildBugReportDonePage()
        {
            Side.Title = "Report saved";
            Side.Text("Thank you. The report is saved as:", Color.Gainsboro, 13);
            Side.Text(_bugZip ?? "(not saved)", Color.White, 12);
            Side.Text("To send it: on the GitHub page (Open GitHub if it is not open yet), sign in, drag the zip (Explorer shows it) into the box, and press Submit new issue. "
                + "No GitHub access? Send the zip to the mission maker (e.g. on Discord) instead.", Color.Gainsboro, 12.5f);
            Side.Button("Open GitHub again", OpenBugOnGitHub, true);
            Side.Button("Show the zip in Explorer", ShowBugZip);
            Side.Button("Copy report text", () =>
            {
                try { Clipboard.SetText(_bug.Markdown(true)); Toast("Report copied. Paste it into a message or the GitHub issue."); }
                catch (Exception ex) { Toast("Could not copy: " + ex.Message); }
            });
            Side.Button("Start a new report", () => { _bug = null; _bugZip = _bugUrl = null; OpenBugReport(); });
            Side.Text("Reports go to " + _settings.BugReportRepo + " on GitHub (setting BugReportRepo=). Saved reports: " + BugReport.Folder, Color.Gray, 12);
        }

        string IconPacksSummary()
        {
            int n = Iconsets.All.Count;
            return n == 0 ? "none installed" : n == 1 ? Iconsets.All[0].Name : n + " installed";
        }

        /// <summary>
        /// v0.9.25 (Rob: ATAK's icons as a separate GPL-3 pack): icon packs are ATAK iconset zips or folders in the
        /// Iconsets folder. TABTAK ships none and works the same without them.
        /// </summary>
        void BuildIconPacksPage()
        {
            Side.Title = "Icon packs";
            string folder = Iconsets.Folder(_settings);
            var packs = Iconsets.All;
            Side.Heading(packs.Count == 0 ? "None installed" : "Installed");
            foreach (var p in packs)
            {
                Side.Text(p.Name + "  (" + p.Files.Count + " icons" + (p.SymbolCount > 0 ? ", " + p.SymbolCount + " 2525C symbols" : "") + ")", Color.White, 13);
                if (p.License.Length > 0) Side.Text(p.License, Color.Gray, 12);
                Side.Text(Path.GetFileName(p.Source), Color.Gray, 12);
            }
            if (packs.Count == 0)
                Side.Text("Put an icon pack (.zip, or a folder with an iconset.xml) in " + folder + " and press Reload. Icons sent with a marker (ATAK iconsets) and 2525C symbols are then drawn from it.", Color.Gray, 12);
            Side.Button((_settings.IconPackSymbols ? "● " : "○ ") + "Draw 2525C symbols from the icon pack", () =>
            {
                _settings.IconPackSymbols = !_settings.IconPackSymbols; _settings.Save();
                Iconsets.UseSymbols = _settings.IconPackSymbols; Symbols.ClearCache();
                _dirty = true; ShowPageNow("iconpacks");
            }, _settings.IconPackSymbols);
            Side.Text(Iconsets.SymbolCount == 0 ? "No installed pack has 2525C symbols: TABTAK's built-in symbols (milsymbol) are used."
                     : _settings.IconPackSymbols ? Iconsets.SymbolCount + " symbols from the pack; anything it lacks is drawn by TABTAK's built-in symbols."
                     : "Off: TABTAK's built-in symbols (milsymbol) are used.", Color.Gray, 12);
            Side.Button("Reload icon packs", () => { Iconsets.Load(folder); _dirty = true; ShowPageNow("iconpacks"); });
            Side.Button("Show icon packs folder", () =>
            {
                try { Directory.CreateDirectory(folder); System.Diagnostics.Process.Start("explorer.exe", "\"" + folder + "\""); } catch { }
            });
            Side.Text("Icon packs are separate downloads with their own licences. The TABTAK icon pack from ATAK-CIV is GPL-3: its licence, notice and source come in the pack's zip. TABTAK itself contains no ATAK icons or code.", Color.Gray, 12);
            Side.Button("< Back to Settings", () => ShowPage("settings"));
        }

        static string PointerLabel(string m) => m == "on" ? "always" : m == "off" ? "off" : "auto";

        // ---------- chat (through ArmaTAK's player chat relay, or the TAK Server when linked) ----------

        readonly TakServerLink _tak;
        bool _takLinkSent; DateTime _takLinkSentAt = DateTime.MinValue;
        /// <summary>The account ArmaTAK handed out for this player's side or Zeus slot (null until it does).</summary>
        TakServerProfile _armaAccount;
        DateTime _armaAccountAt = DateTime.MinValue;
        DateTime _takChosenAt = DateTime.MinValue;

        /// <summary>ArmaTAK is feeding our own position (we are in an Arma mission), seen in the last minute.</summary>
        bool InArma => _store.Self is Track me && me.Source == FeedRole.Self && DateTime.UtcNow - me.ReceivedUtc < TimeSpan.FromSeconds(60);

        TakServerProfile ManualAccount => new TakServerProfile
        {
            Host = _settings.TakHost, Username = _settings.TakUser, Password = _settings.TakPassword,
            EnrollPort = _settings.TakEnrollPort, StreamPort = _settings.TakStreamPort, Role = "manual",
        };

        /// <summary>
        /// Connects with ArmaTAK's account for this slot if there is one, else the one typed in, else the built-in
        /// BLUFOR account when not in Arma (TakBuiltIn), else not at all. See TakServerProfile.Choose.
        /// </summary>
        void UseTakServer()
        {
            _takChosenAt = DateTime.UtcNow;
            // ArmaTAK repeats the account every minute while there is one.
            bool armaFresh = DateTime.UtcNow - _armaAccountAt < TimeSpan.FromSeconds(150);
            _tak.Use(TakServerProfile.Choose(_settings.TakServer, _armaAccount, armaFresh, InArma, ManualAccount, BuiltInTak.Get(), _settings.TakBuiltIn));
        }

        static string BuiltInLabel(string m) => m == "always" ? "always" : m == "off" ? "never" : "when not in Arma";

        void BuildTakServerPage()
        {
            Side.Title = "TAK Server";
            var status = Side.Text("", Color.Gainsboro, 13.5f);
            _refreshPage = () =>
            {
                string who = _tak.Profile == null || _tak.Profile.IsEmpty ? ""
                    : _tak.Profile.Role == "manual" ? $"\nAccount: {_tak.Profile.Username} (typed in below)"
                    : _tak.Profile.BuiltIn ? $"\nAccount: {_tak.Profile.Username}, built into TABTAK ({_tak.Profile.RoleLabel})"
                    : $"\nAccount: {_tak.Profile.Username}, from ArmaTAK for your slot ({_tak.Profile.RoleLabel})";
                status.Text = (!_settings.TakServer ? "TAK Server link is off." : _tak.Status) + who
                    + (_tak.Connected ? $"\n{_tak.Received} received, {_tak.Sent} sent" : "")
                    + (_tak.Connected && _tak.MissionStatus != "" ? "\n" + _tak.MissionStatus : "");
            };
            _refreshPage();
            Side.Button(_settings.TakServer ? "Turn TAK Server link off" : "Turn TAK Server link on", () =>
            {
                _settings.TakServer = !_settings.TakServer; _settings.Save(); UseTakServer(); ShowPage("takserver");
            }, _settings.TakServer);
            Side.Text("While connected, your position, markers, drawings and chat go to the TAK Server, which shares them with Arma and everyone else. When the Arma server hands out TAK accounts, TABTAK connects by itself with the one for your side (or Zeus).", Color.Gray, 12);
            // A public build (PublicRelease) has no built-in account: the section shows only when a tabtak-tak.p12 is beside the EXE.
            if (BuiltInTak.Get() != null)
            {
                Side.Heading("Built-in BLUFOR account");
                Side.Text(BuiltInTak.Describe(), Color.Gainsboro, 12);
                Side.Button("Use it: " + BuiltInLabel(_settings.TakBuiltIn), () =>
                {
                    _settings.TakBuiltIn = _settings.TakBuiltIn == "outside" ? "always" : _settings.TakBuiltIn == "always" ? "off" : "outside";
                    _settings.Save(); UseTakServer(); ShowPage("takserver");
                });
                Side.Text("Lets you plan on the BLUFOR map (markers, drawings, chat) without joining the Arma server. In an Arma mission the account ArmaTAK gives your slot takes over; with 'when not in Arma' TABTAK leaves the server in a mission that gives no account, so other sides never see BLUFOR's picture.", Color.Gray, 12);
            }
            Side.Heading("Server (when Arma gives no account)");
            var host = Side.Add(new FieldItem { Value = _settings.TakHost, FreeText = true });
            Side.Heading("Streaming port (SSL) and enrollment port");
            var sp = Side.Add(new FieldItem { Value = _settings.TakStreamPort.ToString(), Numeric = true, WidthFraction = 0.45f });
            var ep = Side.Add(new FieldItem { Value = _settings.TakEnrollPort.ToString(), Numeric = true, WidthFraction = 0.45f });
            Side.Heading("Username");
            var user = Side.Add(new FieldItem { Value = _settings.TakUser, FreeText = true });
            Side.Heading("Password");
            var pass = Side.Add(new FieldItem { Value = _settings.TakPassword, FreeText = true, Password = true });
            Side.Button("Connect", () =>
            {
                _settings.TakHost = host.Value.Trim(); _settings.TakUser = user.Value.Trim(); _settings.TakPassword = pass.Value;
                if (int.TryParse(sp.Value, out int s1) && s1 > 0 && s1 < 65536) _settings.TakStreamPort = s1;
                if (int.TryParse(ep.Value, out int e1) && e1 > 0 && e1 < 65536) _settings.TakEnrollPort = e1;
                _settings.TakServer = true;
                _settings.Save();
                UseTakServer();
                ShowPage("takserver");
            }, true, half: true);
            Side.Button("Forget", () =>
            {
                _settings.TakHost = _settings.TakUser = _settings.TakPassword = ""; _settings.Save(); UseTakServer(); ShowPage("takserver");
            }, half: true);
            Side.Text("TABTAK enrolls for a client certificate with the username and password (like ATAK's 'Enroll for client certificate'), then keeps it for next time.", Color.Gray, 12);
        }
        DateTime _takSelfSent = DateTime.MinValue;

        /// <summary>
        /// Chat, markers and deletes go to the TAK Server while connected to it (it shares them with Arma and
        /// everyone else), otherwise to ArmaTAK's chat input port. Returns null or an error.
        /// </summary>
        string SendOut(string xml) => _tak.Send(xml) ? null : CotWriter.Send(_settings.ChatHost, _settings.ChatPort, xml);

        const string MinePackage = "__mine";
        static readonly string[] QuickReplies = { "Roger", "Wilco", "Say again", "Standing by", "On my way", "Contact" };
        readonly Dictionary<string, string> _drafts = new Dictionary<string, string>();

        string MyUid => "TABTAK-" + (_store.SelfUid ?? Environment.MachineName);
        string MyName => !string.IsNullOrWhiteSpace(_settings.ChatName) ? _settings.ChatName.Trim()
            : !string.IsNullOrEmpty(_store.Self?.Event.Callsign) ? _store.Self.Event.Callsign : "Tablet";
        (double lat, double lon) MyPos => _store.Self != null ? (_store.Self.Event.Lat, _store.Self.Event.Lon) : (_map.View.CenterLat, _map.View.CenterLon);

        void OnChatReceived(ChatMessage m)
        {
            if (!IsHandleCreated || !_settings.Chat) return;
            BeginInvoke((Action)(() =>
            {
                string conv = m.Conversation;
                if (_page == "conv:" + conv) return; // already reading it
                _map.Toast = $"{m.From}: {m.Text}";
                _map.ToastUntil = DateTime.UtcNow.AddSeconds(8);
                _map.ToastClicked = () => ShowPage("conv:" + conv);
                _dirty = true;
            }));
        }

        /// <summary>Sends a chat message. Returns null, or why it could not be sent.</summary>
        string SendChat(string conv, string text)
        {
            text = (text ?? "").Trim();
            if (text.Length == 0) return "Nothing to send.";
            string title = _store.Chat.Title(conv);
            var (lat, lon) = MyPos;
            string xml = CotWriter.GeoChat(MyUid, MyName, conv, conv == CotWriter.AllChatRooms ? CotWriter.AllChatRooms : title, text, lat, lon, out string id);
            string err = SendOut(xml);
            if (err != null) return err;
            _store.Chat.AddOutgoing(conv, title, MyName, text, id);
            return null;
        }

        void BuildChatPage()
        {
            Side.Title = "Chat";
            foreach (var c in _store.Chat.Conversations())
            {
                string label = c.title + (c.unread > 0 ? $"   ({c.unread} new)" : "");
                string id = c.id;
                Side.Button(label, () => ShowPage("conv:" + id), c.unread > 0);
                if (c.last != null) Side.Text($"{c.last.Time:HH:mm} {c.last.From}: {c.last.Text}", Color.Gray, 12);
            }
            Side.Heading("Message a player");
            var friends = _store.Snapshot().Where(t => t.Package == null && t.Event.Uid != _store.SelfUid
                    && t.Event.Type.StartsWith("a-f") && !t.Event.IsDrawing)
                .OrderBy(t => t.Event.DisplayName).ToList();
            if (friends.Count == 0) Side.Text("Your team appears here once ArmaTAK sends it.");
            foreach (var t in friends)
            {
                string uid = t.Event.Uid, name = t.Event.DisplayName;
                Side.Button(name, () => { _store.Chat.SetTitle(uid, name); ShowPage("conv:" + uid); }, half: true);
            }
            if (friends.Count % 2 == 1) Side.Add(new TextItem { Text = "", Color = Color.Gray });
            Side.Text("Messages go through ArmaTAK to the other players' tablets and TAK devices, or through the TAK Server while TABTAK is linked to one. " +
                      "All Chat Rooms reaches everyone, a player's chat reaches that player. No cTab needed (with ArmaTAK's cTab edition, cTab users get them too).", Color.Gray, 12);
            int version = _store.Chat.Version;
            _refreshPage = () => { if (_store.Chat.Version != version) ShowPageNow("chat"); };
        }

        void BuildConversationPage(string conv)
        {
            Side.Title = _store.Chat.Title(conv);
            _store.Chat.MarkRead(conv);
            var msgs = _store.Chat.Messages(conv);
            if (msgs.Count == 0) Side.Text(conv == CotWriter.AllChatRooms ? "No messages yet. What you send here goes to all players." : "No messages yet.", Color.Gray);
            foreach (var m in msgs)
            {
                Side.Add(new TextItem { Text = $"{m.Time:HH:mm}  {(m.Outgoing ? "You" : m.From)}", Color = m.Outgoing ? Color.FromArgb(120, 220, 140) : Color.FromArgb(120, 200, 255), Size = 12 });
                Side.Text(m.Text, Color.White, 14);
            }
            // Everything from here on is pinned below the messages: only the history scrolls.
            Side.PinFrom = Side.Items.Count;
            _drafts.TryGetValue(conv, out string draft);
            var field = Side.Add(new FieldItem { Value = draft ?? "", FreeText = true });
            Action send = () =>
            {
                string err = SendChat(conv, field.Value);
                if (err == null) { _drafts[conv] = ""; field.Value = ""; _forceLatest = true; ShowPageNow("conv:" + conv); }
                else Notify(err, "Chat not sent");
            };
            field.OnEnter = send;
            field.Changed = () => _drafts[conv] = field.Value;
            Side.Button("Send", send, true);
            for (int i = 0; i < QuickReplies.Length; i++)
            {
                string q = QuickReplies[i];
                Side.Button(q, () => { if (SendChat(conv, q) == null) { _forceLatest = true; ShowPageNow("conv:" + conv); } }, half: true);
            }
            Side.Text("Tap the box to type. Inside the tablet you may need Start > Use tablet keyboard.", Color.Gray, 12);
            if (_stickToLatest) Side.Scroll = float.MaxValue; // newest at the bottom
            if (_focusDraft == conv) Side.Focused = field;
            int version = _store.Chat.Version;
            _refreshPage = () =>
            {
                if (_store.Chat.Version == version) return;
                _focusDraft = Side.Focused == field ? conv : null;
                ShowPageNow("conv:" + conv);
            };
        }

        string _focusDraft;

        // ---------- MGRS grid and Go to (v0.9.33) ----------

        static Color GridColourOf(string name)
        {
            switch (name)
            {
                case "black": return Color.Black;
                case "yellow": return Color.FromArgb(255, 230, 40);
                case "cyan": return Color.FromArgb(60, 220, 255);
                default: return Color.White;
            }
        }

        void ToggleGrid()
        {
            _map.ShowMgrsGrid = !_map.ShowMgrsGrid;
            _settings.MgrsGrid = _map.ShowMgrsGrid; _settings.Save();   // remembered even if TABTAK is killed with Arma
            _dirty = true; _map.Invalidate();
        }

        string _gotoText = "", _gotoMsg;
        List<(string Uid, string Name)> _gotoMatches;

        /// <summary>
        /// Go to (feature report item 2): type a grid (full MGRS, or 4 to 10 figures with or without the 100 km
        /// letters, taken near your own position), a lat/lon, a callsign or a marker name. The map centres there
        /// and zooms to fit the square the grid names; the place stays marked until cleared.
        /// </summary>
        void BuildGotoPage()
        {
            Side.Title = "Go to";
            Side.Text("Type a grid, a lat/lon, a callsign or a marker name, then press Enter or Go.", Color.Silver, 13);
            var field = Side.Add(new FieldItem { Value = _gotoText, FreeText = true, MaxLength = 48 });
            field.Changed = () => _gotoText = field.Value;
            field.OnEnter = () => { _gotoText = field.Value; RunGoto(); };
            Side.Focused = field;
            Side.Button("Go", () => { _gotoText = field.Value; RunGoto(); }, true);
            if (!string.IsNullOrEmpty(_gotoMsg)) Side.Text(_gotoMsg, Color.Orange, 13);
            if (_gotoMatches != null && _gotoMatches.Count > 0)
            {
                Side.Heading("On the map");
                foreach (var (uid, name) in _gotoMatches)
                {
                    string u = uid;
                    Side.Button(name, () => { _gotoMatches = null; _gotoMsg = null; OpenTrack(u); });
                }
            }
            var m = _map.GotoMark;
            if (m != null)
            {
                Side.Heading("Found");
                var lines = new List<string> { m.Text };
                string grid = Mgrs.FromLatLon(m.Lat, m.Lon);
                if (m.Precision == 0 && grid.Length > 0) lines.Add(grid);
                lines.Add($"{m.Lat:0.00000}, {m.Lon:0.00000}");
                if (_map.Elevation != null)
                {
                    double z = _map.Elevation.Sample(m.Lat, m.Lon);
                    if (!double.IsNaN(z)) lines.Add("Elevation " + Units.FtMsl(z));
                }
                var self = _store.Self?.Event;
                if (self != null)
                    lines.Add($"From me: {GeoMath.FormatDistance(GeoMath.Distance(self.Lat, self.Lon, m.Lat, m.Lon))} @ {Bearings.Format(GeoMath.Bearing(self.Lat, self.Lon, m.Lat, m.Lon), self.Lat, self.Lon)}");
                Side.Text(string.Join("\n", lines), Color.FromArgb(255, 150, 235), 13);
                Side.Button("Show it again", () => FlyTo(m), half: true);
                Side.Button("Drop a marker here", () => { var g = _map.GotoMark; _map.GotoMark = null; if (g != null) DropMarker(g.Lat, g.Lon, double.NaN); }, half: true);
                Side.Button("Clear", () => { _map.GotoMark = null; _gotoMsg = null; _map.Invalidate(); ShowPage("goto"); });
            }
            Side.Heading("Examples");
            Side.Text("37S FS 123 456   a full grid (2 to 10 figures)\nFS 1234 5678   the 100 km square nearest you\n123 456   the square nearest you\n32.4512, 36.6012   decimal degrees\n32°27'04\"N 36°36'04\"E   degrees, minutes, seconds\nAlpha 1-1   a callsign or marker name", Color.Gray, 12);
            Side.Text("Tap the grid readout at the bottom left to open this page. Inside the tablet you may need Start > Use tablet keyboard.", Color.Gray, 12);
        }

        void RunGoto()
        {
            string text = (_gotoText ?? "").Trim();
            _gotoMatches = null; _gotoMsg = null;
            var self = _store.Self?.Event;
            double rl = self?.Lat ?? _map.View.CenterLat, rn = self?.Lon ?? _map.View.CenterLon;
            var place = GoToParser.Parse(text, rl, rn, out string err);
            if (place != null)
            {
                _map.GotoMark = place;
                AppLog.Info("Go to " + place.Text);
                FlyTo(place);
                ShowPage("goto");
                return;
            }
            // Not a grid or lat/lon: a callsign or marker name on the map.
            var hits = text.Length == 0 ? new List<CotEvent>() : _store.Snapshot().Select(t => t.Event)
                .Where(e => e.DisplayName.IndexOf(text, StringComparison.OrdinalIgnoreCase) >= 0 && !e.IsDelete)
                .OrderBy(e => string.Equals(e.DisplayName, text, StringComparison.OrdinalIgnoreCase) ? 0 : 1).ThenBy(e => e.DisplayName)
                .Take(12).ToList();
            if (hits.Count == 1 || (hits.Count > 1 && string.Equals(hits[0].DisplayName, text, StringComparison.OrdinalIgnoreCase)
                                                    && !string.Equals(hits[1].DisplayName, text, StringComparison.OrdinalIgnoreCase)))
            {
                OpenTrack(hits[0].Uid);
                return;
            }
            if (hits.Count > 1) { _gotoMatches = hits.Select(e => (e.Uid, e.DisplayName)).ToList(); _gotoMsg = $"{hits.Count} on the map match \"{text}\". Pick one:"; }
            else _gotoMsg = text.Length == 0 || err != GoToParser.NotAPlace ? err : $"Nothing called \"{text}\" on the map, and it isn't a grid or a lat/lon.";
            ShowPage("goto");
        }

        /// <summary>Centres the map on a Go to result, zoomed to show the whole grid square (at least about 600 m across).</summary>
        void FlyTo(GoToParser.Place p)
        {
            _map.FollowSelf = false;
            double across = p.Precision > 0 ? Math.Max(p.Precision * 3, 600) : 1500;
            int w = Math.Max(200, _map.View.Width > 0 ? _map.View.Width : _map.Width);
            double mpp = across / w;
            double z = Math.Log(Math.Cos(p.Lat * Math.PI / 180) * 2 * Math.PI * WebMercator.EarthRadius / (WebMercator.TileSize * mpp), 2);
            _map.View.Zoom = Math.Max(3, Math.Min(19, z));
            _map.CenterOn(p.Lat, p.Lon);
            _dirty = true;
        }

        // ---------- markers sent to the Arma map ----------

        static string MarkerFile => Path.Combine(Settings.UserDir, "mymarkers.cot");
        static readonly (string name, int argb)[] MarkerColours =
        {
            ("Red", unchecked((int)0xFFFF0000)), ("Yellow", unchecked((int)0xFFFFFF00)), ("Green", unchecked((int)0xFF00C000)),
            ("Blue", unchecked((int)0xFF0060FF)), ("White", unchecked((int)0xFFFFFFFF)), ("Black", unchecked((int)0xFF000000)),
        };
        static readonly (string name, string type)[] MarkerTypes =
        {
            ("Spot", "b-m-p-s-m"), ("Enemy", "a-h-G"), ("Friendly", "a-f-G"), ("Waypoint", "b-m-p-w"),
        };
        /// <summary>Arma unit markers (v0.9.12): 2525C functions; ArmaTAK draws the nearest NATO marker for the player's side.</summary>
        static readonly (string name, string fn)[] UnitFunctions =
        {
            ("Infantry", "U-C-I"), ("Motorised", "U-C-I-M"), ("Mechanised", "U-C-I-Z"), ("Armour", "U-C-A"),
            ("Recon", "U-C-R"), ("Artillery", "U-C-F"), ("Mortar", "U-C-F-M"), ("Anti-air", "U-C-D"),
            ("Medical", "U-S-M"), ("Support", "U-U"), ("Helicopter", "U-C-V-R"), ("UAV", "U-C-V-U"),
        };
        /// <summary>Arma hand-drawn markers offered on the marker page (all in the ArmaTAK Markers iconset).</summary>
        static readonly string[] ArmaDrawMarkers =
        {
            "mil_dot", "mil_flag", "mil_objective", "mil_destroy", "mil_ambush", "mil_warning", "mil_unknown", "mil_marker",
            "mil_start", "mil_end", "mil_pickup", "mil_join", "mil_arrow", "mil_triangle", "mil_box", "mil_circle",
        };
        int _markerColour = unchecked((int)0xFFFF0000);

        List<CotEvent> MyMarkers => _store.Snapshot().Where(t => t.Package == MinePackage).Select(t => t.Event).ToList();

        void StartPlacing()
        {
            if (_map.PlaceAt != null) { _map.PlaceAt = null; _map.Invalidate(); return; }
            _map.PlaceHint = "Tap the map to place a marker. Tap the marker icon again to cancel.";
            _map.PlaceAt = (lat, lon) => DropMarker(lat, lon, double.NaN);
            _map.Invalidate();
        }

        /// <summary>Drop marker: a new spot marker here, sent to the Arma map, and its page opened.</summary>
        void DropMarker(double lat, double lon, double hae)
        {
            int n = MyMarkers.Count + 1;
            while (MyMarkers.Any(m => m.Callsign == "Marker " + n)) n++;
            var ev = new CotEvent
            {
                Uid = "TABTAK-mk-" + Guid.NewGuid().ToString("N").Substring(0, 12), Type = "b-m-p-s-m",
                Lat = lat, Lon = lon, Hae = hae, Callsign = "Marker " + n, StrokeArgb = _markerColour, Remarks = "From TABTAK",
                Time = DateTime.UtcNow, Stale = DateTime.UtcNow + CotWriter.MarkLife,
            };
            PublishMarker(ev);
            _map.Select(ev.Uid);
        }

        // ---------- shapes (v0.8.8) ----------

        readonly ShapeTool _shapes = new ShapeTool();
        int _shapeColour = unchecked((int)0xFFFF0000);

        /// <summary>Top-bar Shapes: starts drawing the last shape used (and shows the shape choices), or stops.</summary>
        void ToggleShapes()
        {
            if (_map.Drawing != null) { EndShapes(); return; }
            _map.PlaceAt = null;
            _shapes.SetKind(_settings.Shape);
            _shapes.Argb = _shapeColour;
            _shapes.Changed = () => { if (_page == "shapes") ShowPageNow("shapes"); _map.Invalidate(); };
            _shapes.Finished = ShapeFinished;
            _map.Drawing = _shapes;
            _map.DrawingEnded = EndShapes;
            ShowPage("shapes");
        }

        void EndShapes()
        {
            _map.Drawing = null;
            _shapes.Reset();
            if (_page == "shapes") ClosePanel();
            _map.Invalidate();
        }

        void ShapeFinished(CotEvent ev)
        {
            string baseName = ShapeTool.Names[_shapes.Kind];
            int n = 1;
            while (MyMarkers.Any(m => m.Callsign == baseName + " " + n)) n++;
            ev.Uid = "TABTAK-sh-" + Guid.NewGuid().ToString("N").Substring(0, 12);
            ev.Callsign = baseName + " " + n;
            PublishMarker(ev);
            // Like ATAK: the finished shape opens on its own page to name it, colour it or delete it.
            _map.Drawing = null;
            _map.Select(ev.Uid);
        }

        void BuildShapesPage()
        {
            Side.Title = "Shapes";
            Side.Heading("Shape");
            foreach (var k in ShapeTool.Kinds)
            {
                string kind = k;
                Side.Button((_shapes.Kind == kind ? "● " : "○ ") + ShapeTool.Names[kind], () =>
                {
                    _shapes.SetKind(kind);
                    _settings.Shape = kind; _settings.Save();   // the last shape is remembered
                    if (_map.Drawing == null) { _map.Drawing = _shapes; _map.DrawingEnded = EndShapes; }
                    ShowPageNow("shapes");
                }, _shapes.Kind == kind, half: kind != "free");
            }
            Side.Text(_map.Drawing != null ? _shapes.Hint : "Pick a shape to draw.", Color.Gainsboro, 13);
            if (_shapes.CanFinish) Side.Button("Finish", () => _shapes.Finish(), true, half: true);
            if (_shapes.Pts.Count > 0) Side.Button("Undo last point", () => _shapes.Undo(), half: true);
            Side.Heading("Colour");
            foreach (var (cname, argb) in MarkerColours)
            {
                int a = argb;
                Side.Button(cname, () => { _shapeColour = a; _shapes.Argb = a; ShowPageNow("shapes"); _map.Invalidate(); }, _shapeColour == a, half: true);
            }
            Side.Button("Stop drawing", EndShapes);
            Side.Text("Every shape is drawn with taps, so it works in the tablet. When it is finished it goes to ArmaTAK, which draws it on the Arma map, and its page opens to name it, change its colour or delete it.", Color.Gray, 12);
        }

        /// <summary>Marks made here that are in the TAK Data Sync mission (kept in mission-items.txt), so a change to
        /// one updates the mission even when AutoPublish is off.</summary>
        HashSet<string> _missionUids;
        string MissionUidsFile => Path.Combine(Settings.UserDir, "mission-items.txt");
        HashSet<string> MissionUids
        {
            get
            {
                if (_missionUids != null) return _missionUids;
                _missionUids = new HashSet<string>();
                try { if (File.Exists(MissionUidsFile)) foreach (var l in File.ReadAllLines(MissionUidsFile)) if (l.Trim().Length > 0) _missionUids.Add(l.Trim()); } catch { }
                return _missionUids;
            }
        }
        void SaveMissionUids() { try { Directory.CreateDirectory(Settings.UserDir); File.WriteAllLines(MissionUidsFile, MissionUids); } catch { } }

        /// <summary>
        /// Sends the marker to ArmaTAK (which draws it on the Arma map), keeps it here and saves it. On the TAK Server
        /// it also goes into the side's Data Sync mission (people who join later get it) when AutoPublish is on, when
        /// toMission is asked (Publish), or when it is already in the mission (Rob, v0.9.24).
        /// </summary>
        bool PublishMarker(CotEvent ev, bool toMission = false)
        {
            string xml = CotWriter.For(ev);
            bool mission = toMission || _settings.AutoPublish || MissionUids.Contains(ev.Uid);
            bool viaTak = mission ? _tak.SendShared(xml) : _tak.Send(xml);
            if (viaTak && mission && _tak.PublishMission != null && MissionUids.Add(ev.Uid))
            {
                SaveMissionUids();
                AppLog.Info($"Into TAK mission {_tak.PublishMission}: {ev.Callsign} ({ev.Type}, uid {ev.Uid})");
            }
            else if (viaTak && !mission) AppLog.Info($"Sent live only (AutoPublish off, not in the mission): {ev.Callsign} (uid {ev.Uid})");
            string err = viaTak ? null : CotWriter.Send(_settings.ChatHost, _settings.ChatPort, xml);
            _store.ApplyPackage(MinePackage, new[] { ev });
            SaveMarkers();
            if (err != null) Notify("The " + (ev.IsDrawing ? "shape" : "marker") + " is on this map but could not be sent to ArmaTAK: " + err, "Marker");
            _dirty = true;
            return err == null;
        }

        void DeleteMarker(CotEvent ev)
        {
            SendOut(CotWriter.Delete(ev.Uid, ev.Type));
            _tak.RemoveFromMission(ev.Uid);
            if (MissionUids.Remove(ev.Uid)) SaveMissionUids();
            _store.Remove(ev.Uid);
            SaveMarkers();
            _map.Select(null);
            _dirty = true;
        }

        void SaveMarkers()
        {
            try
            {
                Directory.CreateDirectory(Settings.UserDir);
                File.WriteAllLines(MarkerFile, MyMarkers.Select(CotWriter.For).Select(x => x.Replace("<?xml version=\"1.0\" encoding=\"UTF-8\"?>", "")));
            }
            catch { }
        }

        void LoadMarkers()
        {
            try
            {
                if (!File.Exists(MarkerFile)) return;
                var evs = CotParser.Parse(File.ReadAllText(MarkerFile));
                if (evs.Count > 0) _store.ApplyPackage(MinePackage, evs);
            }
            catch { }
        }

        /// <summary>The first two buttons on the page of a marker or shape made here: Move… and Publish, half width.</summary>
        void AddMarkerTopButtons(CotEvent ev)
        {
            Side.Button("Move…", () =>
            {
                _map.PlaceHint = "Tap the map where " + ev.Callsign + " should go.";
                _map.PlaceAt = (lat, lon) =>
                {
                    if (ev.IsDrawing) ShapeTool.MoveTo(ev, lat, lon); else { ev.Lat = lat; ev.Lon = lon; }
                    PublishMarker(ev); _map.Select(ev.Uid);
                };
                _map.Invalidate();
            }, half: true);
            // Rob (v0.9.13): no popup on success; PublishMarker still reports a failure.
            // Rob (v0.9.24): with AutoPublish off, this is what puts it into the TAK Data Sync mission.
            Side.Button("Publish", () => PublishMarker(ev, toMission: true), half: true);
        }

        /// <summary>Editing controls for a marker or shape made on this map (on its details page).</summary>
        void AddMarkerEditor(CotEvent ev)
        {
            Side.Heading("Name");
            var name = Side.Add(new FieldItem { Value = ev.Callsign, FreeText = true });
            Action rename = () =>
            {
                var v = name.Value.Trim();
                if (v.Length == 0) return;
                ev.Callsign = v; PublishMarker(ev); ShowPageNow("details");
            };
            name.OnEnter = rename;
            Side.Button("Rename", rename);
            Side.Heading("Colour");
            foreach (var (cname, argb) in MarkerColours)
            {
                int a = argb;
                Side.Button(cname, () =>
                {
                    ev.StrokeArgb = a; if (ev.IsDrawing) ev.FillArgb = a & 0x00FFFFFF; else _markerColour = a;
                    if (ev.IsDrawing) { _shapeColour = a; _shapes.Argb = a; }
                    PublishMarker(ev); ShowPageNow("details");
                }, ev.StrokeArgb == a, half: true);
            }
            if (!ev.IsDrawing)
            {
                Side.Heading("Type on the Arma map");
                string unitFn = ev.Type.StartsWith("a-") && ev.Type.Length > 6 && ev.Type.Substring(4, 2) == "G-" ? ev.Type.Substring(6) : "";
                foreach (var (tname, type) in MarkerTypes)
                {
                    string tt = type;
                    bool on = ev.ArmaMarker == null && (ev.Type == tt || (tt.StartsWith("a-") && unitFn.Length > 0 && ev.Type.StartsWith(tt + "-")));
                    Side.Button(tname, () =>
                    {
                        // Enemy / Friendly keep the unit's function.
                        ev.Type = tt.StartsWith("a-") && unitFn.Length > 0 ? tt + "-" + unitFn : tt;
                        ev.ArmaMarker = null; ev.IconsetPath = null;
                        PublishMarker(ev); ShowPageNow("details");
                    }, on, half: true);
                }
                Side.Heading("Arma unit");
                char aff = ev.Type.StartsWith("a-h") ? 'h' : 'f';
                foreach (var (uname, fn) in UnitFunctions)
                {
                    string f = fn;
                    Side.Button(uname, () =>
                    {
                        ev.Type = "a-" + aff + "-G-" + f; ev.ArmaMarker = null; ev.IconsetPath = null;
                        PublishMarker(ev); ShowPageNow("details");
                    }, unitFn == f, half: true);
                }
                Side.Heading("Arma marker");
                foreach (var cls in ArmaDrawMarkers)
                {
                    var icon = ArmaIcons.ByClass(cls);
                    if (icon == null) continue;
                    Side.Button(icon.Name, () =>
                    {
                        // A spot marker with the ArmaTAK Markers icon: ATAK/WinTAK with the iconset and TABTAK show
                        // the icon, ArmaTAK draws exactly this Arma marker.
                        ev.Type = "b-m-p-s-m"; ev.ArmaMarker = icon.Class; ev.IconsetPath = icon.Path;
                        PublishMarker(ev); ShowPageNow("details");
                    }, string.Equals(ev.ArmaMarker, icon.Class, StringComparison.OrdinalIgnoreCase), half: true);
                }
            }
            Side.Heading(ev.IsDrawing ? "Shape" : "Marker");
            Side.Button(ev.IsDrawing ? "Delete from all maps" : "Delete from both maps", () => DeleteMarker(ev));
            Side.Text(ev.IsDrawing
                ? "Deleting removes it here and from the Arma map, for everyone ArmaTAK showed it to."
                : "ArmaTAK draws it on the Arma map for you, your group or your side (Addon Options > ArmaTAK > TAK markers on the Arma map).", Color.Gray, 12);
        }

        // ---------- data packages ----------

        static string PackageDir => Path.Combine(Settings.UserDir, "datapackages");
        static readonly string[] PackageExts = { ".zip", ".dpk", ".kml", ".kmz", ".cot", ".xml" };
        readonly List<(string file, DataPackage pkg)> _packages = new List<(string, DataPackage)>();

        void LoadSavedPackages()
        {
            if (!Directory.Exists(PackageDir)) return;
            foreach (var f in Directory.GetFiles(PackageDir).Where(f => PackageExts.Contains(Path.GetExtension(f).ToLowerInvariant())).OrderBy(f => File.GetCreationTimeUtc(f)))
            {
                try { AddPackage(f, DataPackage.Load(f)); }
                catch { /* unreadable file: leave it for the user to remove */ }
            }
        }

        void AddPackage(string file, DataPackage pkg)
        {
            _packages.RemoveAll(p => p.pkg.Uid == pkg.Uid);
            _store.RemovePackage(pkg.Uid);
            _packages.Add((file, pkg));
            _store.ApplyPackage(pkg.Uid, pkg.Events);
        }

        void ImportDialog()
        {
            using (var dlg = new OpenFileDialog
            {
                Title = "Import data package", Multiselect = true,
                Filter = "Data packages and overlays|*.zip;*.dpk;*.kml;*.kmz;*.cot;*.xml|All files|*.*",
            })
                if (dlg.ShowDialog(this) == DialogResult.OK) AskImport(dlg.FileNames);
        }

        // v0.9.27 (Rob: "when uploading a data package, either open it locally or open it and then immediately
        // publish everything to the mission data sync"): every import first asks which.
        List<string> _pendingImport;
        /// <summary>Set only by the release check, to picture the choice as it looks while linked (no TAK Server there).</summary>
        List<string> _publishTargetsForGuide;

        /// <summary>Data Sync missions a package can go into right now (empty when not linked to a TAK Server).</summary>
        List<string> PublishTargets() => _publishTargetsForGuide != null ? _publishTargetsForGuide : !_settings.TakServer || !_tak.Connected || _tak.Profile == null ? new List<string>()
            : TakFraming.PublishTargets(_tak.Missions, _tak.Profile.Role, _tak.Profile.RoleLabel);

        void AskImport(IEnumerable<string> files)
        {
            _pendingImport = files.ToList();
            if (_pendingImport.Count == 0) return;
            ShowPage("import-choice");
        }

        void BuildImportChoicePage()
        {
            Side.Title = "Import data package";
            var files = _pendingImport ?? new List<string>();
            Side.Text(files.Count == 1 ? Path.GetFileName(files[0]) : $"{files.Count} files: " + string.Join(", ", files.Select(Path.GetFileName)), Color.White);
            Side.Button("Open locally", () => { var f = files; _pendingImport = null; ImportFiles(f); }, true);
            Side.Text("Only on this map. Nobody else sees it.", Color.Gray, 12);
            Side.Heading("Open and publish to the mission");
            var targets = PublishTargets();
            foreach (var m in targets)
            {
                string m2 = m;
                Side.Button("Open and publish to " + m, () => { var f = files; _pendingImport = null; ImportAndPublish(f, m2); });
            }
            if (targets.Count > 0)
                Side.Text("Opens it here, then puts every item into the TAK Server's Data Sync mission and adds the package file to the mission's files, so everyone on the mission (and anyone who joins later) gets it.", Color.Gray, 12);
            else
            {
                Side.Text(!_settings.TakServer || !_tak.Connected
                    ? "Not available: connect to a TAK Server first (Tools > TAK Server). Then this choice publishes the whole package to your side's Data Sync mission."
                    : "Not available: this TAK Server account has no Data Sync mission you can publish to.", Color.Gray, 12);
                Side.Button("TAK Server…", () => ShowPage("takserver"), half: true);
            }
            Side.Button("Cancel", () => { _pendingImport = null; ShowPage("packages"); }, half: true);
        }

        /// <summary>Opens the files here, then publishes each package's items and file to the mission.</summary>
        void ImportAndPublish(IEnumerable<string> files, string mission)
        {
            var opened = ImportFiles(files);
            if (opened.Count == 0) return;
            foreach (var (file, pkg) in opened) PublishPackage(file, pkg, mission);
        }

        void PublishPackage(string file, DataPackage pkg, string mission)
        {
            var now = DateTime.UtcNow;
            var cot = pkg.Events.Where(e => !string.IsNullOrEmpty(e.Uid) && !e.Type.StartsWith("y-a-") && !e.IsChat && !e.IsDelete)
                .Select(e => TakFraming.PackageItemCot(e, now)).ToList();
            AppLog.Info($"Publishing data package {pkg.Name} ({cot.Count} items, file {Path.GetFileName(file)}) to TAK mission {mission}");
            _lastImportReport = (string.IsNullOrEmpty(_lastImportReport) ? "" : _lastImportReport + "\n") + $"{pkg.Name}: publishing to {mission}…";
            if (_page == "packages") ShowPage("packages");
            _tak.PublishPackage(mission, file, cot, result =>
            {
                AppLog.Info($"Data package {pkg.Name} published: {result}");
                void Done()
                {
                    string line = $"{pkg.Name}: publishing to {mission}…";
                    string now2 = $"{pkg.Name}: published {result}";
                    _lastImportReport = string.IsNullOrEmpty(_lastImportReport) || !_lastImportReport.Contains(line) ? now2 : _lastImportReport.Replace(line, now2);
                    _map.Toast = $"{pkg.Name}: published {result}"; _map.ToastUntil = DateTime.UtcNow.AddSeconds(8); _map.ToastClicked = null;
                    if (_page == "packages") ShowPage("packages");
                    _map.Invalidate();
                }
                if (IsHandleCreated && !IsDisposed) BeginInvoke((Action)Done); else Done();
            });
        }

        /// <summary>Opens the files on this map only and returns the packages that opened.</summary>
        List<(string file, DataPackage pkg)> ImportFiles(IEnumerable<string> files)
        {
            var opened = new List<(string, DataPackage)>();
            var report = new List<string>();
            var all = new List<CotEvent>();
            foreach (var f in files)
            {
                try
                {
                    var pkg = DataPackage.Load(f);
                    // Security review S9: map sources are checked like any map XML before they are installed, and never
                    // silently replace a different map of the same name (it is kept beside it as "<name> (2).xml").
                    int mapsAdded = 0;
                    foreach (var (fileName, xml) in pkg.MapSources)
                    {
                        string dir = Path.Combine(Settings.UserDir, "mapsources");
                        Directory.CreateDirectory(dir);
                        string tmp = Path.Combine(dir, Guid.NewGuid().ToString("N") + ".part");
                        File.WriteAllBytes(tmp, xml);
                        try { CustomMapSource.Load(tmp); }
                        catch (Exception ex) { File.Delete(tmp); pkg.Skipped.Add($"{fileName} (not a usable map: {ex.Message})"); continue; }
                        string baseName = Path.GetFileNameWithoutExtension(Path.GetFileName(fileName));
                        string mapDest = Path.Combine(dir, baseName + ".xml");
                        for (int n = 2; File.Exists(mapDest) && !File.ReadAllBytes(mapDest).SequenceEqual(xml); n++)
                            mapDest = Path.Combine(dir, $"{baseName} ({n}).xml");
                        if (File.Exists(mapDest)) File.Delete(tmp); else File.Move(tmp, mapDest);
                        mapsAdded++;
                    }
                    if (pkg.Events.Count == 0 && pkg.MapSources.Count == 0)
                    {
                        report.Add($"{Path.GetFileName(f)}: nothing to show" + (pkg.Skipped.Count > 0 ? $" (skipped {pkg.Skipped.Count} files)" : ""));
                        continue;
                    }
                    // Keep a copy so the package comes back next time the app starts.
                    Directory.CreateDirectory(PackageDir);
                    string dest = Path.Combine(PackageDir, Path.GetFileName(f));
                    if (!string.Equals(Path.GetFullPath(f), Path.GetFullPath(dest), StringComparison.OrdinalIgnoreCase)) File.Copy(f, dest, true);
                    AddPackage(dest, pkg);
                    opened.Add((dest, pkg));
                    all.AddRange(pkg.Events);
                    string line = $"{pkg.Name}: {pkg.Events.Count} items";
                    if (pkg.MapSources.Count > 0) line += $", {pkg.MapSources.Count} map sources (now on the Maps page)";
                    if (pkg.Skipped.Count > 0) line += $", {pkg.Skipped.Count} files not used";
                    report.Add(line);
                }
                catch (Exception ex) { report.Add($"{Path.GetFileName(f)}: {ex.Message}"); }
            }
            var located = all.Where(e => !(e.Lat == 0 && e.Lon == 0)).ToList();
            if (located.Count > 0)
            {
                var lats = located.SelectMany(e => e.Points.Count > 0 ? e.Points.Select(p => p.Lat) : new[] { e.Lat }).ToList();
                var lons = located.SelectMany(e => e.Points.Count > 0 ? e.Points.Select(p => p.Lon) : new[] { e.Lon }).ToList();
                double pad = Math.Max(0.003, Math.Max(lats.Max() - lats.Min(), lons.Max() - lons.Min()) * 0.1);
                _map.FollowSelf = false;
                _map.FitBounds(lats.Max() + pad, lats.Min() - pad, lons.Max() + pad, lons.Min() - pad);
            }
            _lastImportReport = string.Join("\n", report);
            ShowPage("packages");
            return opened;
        }

        string _lastImportReport;

        void BuildPackagesPage()
        {
            Side.Title = "Data packages";
            Side.Button("+ Import data package…", () => ImportDialog(), true);
            Side.Text("ATAK data packages (.zip), KML/KMZ overlays and CoT files. You can also drop files onto the map. Imported items stay on the map until you remove the package. Each import asks whether to open it only here or also publish it to your TAK Server Data Sync mission; removing a package here does not take it out of the mission.");
            if (!string.IsNullOrEmpty(_lastImportReport))
            {
                Side.Heading("Last import");
                Side.Text(_lastImportReport, Color.Gainsboro);
            }
            Side.Heading("On the map");
            if (_packages.Count == 0) Side.Text("None yet.");
            foreach (var (file, pkg) in _packages.ToList())
            {
                Side.Text($"{pkg.Name}  ({pkg.Events.Count} items)", Color.White);
                var p2 = pkg; string f2 = file;
                Side.Button("Show", () =>
                {
                    var pts = p2.Events.SelectMany(ev => ev.Points.Count > 0 ? ev.Points : new List<GeoPoint> { new GeoPoint(ev.Lat, ev.Lon) }).ToList();
                    if (pts.Count == 0) return;
                    double pad = Math.Max(0.003, Math.Max(pts.Max(p => p.Lat) - pts.Min(p => p.Lat), pts.Max(p => p.Lon) - pts.Min(p => p.Lon)) * 0.1);
                    _map.FollowSelf = false;
                    _map.FitBounds(pts.Max(p => p.Lat) + pad, pts.Min(p => p.Lat) - pad, pts.Max(p => p.Lon) + pad, pts.Min(p => p.Lon) - pad);
                }, half: true);
                Side.Button("Remove", () =>
                {
                    _store.RemovePackage(p2.Uid);
                    _packages.RemoveAll(x => x.pkg.Uid == p2.Uid);
                    try { if (f2.StartsWith(PackageDir, StringComparison.OrdinalIgnoreCase)) File.Delete(f2); } catch { }
                    ShowPage("packages");
                }, half: true);
                // v0.9.27: a package opened only here can still be published to the mission later.
                foreach (var m in PublishTargets())
                {
                    string m2 = m;
                    Side.Button("Publish to " + m, () => PublishPackage(f2, p2, m2));
                }
            }
        }

        // ---------- lifecycle ----------

        /// <summary>Shown as a banner once the window opens (e.g. what was moved over from the old app name).</summary>
        public string StartupNote;

        /// <summary>Shows StartupNote as a banner for 30 seconds (tap it to dismiss).</summary>
        public void ShowStartupNote()
        {
            if (string.IsNullOrEmpty(StartupNote)) return;
            _map.Toast = StartupNote; _map.ToastUntil = DateTime.UtcNow.AddSeconds(30); _map.ToastClicked = null;
            _map.Invalidate();
        }

        void OnLoad(object sender, EventArgs e)
        {
            StartFeeds();
            if (!OpenOnSatellite() && !string.IsNullOrEmpty(_settings.Imagery)) TryLoadImagery(_settings.Imagery, quiet: true);
            if (_settings.Elevation == TerrainElevation.Mode) FollowElevation(true);
            else if (!string.IsNullOrEmpty(_settings.Elevation)) TryLoadElevation(_settings.Elevation, quiet: true);
            LoadSavedPackages();
            LoadMarkers();
            if (_settings.ShowList) ShowPage("contacts");
            ShowStartupNote();
            if (AppLog.Dir == null) AppLog.Start();
            AppLog.Info(Settings.AppTitle + " window open, settings " + _settings.Path + ", program " + Application.ExecutablePath);
            _lastCrash = AppLog.TakeCrash();
            if (_lastCrash != null && string.IsNullOrEmpty(StartupNote))
            {
                AppLog.Add("The last run closed with an error.");
                _map.Toast = "TABTAK closed with an error last time. Tap here to report it.";
                _map.ToastUntil = DateTime.UtcNow.AddSeconds(30);
                _map.ToastClicked = OpenBugReport;
            }
            StartPlugins();
            _timer.Start();
        }

        void StartFeeds()
        {
            foreach (var f in _feeds) f.Dispose();
            _feeds.Clear();
            UdpFeed.AllowedSources = _settings.AllowedSourceList();
            _feeds.Add(new UdpFeed(_settings.SelfPort, FeedRole.Self, _store));
            if (_settings.TeamPort != _settings.SelfPort) _feeds.Add(new UdpFeed(_settings.TeamPort, FeedRole.Team, _store));
            foreach (var p in _settings.ExtraPortList().Where(p => p != _settings.SelfPort && p != _settings.TeamPort))
                _feeds.Add(new UdpFeed(p, FeedRole.Team, _store));
            if (_settings.ListenSaMulticast) _feeds.Add(new UdpFeed(6969, FeedRole.Team, _store, "239.2.3.1"));
            foreach (var f in _feeds) f.Start();
            foreach (var f in _feeds)
                if (f.Error != null) AppLog.Warn("Listening: " + f.Describe()); else AppLog.Info("Listening: " + f.Describe());
            if (UdpFeed.AllowedSources.Length > 0) AppLog.Info("Also accepting CoT from: " + string.Join(", ", UdpFeed.AllowedSources));
            _map.Tag = $"{_settings.SelfPort} / CoT port {_settings.TeamPort}";
            var bad = _feeds.FirstOrDefault(f => f.Error != null);
            _map.Warning = bad == null ? null : $"UDP {bad.Port}: {bad.Error}";
            _dirty = true;
        }

        string _loggedTak, _loggedWarning, _loggedMission; bool _loggedInArma;

        void OnTick(object sender, EventArgs e)
        {
            // What a bug report's log shows: TAK Server state and map warnings as they change.
            if (_tak.Status != _loggedTak) { _loggedTak = _tak.Status; if (_settings.TakServer) AppLog.Add("TAK Server: " + _loggedTak); }
            if (_map.Warning != _loggedWarning) { _loggedWarning = _map.Warning; if (_loggedWarning != null) AppLog.Warn("Warning: " + _loggedWarning); }
            if (_tak.MissionStatus != _loggedMission) { _loggedMission = _tak.MissionStatus; if (!string.IsNullOrEmpty(_loggedMission)) AppLog.Info("TAK Data Sync: " + _loggedMission); }
            if (InArma != _loggedInArma) { _loggedInArma = InArma; AppLog.Info(_loggedInArma ? "In an Arma mission (own position arriving from ArmaTAK)." : "Not in an Arma mission (no own position from ArmaTAK for 60 s)."); }
            if (_store.Expire()) _dirty = true;
            EmergencyTick();
            MedevacTick();
            PluginTick();
            UpdateTick();
            // Joining or leaving an Arma mission switches between ArmaTAK's account and the built-in one.
            if (DateTime.UtcNow - _takChosenAt > TimeSpan.FromSeconds(2)) UseTakServer();
            // On the TAK Server, our position goes there too, so TAK users and Zeus see us.
            if (_tak.Connected && _store.Self?.Event is CotEvent me && DateTime.UtcNow - _takSelfSent > TimeSpan.FromSeconds(5))
            {
                _takSelfSent = DateTime.UtcNow;
                _tak.Send(TakFraming.SelfReport(me, MyName, Settings.AppVersion));
            }
            // Tell ArmaTAK when we are on the TAK Server (every 30 s, and at once when that changes), so its relays
            // stop doubling what the server already carries.
            if (_tak.Connected != _takLinkSent || (_tak.Connected && DateTime.UtcNow - _takLinkSentAt > TimeSpan.FromSeconds(30)))
            {
                _takLinkSent = _tak.Connected; _takLinkSentAt = DateTime.UtcNow;
                CotWriter.Send(_settings.ChatHost, _settings.ChatPort, CotWriter.TakLinkStatus(_takLinkSent, _store.Self?.Event?.Uid));
            }
            if (_store.World != null && _store.World != _appliedWorld) FollowTerrain(_store.World);
            // No terrain name from ArmaTAK: pick the terrain's elevation by our position, now and then.
            if (CurrentWorld == null && _settings.Elevation == TerrainElevation.Mode && DateTime.UtcNow - _elevChecked > TimeSpan.FromSeconds(2))
            { _elevChecked = DateTime.UtcNow; FollowElevation(false); }
            if (_dirty || _store.Version != _drawnVersion || _map.FollowSelf)
            {
                _dirty = false;
                _drawnVersion = _store.Version;
                _map.Invalidate();
            }
            if (_refreshPage != null) { _refreshPage(); _map.Invalidate(); }
            // Belt and braces: if the host changed our size without us noticing, lay out again.
            if (_map.Width != ClientSize.Width || _map.Height != ClientSize.Height) LayoutChildren();
        }

        // ---------- layers ----------

        static IEnumerable<string> MapSourceDirs => new[]
        {
            Path.Combine(Settings.ExeDir, "mapsources"),
            Path.Combine(Settings.UserDir, "mapsources"),
        };

        void AddMapSource()
        {
            using (var dlg = new OpenFileDialog { Title = "Add online map source", Filter = "ATAK map sources|*.xml|All files|*.*", Multiselect = true })
            {
                if (dlg.ShowDialog(this) != DialogResult.OK) return;
                string dir = Path.Combine(Settings.UserDir, "mapsources");
                string first = null;
                foreach (var f in dlg.FileNames)
                {
                    try
                    {
                        CustomMapSource.Load(f); // validate before keeping it
                        Directory.CreateDirectory(dir);
                        string dest = Path.Combine(dir, Path.GetFileName(f));
                        if (!string.Equals(Path.GetFullPath(f), Path.GetFullPath(dest), StringComparison.OrdinalIgnoreCase)) File.Copy(f, dest, true);
                        first = first ?? dest;
                    }
                    catch (Exception ex)
                    {
                        Notify(Path.GetFileName(f) + ": " + ex.Message, "Not a map source");
                    }
                }
                if (first != null && TryLoadImagery(first, false)) _settings.Imagery = first;
            }
        }

        void OpenImagery()
        {
            using (var dlg = new OpenFileDialog { Title = "Open basemap imagery", Filter = "Georeferenced images and MBTiles|*.tif;*.tiff;*.png;*.jpg;*.jpeg;*.mbtiles|All files|*.*" })
                if (dlg.ShowDialog(this) == DialogResult.OK && TryLoadImagery(dlg.FileName, false))
                { _settings.Imagery = dlg.FileName; AddMyMap(dlg.FileName); }
        }

        void OpenMbTiles()
        {
            using (var dlg = new OpenFileDialog { Title = "Open MBTiles", Filter = "MBTiles|*.mbtiles|All files|*.*" })
                if (dlg.ShowDialog(this) == DialogResult.OK && TryLoadImagery(dlg.FileName, false))
                { _settings.Imagery = dlg.FileName; AddMyMap(dlg.FileName); }
        }

        void OpenTileFolder()
        {
            using (var dlg = new FolderBrowserDialog { Description = "Choose the tile folder (the one that contains the zoom-level folders 0, 1, 2 …)" })
                if (dlg.ShowDialog(this) == DialogResult.OK && TryLoadImagery(dlg.SelectedPath, false))
                { _settings.Imagery = dlg.SelectedPath; AddMyMap(dlg.SelectedPath); }
        }

        bool TryLoadImagery(string path, bool quiet)
        {
            try
            {
                Cursor = Cursors.WaitCursor;
                IMapLayer layer;
                string note = "";
                if (Directory.Exists(path))
                {
                    bool? tms = _settings.ImageryTms == "true" ? true : _settings.ImageryTms == "false" ? false : (bool?)null;
                    layer = new TileFolderLayer(path, tms);
                }
                else if (Path.GetExtension(path).Equals(".mbtiles", StringComparison.OrdinalIgnoreCase))
                {
                    var mb = new MbTilesLayer(path);
                    note = "";
                    layer = mb;
                }
                else if (Path.GetExtension(path).Equals(".xml", StringComparison.OrdinalIgnoreCase))
                {
                    var ol = new OnlineTileLayer(path, Path.Combine(Settings.UserDir, "tilecache"));
                    ol.TileLoaded += () => _dirty = true;
                    layer = ol;
                }
                else
                {
                    var gi = new GeoImageLayer(path);
                    note = gi.Note;
                    layer = gi;
                }
                foreach (var old in _map.Layers.Where(l => !(l is ReliefLayer)).ToList()) { _map.Layers.Remove(old); old.Dispose(); }
                _map.Layers.Insert(0, layer);
                if (!quiet && layer.Bounds != null) { var b = layer.Bounds; _map.FitBounds(b[0], b[1], b[2], b[3]); }
                if (!quiet && note != "") Notify(note, "Imagery");
                AppLog.Info("Map: " + path + (layer is OnlineTileLayer ol2 ? " (" + ol2.Describe() + ")" : "") + (note != "" ? " - " + note : ""));
                _dirty = true;
                return true;
            }
            catch (Exception ex)
            {
                AppLog.Error("Map not opened: " + path, ex);
                if (!quiet) Notify(ex.Message, "Could not open imagery");
                return false;
            }
            finally { Cursor = Cursors.Default; }
        }

        void OpenElevation()
        {
            using (var dlg = new OpenFileDialog { Title = "Open elevation", Filter = "Elevation (DTED, GeoTIFF, ASCII grid)|*.dt0;*.dt1;*.dt2;*.tif;*.tiff;*.asc|All files|*.*" })
                if (dlg.ShowDialog(this) == DialogResult.OK && TryLoadElevation(dlg.FileName, false))
                { _settings.Elevation = dlg.FileName; _settings.Save(); _elevKey = null; _elevNote = null; }
        }

        void ChooseElevationFolder()
        {
            using (var dlg = new FolderBrowserDialog { Description = "Folder with one sub-folder of DTED per terrain (worldName), e.g. C:\\TABTAK\\Elevation", SelectedPath = TerrainElevation.Root(_settings) })
                if (dlg.ShowDialog(this) == DialogResult.OK)
                {
                    _settings.ElevationFolder = dlg.SelectedPath;
                    UseElevation(TerrainElevation.Mode);
                }
        }

        bool TryLoadElevation(string path, bool quiet)
        {
            try
            {
                Cursor = Cursors.WaitCursor;
                var layer = new ReliefLayer(path);
                SetRelief(layer);
                AppLog.Info($"Elevation: {path} ({layer.Grid.Width} × {layer.Grid.Height} cells)");
                if (!quiet)
                {
                    if (!_map.Layers.Any(l => !(l is ReliefLayer))) { var b = layer.Bounds; _map.FitBounds(b[0], b[1], b[2], b[3]); }
                    string msg = $"{layer.Grid.Width} × {layer.Grid.Height} cells, {Units.Ft(layer.Grid.Min)} to {Units.FtMsl(layer.Grid.Max)}.";
                    if (layer.Grid.Note != "") msg += "\n\n" + layer.Grid.Note;
                    Notify(msg, "Elevation loaded");
                }
                _dirty = true;
                return true;
            }
            catch (Exception ex)
            {
                AppLog.Error("Elevation not opened: " + path, ex);
                if (!quiet) Notify(ex.Message, "Could not open elevation");
                return false;
            }
            finally { Cursor = Cursors.Default; }
        }

        void ClearLayers()
        {
            foreach (var l in _map.Layers) l.Dispose();
            _map.Layers.Clear();
            _map.Elevation = null;
            _settings.Imagery = ""; _settings.Elevation = ""; _elevKey = null; _elevNote = null;
            _dirty = true;
        }

        void RegisterTablet()
        {
            try
            {
                string path = FieldTablet.Register();
                AppLog.Info("Field Tablet entry written: " + path);
                Notify("Registered with Rabbit Field Tablet:\n" + path +
                    "\n\nIn the tablet, reopen Start or the app folder, then install TABTAK from the App Library.",
                    "Field Tablet");
            }
            catch (Exception ex)
            {
                Notify(ex.Message, "Could not register");
            }
        }

        void OnClosing(object sender, FormClosingEventArgs e)
        {
            AppLog.Info("Window closing (" + e.CloseReason + ").");
            _timer.Stop();
            StopPlugins();
            foreach (var f in _feeds) f.Dispose();
            _tak.Dispose();
            _settings.Lat = _map.View.CenterLat; _settings.Lon = _map.View.CenterLon; _settings.Zoom = _map.View.Zoom;
            _settings.HiddenLayers = LayerFilter.Save();
            _settings.Labels = _map.ShowLabels; _settings.Trails = _map.ShowTrails; _settings.PanPad = _map.ShowPanPad; _settings.Pointer = _map.PointerMode; _settings.RangeBearing = _map.ShowRangeBearing; _settings.RangeBearingLabel = _map.RbLabelPlace;
            _settings.WorldMap = _map.ShowWorld; _settings.ImageryOutline = _map.ShowImageryOutline;
            _settings.MgrsGrid = _map.ShowMgrsGrid;
            _settings.ShowList = _page == "contacts";
            _settings.Save();
        }

        public void BringToFront2()
        {
            if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
            Activate();
        }
    }
}
