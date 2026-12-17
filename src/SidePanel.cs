using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;

namespace ArmaTakMap
{
    /// <summary>
    /// The side panel, drawn by the map control itself instead of being built from Windows child controls.
    /// Inside Rabbit Field Tablet the map's own drawing shows but child windows (buttons, labels, lists) did
    /// not, so the panel uses only GDI drawing and the map's mouse and keyboard events.
    /// </summary>
    public class SidePanel
    {
        public bool Open;
        public string Title = "";
        public readonly List<PanelItem> Items = new List<PanelItem>();
        public Action Back, Close;
        public float Scroll;
        public FieldItem Focused;
        /// <summary>Items from this index on are pinned to the bottom of the panel and don't scroll
        /// (the chat input and quick messages); -1 = everything scrolls.</summary>
        public int PinFrom = -1;

        public static readonly Color PanelBg = Color.FromArgb(24, 26, 30);
        public static readonly Color HeaderBg = Color.FromArgb(30, 58, 95);
        public static readonly Color TileBg = Color.FromArgb(38, 42, 48);
        public static readonly Color Accent = Color.FromArgb(40, 200, 70);
        public static readonly Color AccentBg = Color.FromArgb(30, 90, 45);
        public static readonly Color Border = Color.FromArgb(60, 64, 72);

        internal float Dpi = 1f;
        internal float S(float v) => v * Dpi;
        RectangleF _bounds, _back, _close, _body, _scrollArea, _footer;
        RectangleF _upBtn, _downBtn, _latestBtn;
        float _contentHeight;
        public RectangleF ScrollArea => _scrollArea;
        public RectangleF FooterRect => _footer;
        public RectangleF UpButton => _upBtn;
        public RectangleF DownButton => _downBtn;
        public RectangleF LatestButton => _latestBtn;
        /// <summary>Scrolled to the end (or nothing to scroll), as of the last paint.</summary>
        public bool AtBottom => Scroll >= MaxScroll - S(4);
        readonly Dictionary<string, Bitmap> _icons = new Dictionary<string, Bitmap>();

        public void Clear() { Items.Clear(); Focused = null; PinFrom = -1; }

        public T Add<T>(T item) where T : PanelItem { Items.Add(item); return item; }
        public void Heading(string text) => Add(new HeadingItem { Text = text });
        public TextItem Text(string text, Color? color = null, float size = 13) => Add(new TextItem { Text = text, Color = color ?? Color.Silver, Size = size });
        public ButtonItem Button(string text, Action onClick, bool accent = false, bool half = false)
            => Add(new ButtonItem { Text = text, OnClick = onClick, Accent = accent, Half = half });

        public float MaxScroll => Math.Max(0, _contentHeight - _scrollArea.Height + S(12));

        public bool Contains(Point p) => Open && _bounds.Contains(p);

        // ---------- painting ----------

        public void Paint(Graphics g, Rectangle bounds)
        {
            _bounds = bounds;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using (var bg = new SolidBrush(PanelBg)) g.FillRectangle(bg, bounds);
            using (var edge = new Pen(Color.FromArgb(10, 10, 12), S(2))) g.DrawLine(edge, bounds.X, bounds.Y, bounds.X, bounds.Bottom);

            float hh = S(44);
            var header = new RectangleF(bounds.X, bounds.Y, bounds.Width, hh);
            using (var hb = new SolidBrush(HeaderBg)) g.FillRectangle(hb, header);
            _back = new RectangleF(header.X, header.Y, hh, hh);
            _close = new RectangleF(header.Right - hh, header.Y, hh, hh);
            Icons.Draw(g, "back", RectangleF.Inflate(_back, -S(13), -S(13)), Color.White, S(2.6f));
            using (var pen = new Pen(Color.White, S(2.6f)) { StartCap = LineCap.Round, EndCap = LineCap.Round })
            {
                var c = RectangleF.Inflate(_close, -S(15), -S(15));
                g.DrawLine(pen, c.Left, c.Top, c.Right, c.Bottom);
                g.DrawLine(pen, c.Right, c.Top, c.Left, c.Bottom);
            }
            using (var f = new Font("Segoe UI", S(16), FontStyle.Bold, GraphicsUnit.Pixel))
            using (var fmt = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center, Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap })
                g.DrawString(Title, f, Brushes.White, new RectangleF(_back.Right, header.Y, _close.Left - _back.Right, hh), fmt);

