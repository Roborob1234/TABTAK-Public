using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Linq;
using System.Threading;
using System.Windows.Forms;

namespace ArmaTakMap
{
    /// <summary>The map: basemap layers, CoT drawings and contacts, on-map buttons for tablet use.</summary>
    public class MapView : Control
    {
        public readonly Viewport View = new Viewport { CenterLat = 39.85, CenterLon = 25.2, Zoom = 10 };
        public readonly List<IMapLayer> Layers = new List<IMapLayer>();
        public TrackStore Store;
        public ElevationGrid Elevation;
        public bool ShowLabels = true, ShowTrails = true, FollowSelf;
        public string SelectedUid;

        public event Action<double, double> CursorMoved;
        public event Action SelectionChanged;
        public event Action ViewChanged;
        public event Action MenuClicked;
        /// <summary>v0.9.31: the "N hidden" pill of the layer filter was tapped.</summary>
        public event Action FilterClicked;
        /// <summary>v0.9.31: items the layer filter hid on the last paint (0 = nothing hidden, no pill).</summary>
        public int FilterHiddenCount { get; private set; }
        public RectangleF FilterPillRect { get; private set; }
        /// <summary>Items hidden that are not tracks (plugin layers' items).</summary>
        public Func<int> HiddenElsewhere;

        /// <summary>How many map items the layer filter hides right now (tracks and plugin items).</summary>
        public int CountHidden()
        {
            if (LayerFilter.Hidden.Count == 0) return 0;
            var all = Store?.Snapshot() ?? new List<Track>();
            return all.Count(t => Drawable(t.Event)) - Visible(all).Count(t => Drawable(t.Event)) + (HiddenElsewhere?.Invoke() ?? 0);
        }

        /// <summary>The tracks the layer filter lets through (self and the selected item always).</summary>
        public List<Track> Visible(List<Track> tracks)
        {
            if (LayerFilter.Hidden.Count == 0) return tracks;
            string self = Store?.SelfUid, own = Store?.OwnPackage;
            return tracks.Where(t => LayerFilter.Shown(t, self, SelectedUid, own)).ToList();
        }

        /// <summary>Tools pinned to the top bar, left to right (the menu button is always last).</summary>
        public List<ToolDef> TopTools = new List<ToolDef>();
        public bool ShowPanPad = true;

        /// <summary>
        /// The tablet pointer. Inside Rabbit Field Tablet with the mission bridge, Arma keeps focus and the tablet
        /// draws its own pointer in its page, which sits behind a hosted Windows app, and passes mouse input on
        /// without moving the Windows cursor. So the map draws a pointer itself: "auto" when the input does not
        /// come from the real cursor or Arma has focus, "on" always, "off" never.
        /// </summary>
        public string PointerMode = "auto";
        /// <summary>Range and bearing line from own position to the cursor, like ATAK's R&amp;B line.</summary>
        public bool ShowRangeBearing;
        /// <summary>The world basemap (Natural Earth) behind the imagery, and the outline of the imagery's coverage.</summary>
        public bool ShowWorld = true, ShowImageryOutline = true;
        /// <summary>v0.9.33: MGRS grid lines with labels, their colour, and the place "Go to" found (drawn until cleared).</summary>
        public bool ShowMgrsGrid;
        public Color GridColor = Color.White;
        public GoToParser.Place GotoMark;
        /// <summary>v0.9.33: tapping the grid readout (bottom left) opens Go to.</summary>
        public event Action GotoClicked;
        /// <summary>The grid drawn last (for the release check): its spacing, lines and edge labels.</summary>
        public MgrsGrid.Result LastGrid;
        public readonly List<(string Text, RectangleF Rect)> GridLabels = new List<(string, RectangleF)>();
        /// <summary>Shown when the view misses the imagery (zoomed out past it, or looking elsewhere); tapping it zooms to the imagery.</summary>
        public string ImageryHint;
        RectangleF _imageryHintRect;
        public RectangleF ImageryHintRect => _imageryHintRect;
        /// <summary>Where the R&amp;B readout goes: "corner" (bottom left, above the grid readout) or "cursor" (beside the cursor).</summary>
        public string RbLabelPlace = "corner";
        /// <summary>The last range/bearing drawn (metres, degrees true), for checks; NaN when none.</summary>
        public double RbRange = double.NaN, RbBearing = double.NaN;
        public RectangleF RbLabelRect;
        public static Func<Point> RealCursor = () => Control.MousePosition;
        public static Func<bool> GameHasFocus = ArmaInForeground;
        public bool PointerShown => _ptrShown;
        public Point PointerAt => _ptr;
        Point _ptr; bool _ptrShown;
        /// <summary>Shown at the top of the map in orange, e.g. a port that couldn't be opened.</summary>
        public string Warning;
        /// <summary>
        /// v0.9.32 emergency banners under the top bar (red, flashing): our own alert while it is being sent, and each
        /// alert someone else raised. Set by MainForm; drawn above the warning and toast.
        /// </summary>
        public List<AlertBanner> AlertBanners = new List<AlertBanner>();
        /// <summary>Where emergencies are: a pulsing red ring and a label on the map.</summary>
        public List<(double Lat, double Lon, string Label)> AlertMarks = new List<(double, double, string)>();
        readonly List<(RectangleF Rect, RectangleF Dismiss, AlertBanner Banner)> _alertRects = new List<(RectangleF, RectangleF, AlertBanner)>();
        /// <summary>Where each banner was drawn (release checks).</summary>
        public List<(RectangleF Rect, RectangleF Dismiss, string Text)> AlertBannerRects => _alertRects.Select(x => (x.Rect, x.Dismiss, x.Banner.Text)).ToList();
        /// <summary>A short notice under the top bar (new chat message ...), shown until ToastUntil.</summary>
        public string Toast; public DateTime ToastUntil; public Action ToastClicked;
        /// <summary>When set, the next tap on the map calls PlaceAt instead of selecting.</summary>
        public Action<double, double> PlaceAt;
        public string PlaceHint = "Tap the map to place a marker";
        /// <summary>While set, taps on the map draw this shape (Shapes tool).</summary>
        public ShapeTool Drawing;
        /// <summary>Escape with nothing drawn yet ends drawing.</summary>
        public Action DrawingEnded;
        bool _freeDrag;
        RectangleF _toastRect;
        double _cursorLat = double.NaN, _cursorLon = double.NaN;

        Point _down, _last;
        bool _dragging, _mouseDown;
        DateTime _downUtc;

        /// <summary>
        /// Right-click (or a long press, for the tablet) on a contact or marker: the items for its context menu, or null
        /// for none (v0.9.15: "9-line on this…" on hostiles). The menu is drawn by the map like the rest of the UI.
        /// </summary>
        public Func<CotEvent, List<(string Label, Action Run)>> ContextItems;
        /// <summary>v0.9.28: right-click / long press on an empty spot: plugins' entries for that spot, or null.</summary>
        public Func<double, double, List<(string Label, Action Run)>> MapContextItems;
        /// <summary>v0.9.28: plugins' map layers, drawn over drawings and under contacts.</summary>
        public Action<Graphics, Viewport, float> PluginOverlay;
        /// <summary>v0.9.28: a tap on a plugin's map item (true when one took it).</summary>
        public Func<Point, Viewport, float, bool> PluginTap;
        List<(string Label, Action Run)> _ctxItems;
        PointF _ctxAt;
        readonly List<RectangleF> _ctxRects = new List<RectangleF>();
        public string ContextUid { get; private set; }
        /// <summary>The open context menu's items (label and where it is drawn), for the release check.</summary>
        public List<(string Label, RectangleF Rect)> ContextMenu => _ctxItems == null ? null : _ctxItems.Select((x, i) => (x.Label, i < _ctxRects.Count ? _ctxRects[i] : RectangleF.Empty)).ToList();
        public static double LongPressSeconds = 0.6;
        readonly List<(Rectangle rect, string id)> _buttons = new List<(Rectangle, string)>();
        float _dpi = 1f;

        static readonly Color Bg = Color.FromArgb(28, 34, 44);
        static readonly Color FriendlyFill = Color.FromArgb(128, 224, 255);
        static readonly Color HostileFill = Color.FromArgb(255, 128, 128);
        static readonly Color NeutralFill = Color.FromArgb(170, 255, 170);
        static readonly Color UnknownFill = Color.FromArgb(255, 255, 128);

        public MapView()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint |
                     ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
            BackColor = Bg;
            TabStop = true;
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            using (var g = CreateGraphics()) _dpi = g.DpiX / 96f;
            Side.Dpi = _dpi;
        }

        float S(float v) => v * _dpi;
        /// <summary>Screen pixels per unscaled pixel (96 dpi = 1).</summary>
        public float DpiScale => _dpi;

        /// <summary>The side panel, drawn on the right of this control. The map uses the rest.</summary>
        public readonly SidePanel Side = new SidePanel();
        public int SideWidth => Side.Open ? Math.Min(Math.Max((int)S(300), (int)(Width * 0.36)), Math.Max((int)S(240), Width - (int)S(160))) : 0;
        /// <summary>Width of the map area, left of the side panel.</summary>
        int VW => Math.Max(1, Width - SideWidth);
        bool _sideDrag;

        // ---------- view control ----------

        public void ZoomBy(double delta, Point? about = null)
        {
            var p = about ?? new Point(VW / 2, Height / 2);
            View.FromScreen(p.X, p.Y, out double lat, out double lon);
            View.Zoom = Math.Max(1, Math.Min(22, View.Zoom + delta));
            // keep the point under the cursor fixed
            var after = View.ToScreen(lat, lon);
            Pan(after.X - p.X, after.Y - p.Y);
        }

        public void Pan(double dx, double dy)
        {
            View.FromScreen(VW / 2.0 + dx, Height / 2.0 + dy, out double lat, out double lon);
            View.CenterLat = Math.Max(-85, Math.Min(85, lat));
            View.CenterLon = ((lon + 540) % 360) - 180;
            Invalidate();
            ViewChanged?.Invoke();
        }

        public void CenterOn(double lat, double lon)
        {
            View.CenterLat = lat; View.CenterLon = lon;
            Invalidate();
            ViewChanged?.Invoke();
        }

        public void FitBounds(double n, double s, double e, double w)
        {
            View.CenterLat = (n + s) / 2; View.CenterLon = (e + w) / 2;
            for (double z = 20; z >= 1; z -= 0.25)
            {
                WebMercator.ToPixel(n, w, z, out double x0, out double y0);
                WebMercator.ToPixel(s, e, z, out double x1, out double y1);
                if (Math.Abs(x1 - x0) <= VW * 0.9 && Math.Abs(y1 - y0) <= Height * 0.9) { View.Zoom = z; break; }
            }
            Invalidate();
            ViewChanged?.Invoke();
        }

        public bool CenterOnSelf()
        {
            var self = Store?.Self;
            if (self == null) return false;
            CenterOn(self.Event.Lat, self.Event.Lon);
            return true;
        }

        public bool FitAll()
        {
            var tracks = Store == null ? null : Visible(Store.Snapshot()).Where(t => t.Event.Type.StartsWith("a-") || t.Event.IsDrawing).ToList();
            if (tracks != null && tracks.Count > 0)
            {
                double n = tracks.Max(t => t.Event.Lat), s = tracks.Min(t => t.Event.Lat);
                double e = tracks.Max(t => t.Event.Lon), w = tracks.Min(t => t.Event.Lon);
                double pad = Math.Max(0.005, Math.Max(n - s, e - w) * 0.1);
                FitBounds(n + pad, s - pad, e + pad, w - pad);
                return true;
            }
            var b = Layers.Select(l => l.Bounds).FirstOrDefault(x => x != null);
            if (b != null) { FitBounds(b[0], b[1], b[2], b[3]); return true; }
            return false;
        }

        // ---------- input ----------

        protected override bool IsInputKey(Keys keyData)
            => keyData == Keys.Left || keyData == Keys.Right || keyData == Keys.Up || keyData == Keys.Down || base.IsInputKey(keyData);

        protected override void OnKeyPress(KeyPressEventArgs e)
        {
            if (Side.Open && Side.KeyChar(e.KeyChar)) { e.Handled = true; Invalidate(); return; }
            base.OnKeyPress(e);
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (Side.Open && Side.Focused != null) { base.OnKeyDown(e); return; } // typing goes to the field

            int step = Math.Max(VW, Height) / 6;
            switch (e.KeyCode)
            {
                case Keys.Left: FollowSelf = false; Pan(-step, 0); break;
                case Keys.Right: FollowSelf = false; Pan(step, 0); break;
                case Keys.Up: FollowSelf = false; Pan(0, -step); break;
                case Keys.Down: FollowSelf = false; Pan(0, step); break;
                case Keys.Add: case Keys.Oemplus: case Keys.PageUp: ZoomBy(1); break;
                case Keys.Subtract: case Keys.OemMinus: case Keys.PageDown: ZoomBy(-1); break;
                case Keys.F7: CenterOnSelf(); break;
                case Keys.Escape:
                    if (_ctxItems != null) CloseContextMenu();
                    else if (PlaceAt != null) { PlaceAt = null; Invalidate(); }
                    else if (Drawing != null) { if (Drawing.Pts.Count > 0) Drawing.Reset(); else DrawingEnded?.Invoke(); Invalidate(); }
                    else Select(null);
                    break;
                default: base.OnKeyDown(e); return;
            }
            e.Handled = true;
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            TrackPointer(e.Location);
            Focus();
            _sideDrag = Side.Contains(e.Location);
            _down = _last = e.Location; _dragging = false; _mouseDown = true; _downUtc = DateTime.UtcNow;
            base.OnMouseDown(e);
        }