            _body = new RectangleF(bounds.X, header.Bottom, bounds.Width, bounds.Height - hh);
            float pad = S(10), x = _body.X + pad, w = _body.Width - 2 * pad;
            int pin = PinFrom >= 0 && PinFrom < Items.Count ? PinFrom : Items.Count;

            // Pinned footer: measured, then placed at the bottom of the panel.
            float footH = pin < Items.Count ? Layout(g, x, w, 0, pin, Items.Count) + 2 * pad : 0;
            footH = Math.Min(footH, _body.Height * 0.75f);
            _footer = new RectangleF(_body.X, _body.Bottom - footH, _body.Width, footH);
            _scrollArea = new RectangleF(_body.X, _body.Y, _body.Width, _body.Height - footH);

            var state = g.Save();
            g.SetClip(_scrollArea);
            // Lay out once to learn the height, so scrolling can be clamped before drawing.
            _contentHeight = Layout(g, x, w, 0, 0, pin);
            Scroll = Math.Max(0, Math.Min(Scroll, MaxScroll));
            Layout(g, x, w, _scrollArea.Y + pad - Scroll, 0, pin);
            for (int i = 0; i < pin; i++) { var it = Items[i]; if (it.Rect.Bottom >= _scrollArea.Top && it.Rect.Top <= _scrollArea.Bottom) it.Draw(g, this); }
            g.Restore(state);

            if (footH > 0)
            {
                state = g.Save();
                g.SetClip(_footer);
                using (var fb = new SolidBrush(Color.FromArgb(30, 33, 38))) g.FillRectangle(fb, _footer);
                using (var sep = new Pen(Border, S(1.5f))) g.DrawLine(sep, _footer.Left, _footer.Top, _footer.Right, _footer.Top);
                Layout(g, x, w, _footer.Y + pad, pin, Items.Count);
                for (int i = pin; i < Items.Count; i++) Items[i].Draw(g, this);
                g.Restore(state);
            }
            else for (int i = pin; i < Items.Count; i++) Items[i].Rect = RectangleF.Empty;

            _upBtn = _downBtn = _latestBtn = RectangleF.Empty;
            if (MaxScroll > 0)
            {
                float track = _scrollArea.Height - S(8);
                float thumb = Math.Max(S(30), track * _scrollArea.Height / (_contentHeight + S(12)));
                float ty = _scrollArea.Y + S(4) + (track - thumb) * Scroll / MaxScroll;
                using (var sb = new SolidBrush(Color.FromArgb(120, 200, 200, 200)))
                    g.FillRectangle(sb, _scrollArea.Right - S(5), ty, S(3), thumb);
                if (pin < Items.Count)
                {
                    // On-screen scrolling, for hosts where drags and the wheel don't reach the app.
                    float bs = S(34);
                    _upBtn = new RectangleF(_scrollArea.Right - bs - S(10), _scrollArea.Y + S(6), bs, bs);
                    _downBtn = new RectangleF(_upBtn.X, _scrollArea.Bottom - bs - S(6), bs, bs);
                    DrawRound(g, _upBtn, true, Scroll > 0);
                    DrawRound(g, _downBtn, false, !AtBottom);
                    if (!AtBottom)
                    {
                        using (var f = new Font("Segoe UI", S(13), FontStyle.Bold, GraphicsUnit.Pixel))
                        {
                            string t = "Latest ↓";
                            var sz = g.MeasureString(t, f);
                            _latestBtn = new RectangleF(_scrollArea.X + (_scrollArea.Width - sz.Width - S(20)) / 2, _scrollArea.Bottom - sz.Height - S(16), sz.Width + S(20), sz.Height + S(8));
                            using (var path = RoundRect(_latestBtn, _latestBtn.Height / 2)) using (var b = new SolidBrush(AccentBg)) using (var pen = new Pen(Accent, S(1.5f)))
                            { g.FillPath(b, path); g.DrawPath(pen, path); }
                            g.DrawString(t, f, Brushes.White, _latestBtn.X + S(10), _latestBtn.Y + S(4));
                        }
                    }
                }
            }
        }

        void DrawRound(Graphics g, RectangleF r, bool up, bool enabled)
        {
            using (var b = new SolidBrush(Color.FromArgb(enabled ? 220 : 120, 38, 42, 48))) g.FillEllipse(b, r);
            using (var pen = new Pen(enabled ? Accent : Border, S(1.5f))) g.DrawEllipse(pen, r);
            float cx = r.X + r.Width / 2, cy = r.Y + r.Height / 2, a = r.Width * 0.22f;
            var pts = up ? new[] { new PointF(cx - a, cy + a * 0.5f), new PointF(cx + a, cy + a * 0.5f), new PointF(cx, cy - a * 0.7f) }
                         : new[] { new PointF(cx - a, cy - a * 0.5f), new PointF(cx + a, cy - a * 0.5f), new PointF(cx, cy + a * 0.7f) };
            using (var b = new SolidBrush(enabled ? Accent : Border)) g.FillPolygon(b, pts);
        }

        /// <summary>Places every item; returns the content height. Half-width buttons pair up on one row.</summary>
        float Layout(Graphics g, float x, float w, float y0, int from, int to)
        {
            float y = y0;
            for (int i = from; i < to; i++)
            {
                var it = Items[i];
                if (it is ButtonItem b && b.Half && i + 1 < to && Items[i + 1] is ButtonItem b2 && b2.Half)
                {
                    float hw = (w - S(6)) / 2, h = b.Measure(g, this, hw);
                    b.Rect = new RectangleF(x, y, hw, h);
                    b2.Rect = new RectangleF(x + hw + S(6), y, hw, h);
                    y += h + S(6); i++;
                    continue;
                }
                float ih = it.Measure(g, this, w);
                it.Rect = new RectangleF(x, y + it.TopGap(this), w, ih);
                y = it.Rect.Bottom + it.BottomGap(this);
            }
            return y - y0;
        }

        internal Bitmap Icon(string glyph, int size, Color color)
        {
            string key = glyph + size + color.ToArgb();
            if (!_icons.TryGetValue(key, out var bmp)) _icons[key] = bmp = Icons.Render(glyph, size, color);
            return bmp;
        }

        internal static GraphicsPath RoundRect(RectangleF r, float rad)
        {
            var p = new GraphicsPath();
            float d = Math.Min(rad * 2, Math.Min(r.Width, r.Height));
            if (d <= 0.5f) { p.AddRectangle(r); return p; }
            p.AddArc(r.X, r.Y, d, d, 180, 90);
            p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            p.CloseFigure();
            return p;
        }

        // ---------- input ----------

        public void Wheel(int delta) => Scroll = Math.Max(0, Math.Min(MaxScroll, Scroll - delta / 120f * S(60)));
        public void PageUp() => Scroll = Math.Max(0, Scroll - _scrollArea.Height * 0.8f);
        public void PageDown() => Scroll = Math.Min(MaxScroll, Scroll + _scrollArea.Height * 0.8f);
        public void ToEnd() => Scroll = MaxScroll;
        public void DragScroll(float dy) => Scroll = Math.Max(0, Math.Min(MaxScroll, Scroll - dy));

        /// <summary>Handles a tap. The action runs after hit-testing, because it may rebuild the items.</summary>
        public void Click(Point p)
        {
            Action run = null;
            if (_back.Contains(p)) run = Back;
            else if (_close.Contains(p)) run = Close;
            else if (_upBtn.Contains(p)) PageUp();
            else if (_downBtn.Contains(p)) PageDown();
            else if (_latestBtn.Contains(p)) ToEnd();
            else if (_body.Contains(p))
            {
                // Pinned items take the tap where they are; scrolled items only inside the scroll area.
                int pin = PinFrom >= 0 && PinFrom < Items.Count ? PinFrom : Items.Count;
                var hit = _footer.Contains(p) ? Items.Skip(pin).FirstOrDefault(i => i.Rect.Contains(p))
                        : _scrollArea.Contains(p) ? Items.Take(pin).FirstOrDefault(i => i.Rect.Contains(p)) : null;
                Focused = hit as FieldItem;
                if (hit != null) run = hit.Click(p, this);
            }
            run?.Invoke();
        }