        void TrackPointer(Point p)
        {
            bool show = PointerMode == "on";
            if (PointerMode == "auto")
            {
                try
                {
                    var real = PointToClient(RealCursor());
                    show = Math.Abs(real.X - p.X) > 3 || Math.Abs(real.Y - p.Y) > 3 || GameHasFocus();
                }
                catch { show = false; }
            }
            if (_ptrShown) Invalidate(PointerRect(_ptr));
            _ptr = p; _ptrShown = show;
            if (show) Invalidate(PointerRect(p));
        }

        public void HidePointer() { if (_ptrShown) { _ptrShown = false; Invalidate(PointerRect(_ptr)); } }

        Rectangle PointerRect(Point p) => Rectangle.Union(new Rectangle(p.X - 2, p.Y - 2, (int)S(18) + 6, (int)S(26) + 6),
            new Rectangle(p.X - (int)S(12), p.Y - (int)S(12), (int)S(24) + 2, (int)S(24) + 2));

        /// <summary>The point is over the map itself, not the side panel or a button.</summary>
        public bool OverMap(Point p) => !Side.Contains(p) && !_buttons.Any(b => b.rect.Contains(p));

        /// <summary>Rob (v0.8.8): over the map the pointer is a small black + crosshair.</summary>
        public static readonly Color CrosshairColor = Color.Black;

        static void DrawCrosshair(Graphics g, float x, float y, float arm, float width)
        {
            var st = g.Save();
            g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.None;
            // A thin white edge keeps the black cross visible on dark imagery and the world map's sea.
            using (var halo = new Pen(Color.FromArgb(200, 255, 255, 255), width + 2))
            using (var pen = new Pen(CrosshairColor, width))
            {
                g.DrawLine(halo, x - arm - 1, y, x + arm + 1, y); g.DrawLine(halo, x, y - arm - 1, x, y + arm + 1);
                g.DrawLine(pen, x - arm, y, x + arm, y); g.DrawLine(pen, x, y - arm, x, y + arm);
            }
            g.Restore(st);
        }