        /// <summary>Typing into the focused field. Returns true when the key was used.</summary>
        public bool KeyChar(char c)
        {
            var f = Focused;
            if (f == null) return false;
            int max = f.MaxLength > 0 ? f.MaxLength : f.FreeText ? 240 : 60;
            if (c == (char)22 && f.FreeText)   // Ctrl+V pastes (one line)
            {
                string clip = "";
                try { if (System.Windows.Forms.Clipboard.ContainsText()) clip = System.Windows.Forms.Clipboard.GetText(); } catch { }
                clip = clip.Replace("\r\n", " ").Replace('\n', ' ').Replace('\r', ' ').Replace('\t', ' ');
                f.Value = (f.Value + clip).Length > max ? (f.Value + clip).Substring(0, max) : f.Value + clip;
            }
            else if (c == '\b') { if (f.Value.Length > 0) f.Value = f.Value.Substring(0, f.Value.Length - 1); }
            else if (c == '\r') { if (f.OnEnter != null) f.OnEnter(); else Focused = null; return true; }
            else if (c == (char)27) Focused = null;
            else if (f.FreeText ? !char.IsControl(c) : (char.IsDigit(c) || (!f.Numeric && (c == ',' || c == ' ')))) { if (f.Value.Length < max) f.Value += c; }
            else return true;
            f.Changed?.Invoke();
            return true;
        }
    }

    public abstract class PanelItem
    {
        public RectangleF Rect;
        public abstract float Measure(Graphics g, SidePanel p, float width);
        public abstract void Draw(Graphics g, SidePanel p);
        public virtual Action Click(Point pt, SidePanel p) => null;
        public virtual float TopGap(SidePanel p) => 0;
        public virtual float BottomGap(SidePanel p) => p.S(6);

        protected static Font F(SidePanel p, float px, FontStyle style = FontStyle.Regular)
            => new Font("Segoe UI", p.S(px), style, GraphicsUnit.Pixel);
    }

    public class HeadingItem : PanelItem
    {
        public string Text;
        public override float TopGap(SidePanel p) => p.S(8);
        public override float BottomGap(SidePanel p) => p.S(4);
        public override float Measure(Graphics g, SidePanel p, float width)
        { using (var f = F(p, 13.5f, FontStyle.Bold)) return g.MeasureString(Text, f, (int)width).Height; }
        public override void Draw(Graphics g, SidePanel p)
        { using (var f = F(p, 13.5f, FontStyle.Bold)) using (var b = new SolidBrush(Color.Gainsboro)) g.DrawString(Text, f, b, Rect); }
    }

    public class TextItem : PanelItem
    {
        public string Text; public Color Color; public float Size = 13;
        public override float BottomGap(SidePanel p) => p.S(10);
        public override float Measure(Graphics g, SidePanel p, float width)
        { using (var f = F(p, Size)) return string.IsNullOrEmpty(Text) ? 0 : g.MeasureString(Text, f, (int)width).Height; }
        public override void Draw(Graphics g, SidePanel p)
        { using (var f = F(p, Size)) using (var b = new SolidBrush(Color)) g.DrawString(Text, f, b, Rect); }
    }

    public class ButtonItem : PanelItem
    {
        public string Text; public Action OnClick; public bool Accent, Half;
        /// <summary>Red (emergency send/confirm, v0.9.32).</summary>
        public bool Danger;
        public override float Measure(Graphics g, SidePanel p, float width) => p.S(40);
        public override void Draw(Graphics g, SidePanel p)
        {
            using (var path = SidePanel.RoundRect(Rect, p.S(4)))
            using (var b = new SolidBrush(Danger ? Color.FromArgb(150, 25, 25) : Accent ? SidePanel.AccentBg : SidePanel.TileBg))
            using (var pen = new Pen(Danger ? Color.FromArgb(255, 90, 90) : Accent ? SidePanel.Accent : SidePanel.Border, p.S(Danger ? 2 : 1)))
            { g.FillPath(b, path); g.DrawPath(pen, path); }
            using (var f = F(p, 13.5f))
            using (var fmt = new StringFormat { LineAlignment = StringAlignment.Center, Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap })
                g.DrawString(Text, f, Brushes.White, new RectangleF(Rect.X + p.S(10), Rect.Y, Rect.Width - p.S(14), Rect.Height), fmt);
        }
        public override Action Click(Point pt, SidePanel p) => OnClick;
    }

    /// <summary>A key on a KeyGridItem: a main label, an optional small line under it, and its state.</summary>
    public class GridKey
    {
        public string Text = "", Sub;
        public bool On, Dim;
        public Action OnClick;
        public RectangleF Rect;
    }

    /// <summary>Keys in a grid (Radios > Harris keypad, radio tabs and soft keys). Blank keys leave a gap.</summary>
    public class KeyGridItem : PanelItem
    {
        public readonly List<GridKey> Keys = new List<GridKey>();
        public int Columns = 3;
        public float KeyHeight = 40;
        public GridKey Key(string text, Action onClick, string sub = null, bool on = false)
        { var k = new GridKey { Text = text, OnClick = onClick, Sub = sub, On = on }; Keys.Add(k); return k; }
        int Rows => (Keys.Count + Columns - 1) / Columns;
        public override float Measure(Graphics g, SidePanel p, float width) => Rows * p.S(KeyHeight) + Math.Max(0, Rows - 1) * p.S(5);
        public override void Draw(Graphics g, SidePanel p)
        {
            float gap = p.S(5), kw = (Rect.Width - (Columns - 1) * gap) / Columns, kh = p.S(KeyHeight);
            using (var f = F(p, Keys.Any(k => k.Sub != null) ? 12.5f : 14f))
            using (var fs = F(p, 10.5f))
            using (var fmt = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center, Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap })
                for (int i = 0; i < Keys.Count; i++)
                {
                    var k = Keys[i];
                    k.Rect = new RectangleF(Rect.X + (i % Columns) * (kw + gap), Rect.Y + (i / Columns) * (kh + gap), kw, kh);
                    if (k.Text.Length == 0 && k.OnClick == null) continue;
                    using (var path = SidePanel.RoundRect(k.Rect, p.S(4)))
                    using (var b = new SolidBrush(k.On ? SidePanel.AccentBg : SidePanel.TileBg))
                    using (var pen = new Pen(k.On ? SidePanel.Accent : SidePanel.Border, k.On ? p.S(2) : p.S(1)))
                    { g.FillPath(b, path); g.DrawPath(pen, path); }
                    var tb = k.Dim ? Brushes.Gray : Brushes.White;
                    if (k.Sub == null) g.DrawString(k.Text, f, tb, k.Rect, fmt);
                    else
                    {
                        g.DrawString(k.Text, f, tb, new RectangleF(k.Rect.X + p.S(2), k.Rect.Y + p.S(2), k.Rect.Width - p.S(4), k.Rect.Height * 0.55f), fmt);
                        using (var sb = new SolidBrush(k.On ? SidePanel.Accent : Color.Silver))
                            g.DrawString(k.Sub, fs, sb, new RectangleF(k.Rect.X + p.S(2), k.Rect.Y + k.Rect.Height * 0.5f, k.Rect.Width - p.S(4), k.Rect.Height * 0.45f), fmt);
                    }
                }
        }
        public override Action Click(Point pt, SidePanel p) => Keys.FirstOrDefault(k => k.Rect.Contains(pt) && k.OnClick != null)?.OnClick;
    }

    /// <summary>The radio display of Radios > Harris: dark screen, monospaced lines, a TX flag. TABTAK's own look.</summary>
    public class KduDisplayItem : PanelItem
    {
        public string[] Lines = new string[0];
        public bool Transmitting;
        public override float Measure(Graphics g, SidePanel p, float width) => p.S(18) * Math.Max(4, Lines.Length) + p.S(16);
        public override void Draw(Graphics g, SidePanel p)
        {
            using (var path = SidePanel.RoundRect(Rect, p.S(5)))
            using (var b = new SolidBrush(Color.FromArgb(14, 30, 22)))
            using (var pen = new Pen(Color.FromArgb(70, 120, 90), p.S(1.5f)))
            { g.FillPath(b, path); g.DrawPath(pen, path); }
            using (var f = new Font(FontFamily.GenericMonospace, p.S(13.5f), FontStyle.Bold, GraphicsUnit.Pixel))
            using (var tb = new SolidBrush(Color.FromArgb(150, 240, 170)))
                for (int i = 0; i < Lines.Length; i++)
                    g.DrawString(Lines[i], f, tb, Rect.X + p.S(10), Rect.Y + p.S(8) + i * p.S(18));
            if (Transmitting)
            {
                var r = new RectangleF(Rect.Right - p.S(46), Rect.Y + p.S(8), p.S(36), p.S(18));
                using (var path = SidePanel.RoundRect(r, p.S(3))) using (var b = new SolidBrush(Color.FromArgb(200, 40, 40))) g.FillPath(b, path);
                using (var f = F(p, 12)) using (var fmt = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
                    g.DrawString("TX", f, Brushes.White, r, fmt);
            }
        }
    }

    public class Tile
    {
        public string Name, Glyph; public bool On, Outlined; public Action OnClick;
        /// <summary>A picture drawn instead of the glyph (a plugin's own tile icon), or null.</summary>
        public Bitmap Image;
        public RectangleF Rect;
    }

    /// <summary>The tool grid: three tiles per row, each an icon over a name.</summary>
    public class TilesItem : PanelItem
    {
        public readonly List<Tile> Tiles = new List<Tile>();
        public override float Measure(Graphics g, SidePanel p, float width)
        {
            int rows = (Tiles.Count + 2) / 3;
            return rows * p.S(92) + Math.Max(0, rows - 1) * p.S(6);
        }
        public override void Draw(Graphics g, SidePanel p)
        {
            float gap = p.S(6), tw = (Rect.Width - 2 * gap) / 3, th = p.S(92);
            using (var f = F(p, 12.5f))
            using (var fmt = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Far })
                for (int i = 0; i < Tiles.Count; i++)
                {
                    var t = Tiles[i];
                    t.Rect = new RectangleF(Rect.X + (i % 3) * (tw + gap), Rect.Y + (i / 3) * (th + gap), tw, th);
                    using (var path = SidePanel.RoundRect(t.Rect, p.S(4)))
                    using (var b = new SolidBrush(t.On ? Color.FromArgb(30, 70, 40) : SidePanel.TileBg))
                    using (var pen = new Pen(t.Outlined ? SidePanel.Accent : Color.FromArgb(55, 60, 68), t.Outlined ? p.S(3) : p.S(1)))
                    { g.FillPath(b, path); g.DrawPath(pen, path); }
                    int isz = (int)p.S(44);
                    g.DrawImage(t.Image ?? p.Icon(t.Glyph, isz, SidePanel.Accent), t.Rect.X + (t.Rect.Width - isz) / 2, t.Rect.Y + p.S(8), isz, isz);
                    g.DrawString(t.Name, f, Brushes.White, new RectangleF(t.Rect.X + p.S(2), t.Rect.Y, t.Rect.Width - p.S(4), t.Rect.Height - p.S(6)), fmt);
                }
        }
        public override Action Click(Point pt, SidePanel p) => Tiles.FirstOrDefault(t => t.Rect.Contains(pt))?.OnClick;
    }

    public class TableRow { public string[] Cells; public Color Color; public Action OnClick; public RectangleF Rect; }

    /// <summary>A list with a header row, like the contacts list. Tapping a row runs its action.</summary>
    public class TableItem : PanelItem
    {
        public string[] Columns; public float[] Weights;
        public readonly List<TableRow> Rows = new List<TableRow>();
        public string Empty = "Nothing yet.";
        float RowH(SidePanel p) => p.S(28);
        public override float Measure(Graphics g, SidePanel p, float width) => RowH(p) * (1 + Math.Max(1, Rows.Count));
        public override void Draw(Graphics g, SidePanel p)
        {
            float rh = RowH(p), total = Weights.Sum();
            using (var hf = F(p, 12.5f, FontStyle.Bold)) using (var f = F(p, 12.5f))
            using (var fmt = new StringFormat { LineAlignment = StringAlignment.Center, Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap })
            using (var line = new Pen(Color.FromArgb(45, 48, 54), p.S(1)))
            {
                void RowText(string[] cells, float y, Font font, Brush brush)
                {
                    float x = Rect.X;
                    for (int c = 0; c < Columns.Length; c++)
                    {
                        float cw = Rect.Width * Weights[c] / total;
                        g.DrawString(c < cells.Length ? cells[c] : "", font, brush, new RectangleF(x + p.S(3), y, cw - p.S(6), rh), fmt);
                        x += cw;
                    }
                }
                using (var hb = new SolidBrush(Color.FromArgb(36, 40, 46))) g.FillRectangle(hb, Rect.X, Rect.Y, Rect.Width, rh);
                RowText(Columns, Rect.Y, hf, Brushes.Gainsboro);
                float y = Rect.Y + rh;
                if (Rows.Count == 0) using (var eb = new SolidBrush(Color.Silver)) g.DrawString(Empty, f, eb, new RectangleF(Rect.X + p.S(3), y, Rect.Width, rh), fmt);
                foreach (var r in Rows)
                {
                    r.Rect = new RectangleF(Rect.X, y, Rect.Width, rh);
                    using (var b = new SolidBrush(r.Color)) RowText(r.Cells, y, f, b);
                    g.DrawLine(line, Rect.X, y + rh, Rect.Right, y + rh);
                    y += rh;
                }
            }
        }
        /// <summary>Hit-tests by position, not by the rows' last drawn rectangles: the contacts list is
        /// refilled on a timer, so a tap can arrive before the new rows have been drawn.</summary>
        public override Action Click(Point pt, SidePanel p)
        {
            int i = (int)Math.Floor((pt.Y - Rect.Y) / RowH(p)) - 1;
            return i >= 0 && i < Rows.Count ? Rows[i].OnClick : null;
        }
    }

    /// <summary>A small text box drawn by hand. Tap it, then type; digits only when Numeric.</summary>
    public class FieldItem : PanelItem
    {
        public string Value = ""; public bool Numeric, FreeText, Password; public float WidthFraction = 1f;
        /// <summary>Most characters typed (0 = 240 for free text, 60 otherwise).</summary>
        public int MaxLength;
        public Action OnEnter, Changed;
        public override float Measure(Graphics g, SidePanel p, float width) => p.S(36);
        public override void Draw(Graphics g, SidePanel p)
        {
            var r = new RectangleF(Rect.X, Rect.Y, Rect.Width * WidthFraction, Rect.Height);
            bool focused = p.Focused == this;
            using (var path = SidePanel.RoundRect(r, p.S(3)))
            using (var b = new SolidBrush(Color.FromArgb(14, 16, 18)))
            using (var pen = new Pen(focused ? SidePanel.Accent : SidePanel.Border, focused ? p.S(2) : p.S(1)))
            { g.FillPath(b, path); g.DrawPath(pen, path); }
            using (var f = F(p, 14))
            using (var fmt = new StringFormat { LineAlignment = StringAlignment.Center, FormatFlags = StringFormatFlags.NoWrap })
            {
                string shown = (Password ? new string('•', Value.Length) : Value) + (focused ? "|" : "");
                float avail = r.Width - p.S(16);
                while (shown.Length > 1 && g.MeasureString(shown, f).Width > avail) shown = shown.Substring(1);
                g.DrawString(shown, f, Brushes.White, new RectangleF(r.X + p.S(8), r.Y, r.Width - p.S(10), r.Height), fmt);
            }
        }
    }

    public class CheckItem : PanelItem
    {
        public string Text; public bool Value;
        public override float Measure(Graphics g, SidePanel p, float width)
        { using (var f = F(p, 13)) return Math.Max(p.S(30), g.MeasureString(Text, f, (int)(width - p.S(34))).Height + p.S(6)); }
        public override void Draw(Graphics g, SidePanel p)
        {
            float bs = p.S(20);
            var box = new RectangleF(Rect.X, Rect.Y + (Rect.Height - bs) / 2, bs, bs);
            using (var b = new SolidBrush(Value ? SidePanel.AccentBg : Color.FromArgb(14, 16, 18))) g.FillRectangle(b, box);
            using (var pen = new Pen(Value ? SidePanel.Accent : SidePanel.Border, p.S(1.5f))) g.DrawRectangle(pen, box.X, box.Y, box.Width, box.Height);
            if (Value)
                using (var pen = new Pen(Color.White, p.S(2.4f)) { StartCap = LineCap.Round, EndCap = LineCap.Round })
                    g.DrawLines(pen, new[] { new PointF(box.X + bs * 0.22f, box.Y + bs * 0.52f), new PointF(box.X + bs * 0.42f, box.Y + bs * 0.74f), new PointF(box.X + bs * 0.8f, box.Y + bs * 0.28f) });
            using (var f = F(p, 13)) using (var tb = new SolidBrush(Color.Gainsboro))
            using (var fmt = new StringFormat { LineAlignment = StringAlignment.Center })
                g.DrawString(Text, f, tb, new RectangleF(Rect.X + bs + p.S(10), Rect.Y, Rect.Width - bs - p.S(10), Rect.Height), fmt);
        }
        public override Action Click(Point pt, SidePanel p) => () => Value = !Value;
    }
}