        static Cursor _cross;
        [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
        struct ICONINFO { public bool fIcon; public int xHotspot, yHotspot; public IntPtr hbmMask, hbmColor; }
        [System.Runtime.InteropServices.DllImport("user32.dll")] static extern IntPtr CreateIconIndirect(ref ICONINFO icon);
        [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool GetIconInfo(IntPtr hIcon, out ICONINFO info);

        /// <summary>The Windows cursor over the map: the same small black +, hot spot in the middle.</summary>
        Cursor CrossCursor()
        {
            if (_cross != null) return _cross;
            try
            {
                int n = (int)Math.Round(S(17)) | 1, c = n / 2;
                using (var bmp = new Bitmap(n, n, System.Drawing.Imaging.PixelFormat.Format32bppArgb))
                {
                    using (var g = Graphics.FromImage(bmp)) DrawCrosshair(g, c, c, c - 1, Math.Max(1, (int)Math.Round(S(1.4f))));
                    IntPtr h = bmp.GetHicon();
                    GetIconInfo(h, out var info);
                    info.fIcon = false; info.xHotspot = c; info.yHotspot = c;
                    _cross = new Cursor(CreateIconIndirect(ref info));
                }
            }
            catch { _cross = Cursors.Cross; }
            return _cross;
        }

        void UpdateCursor(Point p)
        {
            var want = OverMap(p) ? CrossCursor() : Cursors.Default;
            if (Cursor != want) Cursor = want;
        }

        void DrawPointer(Graphics g)
        {
            if (OverMap(_ptr)) { DrawCrosshair(g, _ptr.X, _ptr.Y, (int)S(7), Math.Max(1, (int)Math.Round(S(1.6f)))); return; }
            float k = S(1);
            var pts = new[] { new PointF(0, 0), new PointF(0, 19), new PointF(4.6f, 14.8f), new PointF(7.8f, 22), new PointF(11, 20.6f), new PointF(7.9f, 13.6f), new PointF(14, 13.6f) }
                .Select(q => new PointF(_ptr.X + q.X * k, _ptr.Y + q.Y * k)).ToArray();
            var st = g.Save();
            g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            using (var pen = new Pen(Color.Black, Math.Max(1.5f, 1.5f * k)) { LineJoin = System.Drawing.Drawing2D.LineJoin.Round })
            { g.FillPolygon(Brushes.White, pts); g.DrawPolygon(pen, pts); }
            g.Restore(st);
        }

        [System.Runtime.InteropServices.DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
        [System.Runtime.InteropServices.DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint pid);
        static uint _fgPid; static bool _fgArma;

        /// <summary>Arma (arma3_x64 / arma3) is the foreground window, as with the tablet's mission bridge.</summary>
        static bool ArmaInForeground()
        {
            try
            {
                GetWindowThreadProcessId(GetForegroundWindow(), out uint pid);
                if (pid != _fgPid)
                {
                    _fgPid = pid;
                    string n = System.Diagnostics.Process.GetProcessById((int)pid).ProcessName;
                    _fgArma = n.StartsWith("arma3", StringComparison.OrdinalIgnoreCase);
                }
                return _fgArma;
            }
            catch { return false; }
        }

        const int WM_MOUSEMOVE = 0x0200, MK_LBUTTON = 0x0001, MK_RBUTTON = 0x0002;
        int _moveKeys;

        /// <summary>
        /// v0.9.17 (Rob: map drag in the Field Tablet very laggy). With Arma in the foreground the tablet
        /// posts WM_MOUSEMOVE to TABTAK with the held buttons in wParam, but WinForms builds e.Button from
        /// this thread's key state, which never sees the real button. Keep the message's own buttons.
        /// </summary>
        protected override void WndProc(ref Message m)
        {
            if (m.Msg == WM_MOUSEMOVE) _moveKeys = (int)(m.WParam.ToInt64() & 0xFFFF);
            base.WndProc(ref m);
        }

        /// <summary>Buttons held for this move: the real ones, or those the tablet put in the posted message.</summary>
        public static MouseButtons HeldButtons(MouseButtons real, int moveKeys)
        {
            var b = real;
            if ((moveKeys & MK_LBUTTON) != 0) b |= MouseButtons.Left;
            if ((moveKeys & MK_RBUTTON) != 0) b |= MouseButtons.Right;
            return b;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            TrackPointer(e.Location);
            UpdateCursor(e.Location);
            if (_mouseDown && _sideDrag)
            {
                if (!_dragging && Math.Abs(e.Y - _down.Y) > 6) _dragging = true;
                if (_dragging) { Side.DragScroll(e.Y - _last.Y); Invalidate(); }
                _last = e.Location;
                return;
            }
            if (Side.Contains(e.Location)) { base.OnMouseMove(e); return; }
            View.FromScreen(e.X, e.Y, out double lat, out double lon);
            if (_mouseDown && (HeldButtons(e.Button, _moveKeys) & (MouseButtons.Left | MouseButtons.Right)) != 0)
            {
                if (!_dragging && (Math.Abs(e.X - _down.X) > 4 || Math.Abs(e.Y - _down.Y) > 4))
                {
                    _dragging = true;
                    // Free draw with a drag draws instead of panning.
                    if (Drawing != null && Drawing.Kind == "free" && !Drawing.Following && OverMap(_down))
                    {
                        View.FromScreen(_down.X, _down.Y, out double dlat, out double dlon);
                        Drawing.DragStart(dlat, dlon); _freeDrag = true;
                    }
                    else FollowSelf = false;
                }
                if (_dragging && !_freeDrag) Pan(_last.X - e.X, _last.Y - e.Y);
            }
            _last = e.Location;
            _cursorLat = lat; _cursorLon = lon;
            CursorMoved?.Invoke(lat, lon);
            if (Drawing != null) { Drawing.Move(lat, lon, View.MetersPerPixel * S(3)); Invalidate(); }
            else if (ShowRangeBearing && Store?.Self != null) Invalidate();
            else if (!_dragging) Invalidate(new Rectangle(0, Height - (int)S(90), (int)S(520), (int)S(90)));
            base.OnMouseMove(e);
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            bool click = _mouseDown && !_dragging;
            if (_freeDrag && Drawing != null) { View.FromScreen(e.X, e.Y, out double ulat, out double ulon); Drawing.DragEnd(ulat, ulon); Invalidate(); }
            _freeDrag = false;
            _mouseDown = false; _dragging = false;
            bool longPress = click && e.Button == MouseButtons.Left && (DateTime.UtcNow - _downUtc).TotalSeconds >= LongPressSeconds;
            if (click && _ctxItems != null && e.Button == MouseButtons.Left)
            {
                // A tap while the context menu is open runs the item under it, or just closes the menu.
                int i = _ctxRects.FindIndex(r => r.Contains(e.Location));
                var items = _ctxItems; CloseContextMenu();
                if (i >= 0 && i < items.Count) items[i].Run();
            }
            else if (click && !_sideDrag && (e.Button == MouseButtons.Right || longPress) && OpenContextMenu(e.Location)) { }
            else if (click && e.Button == MouseButtons.Left)
            {
                if (_sideDrag) { Side.Click(e.Location); Invalidate(); }
                else HandleClick(e.Location);
            }
            _sideDrag = false;
            base.OnMouseUp(e);
        }

        /// <summary>
        /// v0.9.17 (Rob: the cursor disappears behind the tablet and reappears). A move posted by the tablet
        /// makes WinForms track mouse-leave, and as the real cursor is not over TABTAK, Windows answers with
        /// WM_MOUSELEAVE straight away, which hid the drawn pointer after every move. While Arma is in front,
        /// keep the pointer unless it was last seen at the window's edge (it really left).
        /// </summary>
        public bool KeepPointerOnLeave()
        {
            if (!_ptrShown || PointerMode == "off") return false;
            bool tabletInput;
            try { tabletInput = GameHasFocus(); } catch { tabletInput = false; }
            if (!tabletInput) return false;
            int edge = (int)S(12);
            return _ptr.X > edge && _ptr.Y > edge && _ptr.X < Width - edge && _ptr.Y < Height - edge;
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            if (KeepPointerOnLeave()) { base.OnMouseLeave(e); return; }
            _cursorLat = double.NaN;
            HidePointer();
            Invalidate();
            base.OnMouseLeave(e);
        }

        protected override void OnMouseDoubleClick(MouseEventArgs e)
        {
            if (Side.Contains(e.Location)) { Side.Click(e.Location); Invalidate(); return; }
            if (_buttons.Any(b => b.rect.Contains(e.Location))) return;
            FollowSelf = false;
            ZoomBy(1, e.Location);
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            if (Side.Contains(e.Location)) { Side.Wheel(e.Delta); Invalidate(); return; }
            ZoomBy(e.Delta / 120.0 * 0.5, e.Location);
        }

        void HandleClick(Point p)
        {
            foreach (var (rect, id) in _buttons)
            {
                if (!rect.Contains(p)) continue;
                switch (id)
                {
                    case "in": ZoomBy(1); break;
                    case "out": ZoomBy(-1); break;
                    case "self": FollowSelf = !FollowSelf; if (FollowSelf && !CenterOnSelf()) FollowSelf = false; break;
                    case "north": break; // the map is always north-up
                    case "menu": MenuClicked?.Invoke(); break;
                    case "filter": FilterClicked?.Invoke(); break;
                    case "goto": GotoClicked?.Invoke(); break;
                    case "left": FollowSelf = false; Pan(-VW / 3, 0); break;
                    case "right": FollowSelf = false; Pan(VW / 3, 0); break;
                    case "up": FollowSelf = false; Pan(0, -Height / 3); break;
                    case "down": FollowSelf = false; Pan(0, Height / 3); break;
                    default:
                        if (id.StartsWith("tool:")) TopTools.FirstOrDefault(t => t.Id == id.Substring(5))?.Run();
                        break;
                }
                Invalidate();
                return;
            }
            foreach (var (rect, dismiss, banner) in _alertRects)
            {
                if (!rect.Contains(p)) continue;
                if (!dismiss.IsEmpty && dismiss.Contains(p)) banner.Dismiss?.Invoke(); else banner.Click?.Invoke();
                Invalidate();
                return;
            }
            if (!_imageryHintRect.IsEmpty && _imageryHintRect.Contains(p)) { ZoomToImagery(); return; }
            if (Toast != null && DateTime.UtcNow < ToastUntil && _toastRect.Contains(p)) { Toast = null; ToastClicked?.Invoke(); Invalidate(); return; }
            if (Drawing != null)
            {
                View.FromScreen(p.X, p.Y, out double dlat, out double dlon);
                bool Near(GeoPoint q) { var sp = View.ToScreen(q.Lat, q.Lon); return Math.Abs(sp.X - p.X) <= S(14) && Math.Abs(sp.Y - p.Y) <= S(14); }
                var pts = Drawing.Pts;
                Drawing.Tap(dlat, dlon, pts.Count > 0 && Near(pts[0]), pts.Count > 0 && Near(pts[pts.Count - 1]));
                Invalidate();
                return;
            }
            if (PlaceAt != null)
            {
                View.FromScreen(p.X, p.Y, out double plat, out double plon);
                var place = PlaceAt; PlaceAt = null;
                place(plat, plon);
                Invalidate();
                return;
            }
            var near = NearestAt(p);
            if (near == null && PluginTap != null && PluginTap(p, View, _dpi)) return;
            Select(near?.Uid);
        }

        /// <summary>The nearest contact or marker within reach of a screen point, or null.</summary>
        CotEvent NearestAt(Point p)
        {
            CotEvent best = null; double bestD = S(18);
            foreach (var t in Visible(Store?.Snapshot() ?? new List<Track>()))
            {
                if (!Drawable(t.Event)) continue;
                var sp = View.ToScreen(t.Event.Lat, t.Event.Lon);
                double d = Math.Sqrt((sp.X - p.X) * (sp.X - p.X) + (sp.Y - p.Y) * (sp.Y - p.Y));
                if (d < bestD) { bestD = d; best = t.Event; }
            }
            return best;
        }

        /// <summary>Opens the context menu for what is under the point. False when nothing there has one.</summary>
        bool OpenContextMenu(Point p)
        {
            if (Drawing != null || PlaceAt != null || ContextItems == null || !OverMap(p)) return false;
            var ev = NearestAt(p);
            var items = ev != null ? ContextItems(ev) : null;
            if (ev == null && MapContextItems != null) { View.FromScreen(p.X, p.Y, out double clat, out double clon); items = MapContextItems(clat, clon); }
            if (items == null || items.Count == 0) return false;
            _ctxItems = items; _ctxAt = p; ContextUid = ev?.Uid; _ctxRects.Clear();
            Invalidate();
            return true;
        }

        public void CloseContextMenu() { _ctxItems = null; ContextUid = null; _ctxRects.Clear(); Invalidate(); }

        void DrawContextMenu(Graphics g)
        {
            if (_ctxItems == null) return;
            using (var f = new Font("Segoe UI", S(14), GraphicsUnit.Pixel))
            {
                float w = _ctxItems.Max(x => g.MeasureString(x.Label, f).Width) + S(28), h = S(38);
                float x0 = Math.Min(_ctxAt.X + S(6), VW - w - S(4)), y0 = Math.Min(_ctxAt.Y + S(6), Height - h * _ctxItems.Count - S(4));
                x0 = Math.Max(S(4), x0); y0 = Math.Max(S(4), y0);
                var all = new RectangleF(x0, y0, w, h * _ctxItems.Count);
                using (var path = RoundRect(all, S(5)))
                using (var b = new SolidBrush(Color.FromArgb(240, 24, 26, 30)))
                using (var pen = new Pen(Color.FromArgb(60, 64, 72), S(1))) { g.FillPath(b, path); g.DrawPath(pen, path); }
                _ctxRects.Clear();
                for (int i = 0; i < _ctxItems.Count; i++)
                {
                    var r = new RectangleF(x0, y0 + i * h, w, h);
                    _ctxRects.Add(r);
                    if (i > 0) using (var pen = new Pen(Color.FromArgb(60, 64, 72), S(1))) g.DrawLine(pen, r.X + S(6), r.Y, r.Right - S(6), r.Y);
                    using (var fmt = new StringFormat { LineAlignment = StringAlignment.Center })
                        g.DrawString(_ctxItems[i].Label, f, Brushes.White, new RectangleF(r.X + S(14), r.Y, r.Width - S(14), r.Height), fmt);
                }
            }
        }

        public void Select(string uid)
        {
            SelectedUid = uid;
            Invalidate();
            SelectionChanged?.Invoke();
        }

        public static bool Drawable(CotEvent e)
            => !e.Type.StartsWith("b-t-f") && !e.Type.StartsWith("t-") && !(e.Lat == 0 && e.Lon == 0);

        // ---------- painting ----------

        protected override void OnPaint(PaintEventArgs pe)
        {
            var g = pe.Graphics;
            View.Width = VW; View.Height = Height;
            if (!CacheBase || Side.Open) g.Clear(Bg); // the cached basemap covers the whole map area
            var mapState = g.Save();
            g.SetClip(new Rectangle(0, 0, VW, Height));

            var all = Store?.Snapshot() ?? new List<Track>();
            var tracks = Visible(all);
            FilterHiddenCount = all.Count(t => MapView.Drawable(t.Event)) - tracks.Count(t => MapView.Drawable(t.Event)) + (HiddenElsewhere?.Invoke() ?? 0);
            if (FollowSelf)
            {
                var self = tracks.FirstOrDefault(t => t.Event.Uid == Store.SelfUid);
                if (self != null) { View.CenterLat = self.Event.Lat; View.CenterLon = self.Event.Lon; }
            }

            DrawBase(g);
            if (Layers.Count == 0 && !ShowMgrsGrid) DrawGrid(g);

            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
            if (ShowMgrsGrid) DrawMgrsGrid(g); else { LastGrid = null; GridLabels.Clear(); }

            foreach (var t in tracks.Where(t => t.Event.IsDrawing && Drawable(t.Event))) DrawShape(g, t.Event);
            if (PluginOverlay != null) { var st = g.Save(); PluginOverlay(g, View, _dpi); g.Restore(st); }
            if (Drawing != null) DrawDraft(g);
            if (ShowTrails)
                foreach (var t in tracks.Where(t => t.Trail.Count > 1 && t.Event.Type.StartsWith("a-")))
                {
                    var pts = t.Trail.Select(p => View.ToScreen(p.Lat, p.Lon)).ToArray();
                    using (var pen = new Pen(Color.FromArgb(110, AffColor(t.Event.Affiliation)), S(1.5f)) { DashStyle = DashStyle.Dot })
                        g.DrawLines(pen, pts);
                }
            DrawSpiLines(g, tracks);
            DrawNineLineLines(g, tracks);
            var now = DateTime.UtcNow;
            foreach (var t in tracks.Where(t => !t.Event.IsDrawing && Drawable(t.Event) && t.Event.Uid != Store.SelfUid)
                                    .OrderBy(t => t.Event.Type.StartsWith("a-") ? 1 : 0))
                DrawTrack(g, t, now);
            var me = tracks.FirstOrDefault(t => t.Event.Uid == Store?.SelfUid);
            if (me != null) DrawSelf(g, me.Event);
            DrawAlertMarks(g);
            if (GotoMark != null) DrawGotoMark(g);

            FlushLabels(g);
            DrawRangeBearing(g, me);
            _buttons.Clear();
            DrawTopBar(g);
            DrawLeftControls(g);
            if (ShowPanPad) DrawPanPad(g);
            DrawPositionReadout(g);
            DrawImageryHint(g);
            if (me != null) DrawSelfBox(g, me);
            DrawFilterPill(g);
            if (all.Count == 0) DrawHint(g);
            float alertsBottom = DrawAlertBanners(g);
            if (!string.IsNullOrEmpty(Warning))
                using (var f = new Font("Segoe UI", S(13), FontStyle.Bold, GraphicsUnit.Pixel))
                {
                    var sz = g.MeasureString(Warning, f);
                    var r = new RectangleF((VW - sz.Width) / 2 - S(8), S(62) + alertsBottom, sz.Width + S(16), sz.Height + S(6));
                    using (var path = RoundRect(r, S(6))) using (var b = new SolidBrush(Color.FromArgb(200, 60, 30, 0))) g.FillPath(b, path);
                    using (var tb = new SolidBrush(Color.Orange)) g.DrawString(Warning, f, tb, r.X + S(8), r.Y + S(3));
                }
            string banner = PlaceAt != null ? PlaceHint : Drawing != null ? Drawing.Hint : (Toast != null && DateTime.UtcNow < ToastUntil ? Toast : null);
            if (banner != null)
                using (var f = new Font("Segoe UI", S(14), FontStyle.Bold, GraphicsUnit.Pixel))
                {
                    var sz = g.MeasureString(banner, f, (int)Math.Max(S(200), VW - S(140)));
                    var r = new RectangleF((VW - sz.Width) / 2 - S(10), S(62) + alertsBottom + (string.IsNullOrEmpty(Warning) ? 0 : S(34)), sz.Width + S(20), sz.Height + S(10));
                    _toastRect = r;
                    using (var path = RoundRect(r, S(6)))
                    using (var b = new SolidBrush(PlaceAt != null ? Color.FromArgb(220, 30, 90, 45) : Color.FromArgb(220, 30, 58, 95)))
                    using (var pen = new Pen(Chrome, S(1.5f))) { g.FillPath(b, path); g.DrawPath(pen, path); }
                    g.DrawString(banner, f, Brushes.White, new RectangleF(r.X + S(10), r.Y + S(5), sz.Width + S(2), sz.Height));
                }
            DrawContextMenu(g);
            g.Restore(mapState);
            if (Side.Open)
            {
                Side.Dpi = _dpi;
                Side.Paint(g, new Rectangle(VW, 0, Width - VW, Height));
            }
            if (_ptrShown) DrawPointer(g);   // last, over the map and the panel
        }

        // ---------- basemap cache ----------
        // The world map, imagery, imagery outline and relief only change when the view moves, a layer changes
        // or a tile arrives, yet the map repaints several times a second (contacts, follow-self, pointer).
        // Drawing them is the part that costs more the bigger the window, so they are drawn once into a
        // bitmap a little larger than the view and copied 1:1 on each paint. Panning or following yourself
        // only shifts the copy until the view leaves the margin; zooming or a new tile draws it again.

        /// <summary>Bumped whenever a tile layer gets a new tile in the background (online sources).</summary>
        public static int TileGeneration;
        /// <summary>Basemap redraws since start (for the release check).</summary>
        public int BaseRenders { get; private set; }
        /// <summary>Off draws the basemap straight onto the screen each paint, as before 0.9.5 (for comparison).</summary>
        public bool CacheBase = true;
        Bitmap _base;
        double _baseLeft, _baseTop, _baseZoom;
        int _baseGen = -1;
        IMapLayer[] _baseLayers = new IMapLayer[0];
        bool[] _baseVisible = new bool[0];
        bool _baseWorld, _baseOutline;
        DateTime _baseAt;

        /// <summary>Forget the cached basemap: the next paint draws it again.</summary>
        public void InvalidateBase() { _baseGen = -1; Invalidate(); }

        void DrawBase(Graphics g)
        {
            int w = VW, h = Height;
            if (!CacheBase) { RenderBase(g, View); BaseRenders++; return; }
            WebMercator.ToPixel(View.CenterLat, View.CenterLon, View.Zoom, out double cx, out double cy);
            double left = cx - w / 2.0, top = cy - h / 2.0;
            int gen = Volatile.Read(ref TileGeneration);
            bool same = _base != null && _baseZoom == View.Zoom && _baseGen == gen && _baseWorld == ShowWorld && _baseOutline == ShowImageryOutline
                        && _baseLayers.Length == Layers.Count;
            for (int i = 0; same && i < Layers.Count; i++) same = ReferenceEquals(_baseLayers[i], Layers[i]) && _baseVisible[i] == Layers[i].Visible;
            int dx = 0, dy = 0;
            // An online source still waiting for tiles (queued or to be retried): look again every 2 s.
            if (same && DateTime.UtcNow - _baseAt > TimeSpan.FromSeconds(2) && Layers.Any(l => l.Visible && l is OnlineTileLayer o && o.Incomplete)) same = false;
            if (same)
            {
                dx = (int)Math.Round(_baseLeft - left); dy = (int)Math.Round(_baseTop - top);
                same = dx <= 0 && dy <= 0 && dx + _base.Width >= w && dy + _base.Height >= h
                       && (long)_base.Width * _base.Height <= 3L * (w + 64) * (h + 64); // don't keep a far bigger bitmap after shrinking
            }
            if (!same)
            {
                int m = (int)Math.Max(S(96), Math.Max(w, h) * 0.12);
                int bw = w + 2 * m, bh = h + 2 * m;
                if (_base == null || _base.Width != bw || _base.Height != bh)
                {
                    _base?.Dispose();
                    _base = new Bitmap(bw, bh, PixelFormat.Format32bppPArgb);
                }
                var vp = new Viewport { CenterLat = View.CenterLat, CenterLon = View.CenterLon, Zoom = View.Zoom, Width = bw, Height = bh };
                using (var bg = Graphics.FromImage(_base))
                {
                    bg.Clear(Bg);
                    RenderBase(bg, vp);
                }
                BaseRenders++; _baseAt = DateTime.UtcNow;
                _baseLeft = cx - bw / 2.0; _baseTop = cy - bh / 2.0; _baseZoom = View.Zoom; _baseGen = gen;
                _baseWorld = ShowWorld; _baseOutline = ShowImageryOutline;
                _baseLayers = Layers.ToArray(); _baseVisible = Layers.Select(l => l.Visible).ToArray();
                dx = -m; dy = -m;
            }
            // A plain 1:1 copy. Set back by hand: Mono's Graphics.Restore does not restore the compositing mode.
            var im = g.InterpolationMode; var po = g.PixelOffsetMode;
            g.CompositingMode = CompositingMode.SourceCopy;
            g.InterpolationMode = InterpolationMode.NearestNeighbor;
            g.PixelOffsetMode = PixelOffsetMode.None;
            g.DrawImage(_base, new Rectangle(dx, dy, _base.Width, _base.Height), 0, 0, _base.Width, _base.Height, GraphicsUnit.Pixel);
            g.CompositingMode = CompositingMode.SourceOver;
            g.InterpolationMode = im; g.PixelOffsetMode = po;
        }

        /// <summary>World map, imagery, imagery outline and relief, in that order, for the given view.</summary>
        void RenderBase(Graphics g, Viewport vp)
        {
            if (ShowWorld) WorldLayer.Shared.Draw(g, vp, _dpi);
            bool hasImagery = Layers.Any(l => l.Visible && !(l is ReliefLayer));
            foreach (var l in Layers.Where(l => !(l is ReliefLayer)))
            {
                if (l is TileLayerBase tl) tl.FillBackground = !ShowWorld; // the world shows where the imagery has no tiles
                l.Draw(g, vp);
            }
            if (ShowImageryOutline) DrawImageryOutline(g, vp);
            foreach (var l in Layers.OfType<ReliefLayer>()) { l.OverImagery = hasImagery; l.Draw(g, vp); }
        }

        void DrawGrid(Graphics g)
        {
            // Lat/lon lines so an empty map still shows movement.
            View.FromScreen(0, 0, out double n, out double w);
            View.FromScreen(VW, Height, out double s, out double e);
            double span = Math.Max(e - w, n - s);
            double step = Math.Pow(10, Math.Floor(Math.Log10(Math.Max(1e-6, span / 4))));
            using (var pen = new Pen(Color.FromArgb(50, 255, 255, 255)))
            {
                for (double lon = Math.Floor(w / step) * step; lon <= e; lon += step) { var p = View.ToScreen(0, lon); g.DrawLine(pen, p.X, 0, p.X, Height); }
                for (double lat = Math.Floor(s / step) * step; lat <= n; lat += step) { var p = View.ToScreen(lat, 0); g.DrawLine(pen, 0, p.Y, VW, p.Y); }
            }
        }

        // ---------- MGRS grid (v0.9.33) ----------

        MgrsGrid.Result _gridCache; string _gridKey;

        /// <summary>
        /// MGRS grid lines over the imagery, under drawings and contacts: grid zone edges thickest, 100 km lines next,
        /// then the lines at the current spacing (100 km / 10 km / 1 km / 100 m, the finest at least 70 px apart).
        /// Eastings are labelled under the top bar and northings at the right edge; 100 km square letters sit in
        /// each square's middle at 100 km and 10 km spacing.
        /// </summary>
        void DrawMgrsGrid(Graphics g)
        {
            View.FromScreen(0, 0, out double n, out double w);
            View.FromScreen(VW, Height, out double s, out double e);
            double spacing = MgrsGrid.SpacingFor(View.MetersPerPixel, S(70));
            string key = $"{View.CenterLat:R}|{View.CenterLon:R}|{View.Zoom:R}|{VW}|{Height}|{spacing}";
            if (key != _gridKey) { _gridCache = MgrsGrid.Build(n, s, w, e, spacing); _gridKey = key; }
            var grid = _gridCache; LastGrid = grid; GridLabels.Clear();
            var c = GridColor;
            bool dark = c.GetBrightness() < 0.35f;
            var shadow = dark ? Color.FromArgb(110, 255, 255, 255) : Color.FromArgb(120, 0, 0, 0);
            var sm = g.SmoothingMode; g.SmoothingMode = SmoothingMode.AntiAlias;
            int fine = spacing >= 100000 ? 1 : spacing >= 10000 ? 2 : spacing >= 1000 ? 3 : 4;
            foreach (var line in grid.Lines.OrderByDescending(l => l.Level))
            {
                float width = line.Level == 0 ? S(2.8f) : line.Level == 1 ? S(2.1f) : line.Level < fine ? S(1.6f) : S(1.2f);
                int alpha = line.Level == 0 ? 240 : line.Level < fine ? 230 : 205;
                using (var sp = new Pen(shadow, width + S(1.6f)))
                using (var pen = new Pen(Color.FromArgb(alpha, c), width))
                    foreach (var part in line.Parts)
                    {
                        var pts = part.Select(q => View.ToScreen(q.Lat, q.Lon)).ToArray();
                        if (pts.Length < 2) continue;
                        g.DrawLines(sp, pts); g.DrawLines(pen, pts);
                    }
            }
            // Edge labels: eastings under the top bar (clear of the left buttons), northings at the right edge.
            using (var f = new Font("Segoe UI", S(12), FontStyle.Bold, GraphicsUnit.Pixel))
            using (var fb = new Font("Segoe UI", S(15), FontStyle.Bold, GraphicsUnit.Pixel))
            {
                float topY = S(62), rightX = VW - S(6);
                float minX = S(70), maxX = VW - S(60), minY = S(80), maxY = Height - S(96);
                var used = new List<RectangleF>();
                foreach (var line in grid.Lines.Where(l => l.Level > 0).OrderBy(l => l.Level))
                {
                    string text = MgrsGrid.EdgeLabel(line.Value, spacing);
                    if (text.Length == 0) continue;
                    foreach (var part in line.Parts)
                    {
                        var pts = part.Select(q => View.ToScreen(q.Lat, q.Lon)).ToArray();
                        PointF? at = line.Easting ? CrossY(pts, topY) : CrossX(pts, rightX - S(20));
                        if (at == null) continue;
                        var sz = g.MeasureString(text, f);
                        RectangleF r = line.Easting
                            ? new RectangleF(at.Value.X - sz.Width / 2, topY, sz.Width, sz.Height)
                            : new RectangleF(rightX - sz.Width, at.Value.Y - sz.Height / 2, sz.Width, sz.Height);
                        if (line.Easting ? (r.Left < minX || r.Right > maxX) : (r.Top < minY || r.Bottom > maxY)) continue;
                        if (used.Any(u => u.IntersectsWith(RectangleF.Inflate(r, S(3), S(1))))) continue;
                        used.Add(r);
                        HaloText(g, text, f, r.X, r.Y, c, dark);
                        GridLabels.Add((text, r));
                        break;
                    }
                }
                foreach (var cell in grid.Cells)
                {
                    var p = View.ToScreen(cell.Lat, cell.Lon);
                    var sz = g.MeasureString(cell.Text, fb);
                    var r = new RectangleF(p.X - sz.Width / 2, p.Y - sz.Height / 2, sz.Width, sz.Height);
                    if (r.Left < minX || r.Right > VW - S(10) || r.Top < S(60) || r.Bottom > Height - S(70)) continue;
                    HaloText(g, cell.Text, fb, r.X, r.Y, c, dark);
                    GridLabels.Add((cell.Text, r));
                }
            }
            g.SmoothingMode = sm;
        }

        static PointF? CrossY(PointF[] pts, float y)
        {
            for (int i = 1; i < pts.Length; i++)
            {
                var a = pts[i - 1]; var b = pts[i];
                if ((a.Y - y) * (b.Y - y) > 0 || a.Y == b.Y) continue;
                float t = (y - a.Y) / (b.Y - a.Y);
                return new PointF(a.X + (b.X - a.X) * t, y);
            }
            return null;
        }

        static PointF? CrossX(PointF[] pts, float x)
        {
            for (int i = 1; i < pts.Length; i++)
            {
                var a = pts[i - 1]; var b = pts[i];
                if ((a.X - x) * (b.X - x) > 0 || a.X == b.X) continue;
                float t = (x - a.X) / (b.X - a.X);
                return new PointF(x, a.Y + (b.Y - a.Y) * t);
            }
            return null;
        }

        void HaloText(Graphics g, string text, Font f, float x, float y, Color c, bool dark)
        {
            using (var halo = new SolidBrush(dark ? Color.FromArgb(200, 255, 255, 255) : Color.FromArgb(200, 0, 0, 0)))
            {
                float o = S(1.2f);
                g.DrawString(text, f, halo, x - o, y); g.DrawString(text, f, halo, x + o, y);
                g.DrawString(text, f, halo, x, y - o); g.DrawString(text, f, halo, x, y + o);
            }
            using (var b = new SolidBrush(c)) g.DrawString(text, f, b, x, y);
        }

        static readonly Color GotoColor = Color.FromArgb(255, 70, 220);

        /// <summary>The place Go to found: the grid square it names (outlined) and a ringed cross at its middle, with the grid.</summary>
        void DrawGotoMark(Graphics g)
        {
            var m = GotoMark;
            var p = View.ToScreen(m.Lat, m.Lon);
            using (var halo = new Pen(Color.FromArgb(160, 0, 0, 0), S(4.5f)))
            using (var pen = new Pen(GotoColor, S(2.2f)))
            {
                if (m.Precision >= 10)
                {
                    var corners = new[] { (0.0, 0.0), (1.0, 0.0), (1.0, 1.0), (0.0, 1.0) }.Select(k =>
                    {
                        Mgrs.FromUtm(m.Zone, m.E0 + k.Item1 * m.Precision, m.N0 + k.Item2 * m.Precision, out double la, out double lo);
                        return View.ToScreen(la, lo);
                    }).ToArray();
                    float span = Math.Abs(corners[1].X - corners[0].X);
                    if (span > S(6) && span < 20000)
                        using (var dash = new Pen(GotoColor, S(2f)) { DashStyle = DashStyle.Dash })
                        { g.DrawPolygon(halo, corners); g.DrawPolygon(dash, corners); }
                }
                float r = S(13);
                g.DrawEllipse(halo, p.X - r, p.Y - r, 2 * r, 2 * r); g.DrawEllipse(pen, p.X - r, p.Y - r, 2 * r, 2 * r);
                foreach (var (dx, dy) in new[] { (1, 0), (-1, 0), (0, 1), (0, -1) })
                {
                    g.DrawLine(halo, p.X + dx * r * 0.45f, p.Y + dy * r * 0.45f, p.X + dx * r * 1.6f, p.Y + dy * r * 1.6f);
                    g.DrawLine(pen, p.X + dx * r * 0.45f, p.Y + dy * r * 0.45f, p.X + dx * r * 1.6f, p.Y + dy * r * 1.6f);
                }
            }
            DrawLabel(g, "Go to: " + m.Text, p.X + S(24), p.Y - S(8), 255, 0);
        }

        void DrawHint(Graphics g)
        {
            string msg = Settings.AppTitle + " · waiting for ArmaTAK…\nArmaTAK sends here by itself once the mission starts.\nIf not: ArmaTAK > Connect to tablet map (GNSS port " +
                         (Tag as string ?? "4349 / CoT port 4242") + ")";
            using (var f = new Font("Segoe UI", 10f))
            using (var b = new SolidBrush(Color.FromArgb(200, 255, 255, 255)))
            {
                var sz = g.MeasureString(msg, f);
                g.DrawString(msg, f, b, (VW - sz.Width) / 2, Height * 0.35f);
            }
        }

        static Color AffColor(char aff)
        {
            switch (aff)
            {
                case 'f': case 'a': case 'd': case 'm': return FriendlyFill;
                case 'h': case 's': case 'j': case 'k': return HostileFill;
                case 'n': return NeutralFill;
                default: return UnknownFill;
            }
        }

        void DrawTrack(Graphics g, Track t, DateTime now)
        {
            var e = t.Event;
            var p = View.ToScreen(e.Lat, e.Lon);
            if (p.X < -50 || p.Y < -50 || p.X > VW + 50 || p.Y > Height + 50) return;
            // Units/users not updated for 60 s are drawn faded; marks never look stale (Rob, v0.9.23).
            bool old = t.Event.IsLive && (now - t.ReceivedUtc).TotalSeconds > 60;
            int alpha = old ? 130 : 255;
            float s = S(11);

            if (e.Type.StartsWith("a-"))
            {
                DrawUnitSymbol(g, e, p, s, alpha);
                if (e.ShowsHeading)
                    DrawHeading(g, p, e.Course, s * 2.2f, Color.FromArgb(alpha, Color.White));
            }
            else if (e.IsSpi) DrawSpi(g, p, alpha);
            else if (e.Medevac != null) DrawMedevac(g, p, alpha);
            else if (ArmaIcons.For(e) is ArmaIcons.Entry icon && ArmaIcons.Image(icon, MarkerColor(e)) is Bitmap img)
            {
                // An Arma marker icon (ArmaTAK Markers iconset), tinted with the marker colour.
                float d = S(ArmaIconSize);
                var dest = new RectangleF(p.X - d / 2, p.Y - d / 2, d, d);
                var mode = g.InterpolationMode;
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                if (alpha >= 255) g.DrawImage(img, dest);
                else
                    using (var ia = new System.Drawing.Imaging.ImageAttributes())
                    {
                        ia.SetColorMatrix(new System.Drawing.Imaging.ColorMatrix { Matrix33 = alpha / 255f });
                        g.DrawImage(img, Rectangle.Round(dest), 0, 0, img.Width, img.Height, GraphicsUnit.Pixel, ia);
                    }
                g.InterpolationMode = mode;
            }
            else if (Iconsets.ByPath(e.IconsetPath) is Bitmap packImg)
            {
                // v0.9.25: an icon from an installed icon pack (ATAK iconset), drawn as it is.
                float d = S(ArmaIconSize);
                float w = d * packImg.Width / Math.Max(packImg.Height, packImg.Width), h = d * packImg.Height / Math.Max(packImg.Height, packImg.Width);
                var dest = new RectangleF(p.X - w / 2, p.Y - h / 2, w, h);
                var mode = g.InterpolationMode;
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                using (var ia = new System.Drawing.Imaging.ImageAttributes())
                {
                    ia.SetColorMatrix(new System.Drawing.Imaging.ColorMatrix { Matrix33 = alpha / 255f });
                    g.DrawImage(packImg, Rectangle.Round(dest), 0, 0, packImg.Width, packImg.Height, GraphicsUnit.Pixel, ia);
                }
                g.InterpolationMode = mode;
            }
            else
            {
                // Spot markers and everything else with a point.
                using (var fill = new SolidBrush(Color.FromArgb(alpha, MarkerColor(e))))
                using (var pen = new Pen(Color.FromArgb(alpha, 20, 20, 20), S(1.2f)))
                {
                    var r = S(5);
                    g.FillEllipse(fill, p.X - r, p.Y - r, r * 2, r * 2);
                    g.DrawEllipse(pen, p.X - r, p.Y - r, r * 2, r * 2);
                }
            }
            if (e.Uid == SelectedUid)
                using (var pen = new Pen(Color.Yellow, S(2)))
                    g.DrawEllipse(pen, p.X - s * 1.8f, p.Y - s * 1.8f, s * 3.6f, s * 3.6f);
            if (ShowLabels && !e.HideLabel) DrawLabel(g, e.DisplayName, p.X + (e.Type.StartsWith("a-") ? S(22) : s * 1.6f), p.Y - S(7), alpha, e.Type.StartsWith("a-") ? 1 : 2);
        }

        /// <summary>
        /// An SPI's line back to the platform that is lasing it (its &lt;link relation="p-p"&gt;), as ATAK
        /// draws it: white, under the symbols. Only when the platform is on the map.
        /// </summary>
        void DrawSpiLines(Graphics g, List<Track> tracks)
        {
            var byUid = new Dictionary<string, CotEvent>();
            foreach (var t in tracks) byUid[t.Event.Uid] = t.Event;
            foreach (var t in tracks)
            {
                var e = t.Event;
                if (!e.IsSpi || e.ParentUid == null || !Drawable(e) || !byUid.TryGetValue(e.ParentUid, out var parent) || !Drawable(parent)) continue;
                var a = View.ToScreen(parent.Lat, parent.Lon);
                var b = View.ToScreen(e.Lat, e.Lon);
                using (var halo = new Pen(Color.FromArgb(150, 0, 0, 0), S(3.4f)))
                using (var pen = new Pen(Color.White, S(1.6f)))
                {
                    g.DrawLine(halo, a, b);
                    g.DrawLine(pen, a, b);
                }
            }
        }

        /// <summary>
        /// A CAS 9-line's run: IP -> target (amber, solid) and target -> egress (amber, dashed), when the 9-line's IP and
        /// egress points are on the map (v0.9.15).
        /// </summary>
        void DrawNineLineLines(Graphics g, List<Track> tracks)
        {
            Dictionary<string, CotEvent> byUid = null;
            foreach (var t in tracks)
            {
                var n = t.Event.NineLine;
                if (n == null || !Drawable(t.Event)) continue;
                if (byUid == null) { byUid = new Dictionary<string, CotEvent>(); foreach (var x in tracks) byUid[x.Event.Uid] = x.Event; }
                var tp = View.ToScreen(t.Event.Lat, t.Event.Lon);
                foreach (var (uid, dashed) in new[] { (n.IpUid, false), (n.EgressUid, true) })
                {
                    if (string.IsNullOrEmpty(uid) || !byUid.TryGetValue(uid, out var pt) || !Drawable(pt)) continue;
                    var pp = View.ToScreen(pt.Lat, pt.Lon);
                    using (var halo = new Pen(Color.FromArgb(150, 0, 0, 0), S(3.6f)))
                    using (var pen = new Pen(Color.FromArgb(230, 180, 20), S(1.8f)))
                    {
                        if (dashed) { halo.DashPattern = new[] { 4f, 3f }; pen.DashPattern = new[] { 4f, 3f }; }
                        if (dashed) { g.DrawLine(halo, tp, pp); g.DrawLine(pen, tp, pp); }
                        else { g.DrawLine(halo, pp, tp); g.DrawLine(pen, pp, tp); }
                    }
                }
            }
        }

        /// <summary>The SPI symbol (TABTAK's own): a ring with four ticks and a centre dot, like a sensor reticle.</summary>
        void DrawSpi(Graphics g, PointF p, int alpha)
        {
            float r = S(6.5f), tick = S(4.5f), dot = S(1.8f);
            using (var halo = new Pen(Color.FromArgb(alpha * 200 / 255, 0, 0, 0), S(3.6f)))
            using (var pen = new Pen(Color.FromArgb(alpha, Color.White), S(1.8f)))
            using (var fill = new SolidBrush(Color.FromArgb(alpha, Color.White)))
            using (var dark = new SolidBrush(Color.FromArgb(alpha * 200 / 255, 0, 0, 0)))
            {
                foreach (var pn in new[] { halo, pen })
                {
                    g.DrawEllipse(pn, p.X - r, p.Y - r, r * 2, r * 2);
                    g.DrawLine(pn, p.X, p.Y - r - tick, p.X, p.Y - r + S(1));
                    g.DrawLine(pn, p.X, p.Y + r - S(1), p.X, p.Y + r + tick);
                    g.DrawLine(pn, p.X - r - tick, p.Y, p.X - r + S(1), p.Y);
                    g.DrawLine(pn, p.X + r - S(1), p.Y, p.X + r + tick, p.Y);
                }
                g.FillEllipse(dark, p.X - dot - S(1), p.Y - dot - S(1), (dot + S(1)) * 2, (dot + S(1)) * 2);
                g.FillEllipse(fill, p.X - dot, p.Y - dot, dot * 2, dot * 2);
            }
        }

        Color MarkerColor(CotEvent e)
        {
            if (e.StrokeArgb.HasValue) return Color.FromArgb(255, Color.FromArgb(e.StrokeArgb.Value));
            if (e.Type.StartsWith("b-m-p-s-p-loc")) return Color.DeepSkyBlue;
            if (e.Type.StartsWith("b-i-v")) return Color.Orange;
            if (e.Type.StartsWith("b-m-p")) return Color.White;
            return Color.LightGray;
        }

        /// <summary>Size of Arma marker icons on the map, in unscaled pixels (Arma draws most at 24-32).</summary>
        public float ArmaIconSize = 26f;

        /// <summary>
        /// 2525C amplifiers the pre-rendered symbols leave out, from the SIDC: echelon above the frame (position 12:
        /// A team ... L army group), headquarters staff (position 11 = A), reinforced/reduced (F) beside the echelon.
        /// Returns the echelon text drawn, for the release checks.
        /// </summary>
        public static string EchelonText(char code)
        {
            switch (code)
            {
                case 'A': return "Ø"; case 'B': return "●"; case 'C': return "●●"; case 'D': return "●●●";
                case 'E': return "I"; case 'F': return "II"; case 'G': return "III";
                case 'H': return "X"; case 'I': return "XX"; case 'J': return "XXX"; case 'K': return "XXXX"; case 'L': return "XXXXX";
                default: return "";
            }
        }

        void DrawAmplifiers(Graphics g, CotEvent e, RectangleF dest, int alpha)
        {
            string sidc = e.Sidc;
            if (sidc == null || sidc.Length < 12 || sidc[0] != 'S') return;
            string echelon = EchelonText(sidc[11]);
            string f = e.Mod("F");
            string top = (echelon + (f.Length > 0 ? " " + f : "")).Trim();
            // The frame fills the middle of the milsymbol image; leave its stroke margin.
            var frame = RectangleF.Inflate(dest, -dest.Width * 0.06f, -dest.Height * 0.06f);
            if (sidc[10] == 'A')
                using (var halo = new Pen(Color.FromArgb(alpha * 235 / 255, 255, 255, 255), S(4f)))
                using (var pen = new Pen(Color.FromArgb(alpha, 10, 10, 10), S(1.4f)))
                    foreach (var pn in new[] { halo, pen })
                        g.DrawLine(pn, frame.Left, frame.Bottom - S(1), frame.Left, frame.Bottom + frame.Height * 0.9f);
            if (top.Length == 0) return;
            using (var font = new Font("Segoe UI", S(10), FontStyle.Bold, GraphicsUnit.Pixel))
            using (var halo = new SolidBrush(Color.FromArgb(alpha * 235 / 255, 255, 255, 255)))
            using (var ink = new SolidBrush(Color.FromArgb(alpha, 10, 10, 10)))
            {
                var sz = g.MeasureString(top, font);
                float x = frame.Left + (frame.Width - sz.Width) / 2, y = frame.Top - sz.Height + S(2);
                foreach (var (dx, dy) in new[] { (-1, 0), (1, 0), (0, -1), (0, 1) }) g.DrawString(top, font, halo, x + dx, y + dy);
                g.DrawString(top, font, ink, x, y);
            }
        }

        /// <summary>Size of 2525 symbols on the map relative to how they were rendered (milsymbol size 35).</summary>
        public float SymbolScale = 0.68f;

        void DrawUnitSymbol(Graphics g, CotEvent e, PointF p, float s, int alpha)
        {
            // A 2525C SIDC (<__milsym id>) is more exact than the CoT type, and covers single-point
            // tactical graphics such as decision points (sent as a-u-G markers).
            var sym = (e.Sidc != null ? Symbols.ForSidc(e.Sidc) : null) ?? Symbols.For(e.Type);
            if (sym != null)
            {
                float k = S(SymbolScale);
                var dest = new RectangleF(p.X - sym.Anchor.X * k, p.Y - sym.Anchor.Y * k, sym.Image.Width * k, sym.Image.Height * k);
                var mode = g.InterpolationMode;
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                if (alpha >= 255) g.DrawImage(sym.Image, dest);
                else
                    using (var ia = new System.Drawing.Imaging.ImageAttributes())
                    {
                        ia.SetColorMatrix(new System.Drawing.Imaging.ColorMatrix { Matrix33 = alpha / 255f });
                        g.DrawImage(sym.Image, Rectangle.Round(dest), 0, 0, sym.Image.Width, sym.Image.Height, GraphicsUnit.Pixel, ia);
                    }
                g.InterpolationMode = mode;
                DrawAmplifiers(g, e, dest, alpha);
                return;
            }
            char aff = e.Affiliation;
            var parts = e.Type.Split('-');
            string dim = parts.Length > 2 ? parts[2] : "G";
            string fn = parts.Length > 3 ? string.Join("-", parts.Skip(3)) : "";
            var fill = Color.FromArgb(alpha, AffColor(aff));
            using (var path = new GraphicsPath())
            {
                bool friend = aff == 'f' || aff == 'a' || aff == 'd' || aff == 'm';
                bool hostile = aff == 'h' || aff == 's' || aff == 'j' || aff == 'k';
                if (friend)
                {
                    if (dim == "A") { path.AddArc(p.X - s, p.Y - s * 1.1f, s * 2, s * 2.2f, 180, 180); path.CloseFigure(); }
                    else if (dim == "S" || dim == "U") path.AddEllipse(p.X - s, p.Y - s, s * 2, s * 2);
                    else path.AddRectangle(new RectangleF(p.X - s * 1.4f, p.Y - s, s * 2.8f, s * 2));
                }
                else if (hostile)
                    path.AddPolygon(new[] { new PointF(p.X, p.Y - s * 1.4f), new PointF(p.X + s * 1.4f, p.Y), new PointF(p.X, p.Y + s * 1.4f), new PointF(p.X - s * 1.4f, p.Y) });
                else if (aff == 'n')
                    path.AddRectangle(new RectangleF(p.X - s * 1.1f, p.Y - s * 1.1f, s * 2.2f, s * 2.2f));
                else
                    path.AddEllipse(p.X - s * 1.2f, p.Y - s * 1.2f, s * 2.4f, s * 2.4f);

                using (var b = new SolidBrush(fill)) g.FillPath(b, path);
                using (var pen = new Pen(Color.FromArgb(alpha, 10, 10, 10), S(1.3f)))
                {
                    g.DrawPath(pen, path);
                    var box = path.GetBounds();
                    var inner = RectangleF.Inflate(box, -box.Width * 0.18f, -box.Height * 0.22f);
                    if (fn.StartsWith("U-C-I"))
                    {   // infantry: the cross
                        g.DrawLine(pen, box.Left, box.Top, box.Right, box.Bottom);
                        g.DrawLine(pen, box.Left, box.Bottom, box.Right, box.Top);
                    }
                    else if (fn.StartsWith("E-V-A-A"))
                    {   // armoured personnel carrier: track oval plus cross
                        g.DrawEllipse(pen, inner);
                        g.DrawLine(pen, inner.Left, inner.Top, inner.Right, inner.Bottom);
                        g.DrawLine(pen, inner.Left, inner.Bottom, inner.Right, inner.Top);
                    }
                    else if (fn.StartsWith("E-V-A") || fn.StartsWith("U-C-A"))
                        g.DrawEllipse(pen, inner);
                    else
                    {
                        string glyph = Glyph(dim, fn);
                        if (glyph.Length > 0)
                            using (var f = new Font("Segoe UI", glyph.Length > 2 ? 5.5f : 7f, FontStyle.Bold))
                            using (var tb = new SolidBrush(Color.FromArgb(alpha, 10, 10, 10)))
                            {
                                var sz = g.MeasureString(glyph, f);
                                g.DrawString(glyph, f, tb, p.X - sz.Width / 2, p.Y - sz.Height / 2 + (dim == "A" ? -s * 0.3f : 0));
                            }
                    }
                }
            }
        }

        static string Glyph(string dim, string fn)
        {
            if (fn.EndsWith("-Q") || fn == "Q") return "UAV";
            if (dim == "A") return fn.StartsWith("M-H") || fn.StartsWith("C-H") ? "H" : fn.StartsWith("M-F") || fn.StartsWith("C-F") ? "F" : "";
            if (dim == "S") return "S";
            if (fn.StartsWith("E-W-H")) return "ART";
            if (fn.StartsWith("E-W")) return "W";
            if (fn.StartsWith("E-V-U")) return "U";
            if (fn.StartsWith("E-V")) return "V";
            return "";
        }

        void DrawHeading(Graphics g, PointF p, double course, float len, Color c)
        {
            double r = course * Math.PI / 180;
            using (var pen = new Pen(c, S(2)))
                g.DrawLine(pen, p.X, p.Y, p.X + (float)(Math.Sin(r) * len), p.Y - (float)(Math.Cos(r) * len));
        }

        void DrawSelf(Graphics g, CotEvent e)
        {
            var p = View.ToScreen(e.Lat, e.Lon);
            float r = S(8);
            if (!double.IsNaN(e.Course)) DrawHeading(g, p, e.Course, r * 3, Color.White);
            using (var ring = new Pen(Color.FromArgb(230, 40, 40), S(3)))
            using (var fill = new SolidBrush(Color.FromArgb(40, 110, 255)))
            {
                g.FillEllipse(fill, p.X - r, p.Y - r, r * 2, r * 2);
                g.DrawEllipse(ring, p.X - r - S(2), p.Y - r - S(2), (r + S(2)) * 2, (r + S(2)) * 2);
            }
            if (ShowLabels) DrawLabel(g, e.DisplayName, p.X + r * 1.8f, p.Y - S(7), 255, 0);
        }

        // Labels are queued while symbols are drawn, then placed in priority order so they don't overlap.
        /// <summary>The labels queued in the last paint (for the release check).</summary>
        public string[] LastLabels = new string[0];
        readonly List<(string text, float x, float y, int alpha, int priority)> _labelQueue = new List<(string, float, float, int, int)>();

        void DrawLabel(Graphics g, string text, float x, float y, int alpha, int priority = 2)
        {
            if (!string.IsNullOrEmpty(text)) _labelQueue.Add((text, x, y, alpha, priority));
        }

        /// <summary>Where the labels went on the last paint (the release checks look for overlaps).</summary>
        public readonly List<RectangleF> LabelBoxes = new List<RectangleF>();

        void FlushLabels(Graphics g)
        {
            var placed = LabelBoxes;
            placed.Clear();
            foreach (var l in _labelQueue.OrderBy(q => q.priority))
            {
                using (var path = new GraphicsPath())
                {
                    path.AddString(l.text, FontFamily.GenericSansSerif, (int)FontStyle.Bold, S(11), new PointF(0, 0), StringFormat.GenericDefault);
                    var b = path.GetBounds();
                    // Try the natural spot, then below, then above; skip the label if all collide.
                    float lh = b.Height + S(3);
                    float? dy = null;
                    foreach (var off in new[] { 0f, lh, -lh, 2 * lh })
                    {
                        var r = new RectangleF(l.x + b.X, l.y + off + b.Y, b.Width, b.Height);
                        r.Inflate(S(2), S(1));
                        if (!placed.Any(pr => pr.IntersectsWith(r))) { placed.Add(r); dy = off; break; }
                    }
                    if (dy == null) continue;
                    var m = new Matrix(); m.Translate(l.x, l.y + dy.Value); path.Transform(m);
                    using (var halo = new Pen(Color.FromArgb(l.alpha * 200 / 255, 0, 0, 0), S(3)) { LineJoin = LineJoin.Round })
                        g.DrawPath(halo, path);
                    using (var br = new SolidBrush(Color.FromArgb(l.alpha, 255, 255, 255)))
                        g.FillPath(br, path);
                }
            }
            LastLabels = _labelQueue.Select(q => q.text).ToArray();
            _labelQueue.Clear();
        }

        void DrawShape(Graphics g, CotEvent e)
        {
            var stroke = e.StrokeArgb.HasValue ? Color.FromArgb(e.StrokeArgb.Value) : Color.White;
            if (stroke.A < 60) stroke = Color.FromArgb(255, stroke);
            Color? fill = e.FillArgb.HasValue && Color.FromArgb(e.FillArgb.Value).A > 0 ? Color.FromArgb(e.FillArgb.Value) : (Color?)null;
            PointF[] pts;
            bool closed = e.Closed;
            if (e.HasEllipse)
            {
                pts = EllipsePoints(e.Lat, e.Lon, e.EllipseMajor, e.EllipseMinor, e.EllipseAngle);
                closed = true;
            }
            else
            {
                if (e.Points.Count < 2) return;
                pts = e.Points.Select(p => View.ToScreen(p.Lat, p.Lon)).ToArray();
            }
            bool graphic = TacticalGraphics.IsGraphic(e) && !e.HasEllipse;
            PointF? labelAt = null;
            using (var pen = new Pen(stroke, S(2.5f)))
            {
                if (e.Type == "b-m-r" || e.Dashed) pen.DashStyle = DashStyle.Dash;
                PointF? widthPoint = e.MilsymPoint.HasValue ? View.ToScreen(e.MilsymPoint.Value.Lat, e.MilsymPoint.Value.Lon) : (PointF?)null;
                if (graphic) labelAt = TacticalGraphics.Draw(g, e, pts, widthPoint, pen, _dpi);
                if (!labelAt.HasValue)
                {
                    if (closed)
                    {
                        if (fill.HasValue) using (var b = new SolidBrush(fill.Value)) g.FillPolygon(b, pts);
                        g.DrawPolygon(pen, pts);
                    }
                    else g.DrawLines(pen, pts);
                }
            }
            string label = graphic ? TacticalGraphics.Label(e) : e.Callsign;
            if (ShowLabels && !string.IsNullOrEmpty(label))
            {
                var c = labelAt ?? (e.HasEllipse ? View.ToScreen(e.Lat, e.Lon) : new PointF(pts.Average(p => p.X), pts.Average(p => p.Y)));
                DrawLabel(g, label, c.X, c.Y, 220, 3);
                // Phase lines are labelled at both ends, as on a paper overlay.
                if (graphic && TacticalGraphics.KindOf(e.Sidc) == TacticalGraphics.Kind.PhaseLine && pts.Length >= 2)
                {
                    DrawLabel(g, label, pts[0].X, pts[0].Y, 220, 3);
                    DrawLabel(g, label, pts[pts.Length - 1].X, pts[pts.Length - 1].Y, 220, 3);
                }
            }
        }

        /// <summary>The shape being drawn, following the pointer, with its points as dots.</summary>
        void DrawDraft(Graphics g)
        {
            GeoPoint? cur = double.IsNaN(_cursorLat) ? (GeoPoint?)null : new GeoPoint(_cursorLat, _cursorLon);
            var ev = Drawing.Build(cur);
            if (ev != null) DrawShape(g, ev);
            var st = g.Save();
            g.SmoothingMode = SmoothingMode.AntiAlias;
            float r = S(4);
            using (var b = new SolidBrush(Color.FromArgb(Drawing.Argb)))
                foreach (var q in Drawing.Kind == "free" ? Drawing.Pts.Take(1) : Drawing.Pts)
                {
                    var sp = View.ToScreen(q.Lat, q.Lon);
                    g.FillEllipse(Brushes.White, sp.X - r - 1.5f, sp.Y - r - 1.5f, (r + 1.5f) * 2, (r + 1.5f) * 2);
                    g.FillEllipse(b, sp.X - r, sp.Y - r, r * 2, r * 2);
                }
            g.Restore(st);
        }

        PointF[] EllipsePoints(double lat, double lon, double major, double minor, double angleDeg)
        {
            const int n = 72;
            var pts = new PointF[n];
            double a = angleDeg * Math.PI / 180, cosLat = Math.Cos(lat * Math.PI / 180);
            for (int i = 0; i < n; i++)
            {
                double t = 2 * Math.PI * i / n;
                double u = major * Math.Cos(t), v = minor * Math.Sin(t);
                // major axis along the bearing 'angle' (clockwise from north)
                double east = u * Math.Sin(a) + v * Math.Cos(a);
                double north = u * Math.Cos(a) - v * Math.Sin(a);
                pts[i] = View.ToScreen(lat + north / 111320.0, lon + east / (111320.0 * Math.Max(0.01, cosLat)));
            }
            return pts;
        }

        // ---------- ATAK-style chrome ----------

        static readonly Color Chrome = Color.FromArgb(40, 200, 70);
        static readonly Color PillBg = Color.FromArgb(175, 20, 20, 20);

        void DrawTopBar(Graphics g)
        {
            float size = S(46), gap = S(10), y = S(8);
            float x = VW - size - S(8);
            // Menu button, far right.
            var menu = new RectangleF(x, y, size, size);
            Icons.Draw(g, "menu", RectangleF.Inflate(menu, -S(8), -S(8)), Chrome, S(3.2f));
            _buttons.Add((Rectangle.Round(menu), "menu"));
            x -= size + gap;
            // Pinned tools right to left, in reverse so the first pinned is leftmost.
            for (int i = TopTools.Count - 1; i >= 0 && x > S(80); i--)
            {
                var t = TopTools[i];
                var r = new RectangleF(x, y, size, size);
                bool on = t.IsActive?.Invoke() ?? false;
                bool sos = t.Glyph == "emergency";   // v0.9.32: the emergency tool is red, and fills red while an alert is out
                if (on)
                    using (var b = new SolidBrush(sos ? Color.FromArgb(AlertPhase ? 230 : 140, 200, 30, 30) : Color.FromArgb(90, 40, 200, 70)))
                    using (var path = RoundRect(r, S(8))) g.FillPath(b, path);
                Icons.Draw(g, t.Glyph, RectangleF.Inflate(r, -S(7), -S(7)), sos && !on ? Color.FromArgb(255, 80, 80) : Chrome, S(2.6f));
                int badge = t.Badge?.Invoke() ?? 0;
                if (badge > 0)
                    using (var f = new Font("Segoe UI", S(11), FontStyle.Bold, GraphicsUnit.Pixel))
                    {
                        string txt = badge > 99 ? "99+" : badge.ToString();
                        var bs = g.MeasureString(txt, f);
                        float bw = Math.Max(S(18), bs.Width + S(6));
                        var br = new RectangleF(r.Right - bw + S(4), r.Y - S(2), bw, S(18));
                        using (var path = RoundRect(br, S(9))) using (var bb = new SolidBrush(Color.FromArgb(220, 40, 40))) g.FillPath(bb, path);
                        g.DrawString(txt, f, Brushes.White, br.X + (bw - bs.Width) / 2, br.Y + (br.Height - bs.Height) / 2);
                    }
                _buttons.Add((Rectangle.Round(r), "tool:" + t.Id));
                x -= size + gap;
            }
        }

        void DrawLeftControls(Graphics g)
        {
            float d = S(48), x = S(10), y = S(10);
            using (var ring = new Pen(Chrome, S(2.5f)))
            using (var halo = new Pen(Color.FromArgb(150, 0, 0, 0), S(5)))
            using (var bg = new SolidBrush(Color.FromArgb(70, 0, 0, 0)))
            {
                void Circle(RectangleF r) { g.FillEllipse(bg, r); g.DrawEllipse(halo, r); g.DrawEllipse(ring, r); }
                var north = new RectangleF(x, y, d, d);
                Circle(north);
                Icons.Draw(g, "north", RectangleF.Inflate(north, -S(9), -S(9)), Color.FromArgb(230, 40, 40), S(2));
                _buttons.Add((Rectangle.Round(north), "north"));

                var loc = new RectangleF(x, y + d + S(12), d, d);
                if (FollowSelf) using (var on = new SolidBrush(Color.FromArgb(120, 40, 200, 70))) g.FillEllipse(on, loc);
                Circle(loc);
                Icons.Draw(g, "locate", RectangleF.Inflate(loc, -S(10), -S(10)), Chrome, S(2.4f));
                _buttons.Add((Rectangle.Round(loc), "self"));

                // Zoom pill
                var pill = new RectangleF(x, loc.Bottom + S(12), d, d * 2);
                using (var path = RoundRect(pill, d / 2))
                {
                    g.FillPath(bg, path); g.DrawPath(halo, path); g.DrawPath(ring, path);
                }
                var zin = new RectangleF(pill.X, pill.Y, d, d);
                var zout = new RectangleF(pill.X, pill.Y + d, d, d);
                Icons.Draw(g, "plus", RectangleF.Inflate(zin, -S(12), -S(12)), Chrome, S(3.2f));
                Icons.Draw(g, "minus", RectangleF.Inflate(zout, -S(12), -S(12)), Chrome, S(3.2f));
                _buttons.Add((Rectangle.Round(zin), "in"));
                _buttons.Add((Rectangle.Round(zout), "out"));
            }
        }

        void DrawPanPad(Graphics g)
        {
            // Below the zoom pill. For when the tablet doesn't pass mouse drags through to a hosted Windows app.
            float b = S(36), gap = S(4), x0 = S(4);
            float y0 = S(10) + S(48) * 4 + S(24) + S(20);
            if (y0 + 3 * b + 2 * gap > Height - S(80)) return;
            using (var bg = new SolidBrush(Color.FromArgb(70, 0, 0, 0)))
            using (var ring = new Pen(Color.FromArgb(160, 40, 200, 70), S(1.5f)))
            using (var f = new Font("Segoe UI", S(12), FontStyle.Bold, GraphicsUnit.Pixel))
            using (var tb = new SolidBrush(Chrome))
                foreach (var (id, t, col, row) in new[] { ("up", "▲", 1, 0), ("left", "◀", 0, 1), ("right", "▶", 2, 1), ("down", "▼", 1, 2) })
                {
                    var r = new RectangleF(x0 + col * (b + gap), y0 + row * (b + gap), b, b);
                    g.FillEllipse(bg, r); g.DrawEllipse(ring, r);
                    var sz = g.MeasureString(t, f);
                    g.DrawString(t, f, tb, r.X + (r.Width - sz.Width) / 2, r.Y + (r.Height - sz.Height) / 2);
                    _buttons.Add((Rectangle.Round(r), id));
                }
        }

        /// <summary>The imagery layer the view is about: the first visible one that isn't elevation.</summary>
        public IMapLayer Imagery => Layers.FirstOrDefault(l => l.Visible && !(l is ReliefLayer));

        void DrawImageryOutline(Graphics g, Viewport vp)
        {
            // An online source states no extent (its bounds are only what has loaded so far): no outline.
            if (Imagery is OnlineTileLayer) return;
            var b = Imagery?.Bounds;
            if (b == null) return;
            var a = vp.ToScreen(b[0], b[3]); var c = vp.ToScreen(b[1], b[2]);
            var r = RectangleF.FromLTRB(a.X, a.Y, c.X, c.Y);
            if (r.Width > vp.Width * 3 && r.Height > vp.Height * 3) return; // inside it: nothing to show
            // Zoomed far out the coverage can be a few pixels: keep it at least big enough to spot.
            float min = S(14);
            if (r.Width < min) r = new RectangleF(r.X + r.Width / 2 - min / 2, r.Y, min, r.Height);
            if (r.Height < min) r = new RectangleF(r.X, r.Y + r.Height / 2 - min / 2, r.Width, min);
            var st = g.Save();
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using (var halo = new Pen(Color.FromArgb(140, 0, 0, 0), S(4)))
            using (var pen = new Pen(ImageryOutlineColor, S(2)) { DashStyle = DashStyle.Dash })
            { g.DrawRectangle(halo, r.X, r.Y, r.Width, r.Height); g.DrawRectangle(pen, r.X, r.Y, r.Width, r.Height); }
            if (r.Width > S(60) && r.Height > S(24))
                using (var f = new Font("Segoe UI", S(12), FontStyle.Bold, GraphicsUnit.Pixel))
                using (var tb = new SolidBrush(ImageryOutlineColor))
                    g.DrawString(Imagery.Name, f, tb, r.X + S(4), r.Y + S(3));
            g.Restore(st);
        }

        public static readonly Color ImageryOutlineColor = Color.FromArgb(120, 220, 255);

        /// <summary>Why the imagery isn't on screen, or null when it is (or unknown).</summary>
        public string ImageryMissing()
        {
            var img = Imagery;
            if (img == null) return null;
            if (img is TileLayerBase tl && View.Zoom < tl.MinZoom - 0.5)
                return $"Zoomed out past {img.Name} (it starts at zoom {tl.MinZoom}). Tap to zoom to the imagery.";
            var b = img is OnlineTileLayer ? null : img.Bounds;
            if (b != null)
            {
                View.FromScreen(0, 0, out double n, out double w); View.FromScreen(VW, Height, out double s, out double e);
                if (s > b[0] || n < b[1] || w > b[2] || e < b[3]) return $"{img.Name} is off screen. Tap to go to the imagery.";
            }
            return null;
        }

        /// <summary>Shows the imagery: its whole coverage when known, at a zoom where its tiles draw.</summary>
        public bool ZoomToImagery()
        {
            var img = Imagery;
            if (img == null) return false;
            var b = img.Bounds;
            if (img is OnlineTileLayer)
            {
                // Only where tiles have loaded is known: go there (or stay on you), at the source's first zoom.
                if (Store?.Self == null && b != null) { FollowSelf = false; View.CenterLat = (b[0] + b[1]) / 2; View.CenterLon = (b[2] + b[3]) / 2; }
            }
            else if (b != null) { FollowSelf = false; FitBounds(b[0], b[1], b[2], b[3]); }
            if (img is TileLayerBase tl && View.Zoom < tl.MinZoom) View.Zoom = tl.MinZoom;
            Invalidate(); ViewChanged?.Invoke();
            return true;
        }

        /// <summary>A MEDEVAC / CASEVAC request (v0.9.34): a red cross on a white rounded square, as ATAK marks one.</summary>
        void DrawMedevac(Graphics g, PointF p, int alpha)
        {
            float h = S(11);
            var r = new RectangleF(p.X - h, p.Y - h, h * 2, h * 2);
            using (var path = RoundRect(r, S(4)))
            using (var fill = new SolidBrush(Color.FromArgb(alpha, 250, 250, 250)))
            using (var pen = new Pen(Color.FromArgb(alpha, 20, 20, 20), S(1.4f)))
            { g.FillPath(fill, path); g.DrawPath(pen, path); }
            float a = h * 0.72f, b = h * 0.26f;
            using (var red = new SolidBrush(Color.FromArgb(alpha, 210, 25, 25)))
            {
                g.FillRectangle(red, p.X - b, p.Y - a, b * 2, a * 2);
                g.FillRectangle(red, p.X - a, p.Y - b, a * 2, b * 2);
            }
        }

        // ---------- emergencies (v0.9.32) ----------

        public static readonly Color AlertRed = Color.FromArgb(220, 30, 30);

        /// <summary>Flashes twice a second: the banner border and the map ring.</summary>
        static bool AlertPhase => DateTime.UtcNow.Millisecond < 500;

        /// <summary>Red banners under the top bar, newest first. Returns the height they take (0 when none).</summary>
        float DrawAlertBanners(Graphics g)
        {
            _alertRects.Clear();
            if (AlertBanners == null || AlertBanners.Count == 0) return 0;
            float y = S(62), x0 = S(8), maxW = Math.Max(S(220), VW - S(16));
            using (var f = new Font("Segoe UI", S(14), FontStyle.Bold, GraphicsUnit.Pixel))
            using (var fx = new Font("Segoe UI", S(16), FontStyle.Bold, GraphicsUnit.Pixel))
                foreach (var b in AlertBanners)
                {
                    float dismissW = b.Dismiss != null ? S(34) : 0;
                    var sz = g.MeasureString(b.Text, f, (int)(maxW - S(52) - dismissW));
                    float w = Math.Min(maxW, sz.Width + S(52) + dismissW);
                    var r = new RectangleF((VW - w) / 2, y, w, Math.Max(S(34), sz.Height + S(12)));
                    if (r.X < x0) r.X = x0;
                    using (var path = RoundRect(r, S(6)))
                    using (var fill = new SolidBrush(b.Own ? Color.FromArgb(235, 150, 20, 20) : Color.FromArgb(235, AlertRed)))
                    using (var pen = new Pen(AlertPhase ? Color.Yellow : Color.White, S(2.5f)))
                    { g.FillPath(fill, path); g.DrawPath(pen, path); }
                    // a warning triangle with "!"
                    var tri = new[] { new PointF(r.X + S(22), r.Y + r.Height / 2 - S(10)), new PointF(r.X + S(33), r.Y + r.Height / 2 + S(9)), new PointF(r.X + S(11), r.Y + r.Height / 2 + S(9)) };
                    g.FillPolygon(Brushes.Yellow, tri);
                    using (var fb = new Font("Segoe UI", S(12), FontStyle.Bold, GraphicsUnit.Pixel))
                    using (var fmtc = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
                        g.DrawString("!", fb, Brushes.Black, new RectangleF(r.X + S(11), r.Y + r.Height / 2 - S(5), S(22), S(14)), fmtc);
                    g.DrawString(b.Text, f, Brushes.White, new RectangleF(r.X + S(42), r.Y + (r.Height - sz.Height) / 2, sz.Width + S(2), sz.Height));
                    var dr = RectangleF.Empty;
                    if (b.Dismiss != null)
                    {
                        dr = new RectangleF(r.Right - dismissW, r.Y, dismissW, r.Height);
                        using (var pen = new Pen(Color.FromArgb(160, 255, 255, 255), S(1))) g.DrawLine(pen, dr.X, r.Y + S(6), dr.X, r.Bottom - S(6));
                        using (var fmtc = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
                            g.DrawString("×", fx, Brushes.White, dr, fmtc);
                    }
                    _alertRects.Add((r, dr, b));
                    y = r.Bottom + S(4);
                }
            return y - S(62);
        }

        /// <summary>A pulsing red ring with a label where each emergency is.</summary>
        void DrawAlertMarks(Graphics g)
        {
            if (AlertMarks == null) return;
            foreach (var (lat, lon, label) in AlertMarks)
            {
                var p = View.ToScreen(lat, lon);
                float rad = AlertPhase ? S(30) : S(24);
                using (var halo = new Pen(Color.FromArgb(150, 0, 0, 0), S(6))) g.DrawEllipse(halo, p.X - rad, p.Y - rad, rad * 2, rad * 2);
                using (var pen = new Pen(AlertRed, S(3.5f))) g.DrawEllipse(pen, p.X - rad, p.Y - rad, rad * 2, rad * 2);
                using (var pen = new Pen(Color.FromArgb(160, AlertRed), S(2))) g.DrawEllipse(pen, p.X - rad - S(8), p.Y - rad - S(8), (rad + S(8)) * 2, (rad + S(8)) * 2);
                using (var f = new Font("Segoe UI", S(12), FontStyle.Bold, GraphicsUnit.Pixel))
                {
                    var sz = g.MeasureString(label, f);
                    var r = new RectangleF(p.X - sz.Width / 2 - S(5), p.Y + rad + S(10), sz.Width + S(10), sz.Height + S(2));
                    using (var path = RoundRect(r, S(4))) using (var b = new SolidBrush(Color.FromArgb(230, AlertRed))) g.FillPath(b, path);
                    g.DrawString(label, f, Brushes.White, r.X + S(5), r.Y + S(1));
                }
            }
        }

        void DrawImageryHint(Graphics g)
        {
            _imageryHintRect = RectangleF.Empty;
            ImageryHint = ImageryMissing();
            if (ImageryHint == null) return;
            using (var f = new Font("Segoe UI", S(13), FontStyle.Bold, GraphicsUnit.Pixel))
            {
                var sz = g.MeasureString(ImageryHint, f, (int)Math.Max(S(200), VW - S(300)));
                var r = new RectangleF((VW - sz.Width) / 2 - S(10), Height - S(110) - sz.Height, sz.Width + S(20), sz.Height + S(10));
                _imageryHintRect = r;
                using (var path = RoundRect(r, S(6))) using (var b = new SolidBrush(Color.FromArgb(225, 20, 50, 70))) using (var pen = new Pen(ImageryOutlineColor, S(1.5f)))
                { g.FillPath(b, path); g.DrawPath(pen, path); }
                g.DrawString(ImageryHint, f, Brushes.White, new RectangleF(r.X + S(10), r.Y + S(5), sz.Width + S(2), sz.Height));
            }
        }

        void DrawRangeBearing(Graphics g, Track me)
        {
            RbRange = RbBearing = double.NaN; RbLabelRect = RectangleF.Empty;
            if (!ShowRangeBearing || me == null || double.IsNaN(_cursorLat)) return;
            double lat0 = me.Event.Lat, lon0 = me.Event.Lon;
            RbRange = GeoMath.Distance(lat0, lon0, _cursorLat, _cursorLon);
            RbBearing = GeoMath.Bearing(lat0, lon0, _cursorLat, _cursorLon);
            RbLat = lat0; RbLon = lon0;
            var a = View.ToScreen(lat0, lon0); var b = View.ToScreen(_cursorLat, _cursorLon);
            var st = g.Save();
            g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            using (var halo = new Pen(Color.FromArgb(170, 0, 0, 0), S(3.2f)))
            using (var line = new Pen(RbColor, S(1.4f)))
            { g.DrawLine(halo, a, b); g.DrawLine(line, a, b); }
            float rr = S(5);
            using (var br = new SolidBrush(RbColor)) g.FillEllipse(br, b.X - rr, b.Y - rr, rr * 2, rr * 2);
            if (RbLabelPlace == "cursor")
            {
                string text = RbNow;
                using (var f = new Font("Segoe UI", S(14), FontStyle.Bold, GraphicsUnit.Pixel))
                {
                    var sz = g.MeasureString(text, f);
                    // Beside the cursor, on the side away from ownship, kept on the map
                    // (right of and below the cursor the label clears the pointer arrow).
                    float x = b.X + (b.X >= a.X ? S(18) : -S(14) - sz.Width - S(12)), y = b.Y + (b.Y >= a.Y ? S(26) : -S(10) - sz.Height - S(6));
                    x = Math.Max(S(4), Math.Min(VW - sz.Width - S(16), x)); y = Math.Max(S(56), Math.Min(Height - sz.Height - S(70), y));
                    DrawRbPill(g, f, text, x, y, sz);
                }
            }
            g.Restore(st);
        }

        public static readonly Color RbColor = Color.FromArgb(230, 180, 20);

        void DrawRbPill(Graphics g, Font f, string text, float x, float y, SizeF sz)
        {
            var r = new RectangleF(x, y, sz.Width + S(12), sz.Height + S(6));
            RbLabelRect = r;
            using (var path = RoundRect(r, S(5))) using (var bg = new SolidBrush(Color.FromArgb(215, 20, 24, 30))) using (var pen = new Pen(RbColor, S(1.2f)))
            { g.FillPath(bg, path); g.DrawPath(pen, path); }
            using (var tb = new SolidBrush(RbColor)) g.DrawString(text, f, tb, r.X + S(6), r.Y + S(3));
        }

        /// <summary>ATAK-style R&amp;B text: bearing in whole degrees, true or (v0.9.22, setting Bearings=magnetic) magnetic
        /// at the start point (lat, lon), then range (metres under 1 km, else km).</summary>
        public static string RbText(double range, double bearing, double lat, double lon)
            => Bearings.Format(bearing, lat, lon) + "  " + GeoMath.FormatDistance(range);

        /// <summary>The R&amp;B readout as shown now (from own position).</summary>
        public string RbNow => RbText(RbRange, RbBearing, RbLat, RbLon);
        public double RbLat = double.NaN, RbLon = double.NaN;

        /// <summary>
        /// v0.9.31: while the layer filter hides anything, a pill under the zoom buttons says how much ("12 hidden"),
        /// so a forgotten filter can't leave a player wondering where everyone went. Tapping it opens the filter.
        /// </summary>
        void DrawFilterPill(Graphics g)
        {
            FilterPillRect = RectangleF.Empty;
            if (FilterHiddenCount <= 0) return;
            string text = FilterHiddenCount + " hidden";
            using (var f = new Font("Segoe UI", S(13), FontStyle.Bold, GraphicsUnit.Pixel))
            {
                var sz = g.MeasureString(text, f);
                // Under the zoom pill, or under the pan pad when it is drawn (DrawPanPad's own sums).
                float d = S(48), top = S(10) + d + S(12) + d + S(12) + d * 2 + S(14);
                float padTop = S(10) + S(48) * 4 + S(24) + S(20), padBottom = padTop + 3 * S(36) + 2 * S(4);
                if (ShowPanPad && padBottom <= Height - S(80)) top = padBottom + S(12);
                var r = new RectangleF(S(10), top, S(24) + sz.Width + S(12), Math.Max(S(30), sz.Height + S(10)));
                using (var path = RoundRect(r, r.Height / 2))
                using (var b = new SolidBrush(Color.FromArgb(215, 90, 60, 0)))
                using (var pen = new Pen(Color.Orange, S(1.5f))) { g.FillPath(b, path); g.DrawPath(pen, path); }
                Icons.Draw(g, "filter", new RectangleF(r.X + S(7), r.Y + (r.Height - S(16)) / 2, S(16), S(16)), Color.Orange, S(1.6f), halo: false);
                using (var tb = new SolidBrush(Color.White)) using (var fmt = new StringFormat { LineAlignment = StringAlignment.Center })
                    g.DrawString(text, f, tb, new RectangleF(r.X + S(27), r.Y, r.Width - S(27), r.Height), fmt);
                FilterPillRect = r;
                _buttons.Add((Rectangle.Round(r), "filter"));
            }
        }

        void DrawPositionReadout(Graphics g)
        {
            // Cursor position when the mouse is over the map, else the map centre.
            double lat = _cursorLat, lon = _cursorLon;
            if (double.IsNaN(lat)) { lat = View.CenterLat; lon = View.CenterLon; }
            string text = Mgrs.FromLatLon(lat, lon);
            if (Elevation != null)
            {
                double z = Elevation.Sample(lat, lon);
                text += double.IsNaN(z) ? "" : "  " + Units.FtMsl(z);
            }
            using (var f = new Font("Segoe UI", S(14), FontStyle.Regular, GraphicsUnit.Pixel))
            {
                var sz = g.MeasureString(text, f);
                var r = new RectangleF(S(10), Height - S(62), sz.Width + S(14), sz.Height + S(6));
                using (var path = RoundRect(r, S(6))) using (var b = new SolidBrush(PillBg)) g.FillPath(b, path);
                g.DrawString(text, f, Brushes.White, r.X + S(7), r.Y + S(3));
                if (GotoClicked != null) _buttons.Add((Rectangle.Round(r), "goto"));   // v0.9.33: tap the grid to type one
            }
            // Range and bearing in the corner, just above the grid readout.
            if (RbLabelPlace != "cursor" && !double.IsNaN(RbRange))
                using (var f = new Font("Segoe UI", S(14), FontStyle.Bold, GraphicsUnit.Pixel))
                {
                    string rb = "R&B " + RbNow;
                    var sz = g.MeasureString(rb, f);
                    DrawRbPill(g, f, rb, S(10), Height - S(62) - sz.Height - S(12), sz);
                }
            DrawScaleBar(g, S(10), Height - S(14));
        }

        void DrawScaleBar(Graphics g, float x, float y)
        {
            double mpp = View.MetersPerPixel;
            double target = S(140) * mpp;
            double pow = Math.Pow(10, Math.Floor(Math.Log10(target)));
            double nice = new[] { 1, 2, 5, 10 }.Select(k => k * pow).Last(v => v <= target);
            float len = (float)(nice / mpp);
            using (var halo = new Pen(Color.FromArgb(160, 0, 0, 0), S(4)))
            using (var pen = new Pen(Color.White, S(1.6f)))
            {
                foreach (var pn in new[] { halo, pen })
                {
                    g.DrawLine(pn, x, y, x + len, y);
                    g.DrawLine(pn, x, y - S(8), x, y); g.DrawLine(pn, x + len, y - S(8), x + len, y);
                }
            }
            string label = GeoMath.FormatDistance(nice);
            using (var f = new Font("Segoe UI", S(12), FontStyle.Bold, GraphicsUnit.Pixel))
            {
                var sz = g.MeasureString(label, f);
                var r = new RectangleF(x + len / 2 - sz.Width / 2 - S(5), y - sz.Height / 2 - S(1), sz.Width + S(10), sz.Height + S(2));
                using (var path = RoundRect(r, r.Height / 2)) using (var b = new SolidBrush(Color.FromArgb(220, 15, 15, 15))) g.FillPath(b, path);
                g.DrawString(label, f, Brushes.White, r.X + S(5), r.Y + S(1));
            }
        }

        /// <summary>The bottom-right own-position box's lines (for the release check).</summary>
        public List<string> SelfBoxText(Track me) => SelfBoxLines(me).Select(l => l.text).ToList();

        void DrawSelfBox(Graphics g, Track me)
        {
            var lines = SelfBoxLines(me);
            DrawSelfBoxLines(g, lines);
        }

        List<(string text, Color color)> SelfBoxLines(Track me)
        {
            var e = me.Event;
            var lines = new List<(string text, Color color)>
            {
                ("Callsign: " + e.DisplayName, Color.FromArgb(80, 220, 255)),
                (Mgrs.FromLatLon(e.Lat, e.Lon), Color.FromArgb(80, 220, 255)),
            };
            string alt = double.IsNaN(e.Hae) ? "---- ft MSL" : Units.FtMsl(Geoid.MslFromHae(e.Hae, e.Lat, e.Lon));
            // v0.9.18 (Rob): no ground elevation here; it stays on the details page.
            lines.Add((alt, Color.FromArgb(80, 220, 255)));
            string spd = double.IsNaN(e.Speed) ? "--- km/h" : $"{e.Speed * 3.6:0} km/h";
            string crs = Bearings.Format(e.Course, e.Lat, e.Lon);
            lines.Add(($"{crs}   {spd}", Color.FromArgb(80, 220, 255)));
            bool stale = (DateTime.UtcNow - me.ReceivedUtc).TotalSeconds > 10;
            if (stale) lines.Insert(0, ("NO GPS", Color.FromArgb(255, 70, 70)));
            return lines;
        }

        void DrawSelfBoxLines(Graphics g, List<(string text, Color color)> lines)
        {
            using (var f = new Font("Segoe UI", S(12), FontStyle.Regular, GraphicsUnit.Pixel))
            {
                float lh = f.GetHeight(g);
                float w = lines.Max(l => g.MeasureString(l.text, f).Width) + S(14);
                float h = lh * lines.Count + S(8);
                var r = new RectangleF(VW - w - S(10), Height - h - S(10), w, h);
                using (var b = new SolidBrush(Color.FromArgb(185, 10, 10, 10))) g.FillRectangle(b, r);
                float y = r.Y + S(4);
                foreach (var (text, color) in lines)
                {
                    using (var tb = new SolidBrush(color)) g.DrawString(text, f, tb, r.X + S(7), y);
                    y += lh;
                }
            }
        }

        static GraphicsPath RoundRect(RectangleF r, float rad)
        {
            var path = new GraphicsPath();
            float d = Math.Min(rad * 2, Math.Min(r.Width, r.Height));
            path.AddArc(r.X, r.Y, d, d, 180, 90);
            path.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            path.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            path.CloseFigure();
            return path;
        }

        /// <summary>Text lines describing a track, for the details panel.</summary>
        public List<string> DetailLines(Track t, CotEvent self)
        {
            var e = t.Event;
            var lines = new List<string> { Describe(e.Type), Mgrs.FromLatLon(e.Lat, e.Lon), $"{e.Lat:0.00000}, {e.Lon:0.00000}" };
            if (!double.IsNaN(e.Hae)) lines.Add("Altitude " + Units.FtMsl(Geoid.MslFromHae(e.Hae, e.Lat, e.Lon)));
            if (Elevation != null) { double z = Elevation.Sample(e.Lat, e.Lon); if (!double.IsNaN(z)) lines.Add("Ground " + Units.FtMsl(z)); }
            if (!double.IsNaN(e.Course)) lines.Add("Course " + Bearings.Format(e.Course, e.Lat, e.Lon) + (double.IsNaN(e.Speed) ? "" : $"   {e.Speed * 3.6:0} km/h"));
            if (self != null && self.Uid != e.Uid)
                lines.Add($"From me: {GeoMath.FormatDistance(GeoMath.Distance(self.Lat, self.Lon, e.Lat, e.Lon))} @ {Bearings.Format(GeoMath.Bearing(self.Lat, self.Lon, e.Lat, e.Lon), self.Lat, self.Lon)}");
            if (e.IsSpi)
            {
                lines[0] = "SPI (laser spot)  [" + e.Type + "]";
                var p = e.ParentUid == null ? null : Store?.Snapshot().FirstOrDefault(x => x.Event.Uid == e.ParentUid)?.Event;
                if (p != null)
                    lines.Add($"Lased by {p.DisplayName}: {GeoMath.FormatDistance(GeoMath.Distance(p.Lat, p.Lon, e.Lat, e.Lon))} @ {Bearings.Format(GeoMath.Bearing(p.Lat, p.Lon, e.Lat, e.Lon), p.Lat, p.Lon)}");
            }
            if (!string.IsNullOrEmpty(e.GroupName)) lines.Add($"Team: {e.GroupName} {e.GroupRole}".Trim());
            if (e.Sidc != null) lines.Add("2525C: " + e.Sidc);
            foreach (var code in new[] { "T", "T1", "M", "H", "W", "AM" })
                if (!string.IsNullOrEmpty(e.Mod(code))) lines.Add($"{ModName(code)}: {e.Mod(code)}" + (code == "AM" ? " m" : ""));
            if (!string.IsNullOrEmpty(e.Remarks)) lines.Add("Remarks: " + e.Remarks);
            lines.Add($"UID: {e.Uid}");
            lines.Add($"Updated {(DateTime.UtcNow - t.ReceivedUtc).TotalSeconds:0} s ago");
            return lines;
        }

        static string ModName(string code)
        {
            switch (code)
            {
                case "T": return "Designation";
                case "T1": return "Designation 2";
                case "M": return "Higher formation";
                case "H": return "Additional info";
                case "W": return "DTG";
                case "AM": return "Radius";
                default: return code;
            }
        }

        public static string Describe(string type)
        {
            if (type.StartsWith("a-"))
            {
                var p = type.Split('-');
                string aff = p.Length > 1 ? (p[1] == "f" ? "Friendly" : p[1] == "h" ? "Hostile" : p[1] == "n" ? "Neutral" : p[1] == "u" ? "Unknown" : p[1] == "s" ? "Suspect" : p[1]) : "";
                string fn = p.Length > 3 ? string.Join("-", p.Skip(3)) : "";
                string what = fn.StartsWith("U-C-I") ? "infantry" : fn.StartsWith("E-V-A-T") ? "tank" : fn.StartsWith("E-V-A-A") ? "APC / IFV"
                    : fn.StartsWith("E-V-A") ? "armoured vehicle" : fn.StartsWith("E-V-U") ? "utility vehicle" : fn.StartsWith("E-V") ? "vehicle"
                    : fn.StartsWith("E-W-H") ? "artillery" : fn.StartsWith("E-W") ? "weapon" : fn.StartsWith("M-H") ? "helicopter"
                    : fn.StartsWith("M-F") ? "fixed wing" : p.Length > 2 && p[2] == "S" ? "surface vessel" : p.Length > 2 && p[2] == "A" ? "air" : "ground";
                if (fn.EndsWith("-Q")) what = "UAV (" + what + ")";
                return $"{aff} {what}  [{type}]";
            }
            if (type.StartsWith("b-m-p")) return $"Marker  [{type}]";
            if (type.StartsWith("b-r-f-h-c")) return $"MEDEVAC request  [{type}]";
            if (type.StartsWith("u-d")) return $"Drawing  [{type}]";
            return type;
        }
    }

    /// <summary>One emergency banner (MapView.AlertBanners).</summary>
    public class AlertBanner
    {
        public string Text;
        /// <summary>Our own alert (darker red, no ×).</summary>
        public bool Own;
        public Action Click;
        /// <summary>The × at the right end: takes the banner down here. Null: no ✕.</summary>
        public Action Dismiss;
    }
}
