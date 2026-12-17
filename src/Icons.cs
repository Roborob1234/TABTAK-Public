using System;
using System.Drawing;
using System.Drawing.Drawing2D;

namespace ArmaTakMap
{
    /// <summary>Simple line-art tool icons, drawn with GDI+ so they scale and need no image files.</summary>
    public static class Icons
    {
        public static readonly Color Green = Color.FromArgb(40, 200, 70);
        public static readonly Color GreenDark = Color.FromArgb(10, 90, 25);

        /// <summary>Draws a glyph in box r: a dark halo first, then the coloured line art.</summary>
        public static void Draw(Graphics g, string glyph, RectangleF r, Color color, float stroke, bool halo = true)
        {
            var state = g.Save();
            g.SmoothingMode = SmoothingMode.AntiAlias;
            if (halo)
                using (var hp = new Pen(Color.FromArgb(170, 0, 0, 0), stroke * 2.6f) { LineJoin = LineJoin.Round, StartCap = LineCap.Round, EndCap = LineCap.Round })
                    Paint(g, glyph, r, hp, null);
            using (var p = new Pen(color, stroke) { LineJoin = LineJoin.Round, StartCap = LineCap.Round, EndCap = LineCap.Round })
            using (var b = new SolidBrush(color))
                Paint(g, glyph, r, p, b);
            g.Restore(state);
        }

        public static Bitmap Render(string glyph, int size, Color color)
        {
            var bmp = new Bitmap(size, size);
            using (var g = Graphics.FromImage(bmp))
                Draw(g, glyph, new RectangleF(size * 0.1f, size * 0.1f, size * 0.8f, size * 0.8f), color, Math.Max(1.5f, size / 14f), halo: false);
            return bmp;
        }

        static PointF P(RectangleF r, float x, float y) => new PointF(r.X + r.Width * x, r.Y + r.Height * y);

        static void Paint(Graphics g, string glyph, RectangleF r, Pen p, Brush fill)
        {
            switch (glyph)
            {
                case "chat": // speech bubble with lines
                    g.DrawPolygon(p, new[] { P(r, 0.08f, 0.15f), P(r, 0.92f, 0.15f), P(r, 0.92f, 0.68f), P(r, 0.45f, 0.68f), P(r, 0.22f, 0.9f), P(r, 0.26f, 0.68f), P(r, 0.08f, 0.68f) });
                    g.DrawLine(p, P(r, 0.24f, 0.34f), P(r, 0.76f, 0.34f));
                    g.DrawLine(p, P(r, 0.24f, 0.5f), P(r, 0.6f, 0.5f));
                    break;
                case "marker": // map pin with a plus
                    using (var path = new GraphicsPath())
                    {
                        path.AddArc(r.X + r.Width * 0.2f, r.Y + r.Height * 0.05f, r.Width * 0.6f, r.Height * 0.6f, 150, 240);
                        path.AddLine(P(r, 0.76f, 0.5f), P(r, 0.5f, 0.95f));
                        path.CloseFigure();
                        g.DrawPath(p, path);
                    }
                    g.DrawLine(p, P(r, 0.5f, 0.2f), P(r, 0.5f, 0.5f));
                    g.DrawLine(p, P(r, 0.35f, 0.35f), P(r, 0.65f, 0.35f));
                    break;
                case "menu":
                    for (int i = 0; i < 3; i++) g.DrawLine(p, P(r, 0.12f, 0.25f + i * 0.25f), P(r, 0.88f, 0.25f + i * 0.25f));
                    break;
                case "layers": // stacked map sheets
                    for (int i = 2; i >= 0; i--)
                    {
                        float o = i * 0.17f;
                        g.DrawPolygon(p, new[] { P(r, 0.5f, 0.12f + o), P(r, 0.92f, 0.32f + o), P(r, 0.5f, 0.52f + o), P(r, 0.08f, 0.32f + o) });
                    }
                    break;
                case "contacts": // two people
                    g.DrawEllipse(p, RectangleF.FromLTRB(r.X + r.Width * 0.18f, r.Y + r.Height * 0.12f, r.X + r.Width * 0.46f, r.Y + r.Height * 0.40f));
                    g.DrawArc(p, RectangleF.FromLTRB(r.X + r.Width * 0.04f, r.Y + r.Height * 0.48f, r.X + r.Width * 0.60f, r.Y + r.Height * 1.10f), 180, 180);
                    g.DrawEllipse(p, RectangleF.FromLTRB(r.X + r.Width * 0.58f, r.Y + r.Height * 0.20f, r.X + r.Width * 0.82f, r.Y + r.Height * 0.44f));
                    g.DrawArc(p, RectangleF.FromLTRB(r.X + r.Width * 0.52f, r.Y + r.Height * 0.52f, r.X + r.Width * 0.96f, r.Y + r.Height * 1.02f), 200, 140);
                    break;
                case "rangebearing": // ownship dot, line to a crosshair, angle arc
                    g.FillEllipse(p.Brush, RectangleF.FromLTRB(r.X + r.Width * 0.06f, r.Y + r.Height * 0.76f, r.X + r.Width * 0.24f, r.Y + r.Height * 0.94f));
                    g.DrawLine(p, P(r, 0.15f, 0.85f), P(r, 0.8f, 0.2f));
                    g.DrawEllipse(p, RectangleF.FromLTRB(r.X + r.Width * 0.66f, r.Y + r.Height * 0.06f, r.X + r.Width * 0.94f, r.Y + r.Height * 0.34f));
                    g.DrawLine(p, P(r, 0.15f, 0.85f), P(r, 0.15f, 0.3f));
                    g.DrawArc(p, RectangleF.FromLTRB(r.X - r.Width * 0.2f, r.Y + r.Height * 0.5f, r.X + r.Width * 0.5f, r.Y + r.Height * 1.2f), 270, 45);
                    break;
                case "shapes": // a square overlapped by a circle, with a pen line
                    g.DrawRectangle(p, r.X + r.Width * 0.1f, r.Y + r.Height * 0.38f, r.Width * 0.46f, r.Height * 0.46f);
                    g.DrawEllipse(p, RectangleF.FromLTRB(r.X + r.Width * 0.36f, r.Y + r.Height * 0.1f, r.X + r.Width * 0.9f, r.Y + r.Height * 0.64f));
                    break;
                case "medevac": // a cross (MEDEVAC / CASEVAC request)
                    g.DrawPolygon(p, new[] { P(r, 0.38f, 0.1f), P(r, 0.62f, 0.1f), P(r, 0.62f, 0.38f), P(r, 0.9f, 0.38f), P(r, 0.9f, 0.62f), P(r, 0.62f, 0.62f),
                        P(r, 0.62f, 0.9f), P(r, 0.38f, 0.9f), P(r, 0.38f, 0.62f), P(r, 0.1f, 0.62f), P(r, 0.1f, 0.38f), P(r, 0.38f, 0.38f) });
                    break;
                case "nineline": // a briefing card with three lines, and a target reticle on it
                    g.DrawRectangle(p, r.X + r.Width * 0.1f, r.Y + r.Height * 0.08f, r.Width * 0.62f, r.Height * 0.84f);
                    for (int i = 0; i < 3; i++) g.DrawLine(p, P(r, 0.22f, 0.24f + i * 0.14f), P(r, 0.6f, 0.24f + i * 0.14f));
                    g.DrawEllipse(p, RectangleF.FromLTRB(r.X + r.Width * 0.5f, r.Y + r.Height * 0.52f, r.X + r.Width * 0.9f, r.Y + r.Height * 0.92f));
                    g.DrawLine(p, P(r, 0.7f, 0.46f), P(r, 0.7f, 0.98f));
                    g.DrawLine(p, P(r, 0.44f, 0.72f), P(r, 0.96f, 0.72f));
                    break;
                case "radios": // handheld radio: body, antenna, display and keypad dots
                    g.DrawRectangle(p, r.X + r.Width * 0.28f, r.Y + r.Height * 0.3f, r.Width * 0.44f, r.Height * 0.62f);
                    g.DrawLine(p, P(r, 0.38f, 0.3f), P(r, 0.38f, 0.06f));
                    g.DrawRectangle(p, r.X + r.Width * 0.36f, r.Y + r.Height * 0.38f, r.Width * 0.28f, r.Height * 0.16f);
                    for (int i = 0; i < 3; i++) for (int j = 0; j < 2; j++)
                        g.DrawLine(p, P(r, 0.4f + j * 0.2f, 0.64f + i * 0.1f), P(r, 0.41f + j * 0.2f, 0.64f + i * 0.1f));
                    break;
                case "filter": // a funnel (layer filter)
                    g.DrawPolygon(p, new[] { P(r, 0.08f, 0.14f), P(r, 0.92f, 0.14f), P(r, 0.58f, 0.52f), P(r, 0.58f, 0.86f), P(r, 0.42f, 0.76f), P(r, 0.42f, 0.52f) });
                    break;
                case "labels": // tag
                    g.DrawPolygon(p, new[] { P(r, 0.1f, 0.3f), P(r, 0.62f, 0.3f), P(r, 0.9f, 0.5f), P(r, 0.62f, 0.7f), P(r, 0.1f, 0.7f) });
                    g.DrawEllipse(p, RectangleF.FromLTRB(r.X + r.Width * 0.62f, r.Y + r.Height * 0.45f, r.X + r.Width * 0.72f, r.Y + r.Height * 0.55f));
                    break;
                case "trails": // dotted path to an arrow
                    using (var dp = (Pen)p.Clone()) { dp.DashStyle = DashStyle.Dot; g.DrawBezier(dp, P(r, 0.1f, 0.85f), P(r, 0.4f, 0.9f), P(r, 0.3f, 0.35f), P(r, 0.7f, 0.3f)); }
                    g.DrawPolygon(p, new[] { P(r, 0.66f, 0.12f), P(r, 0.92f, 0.28f), P(r, 0.66f, 0.46f) });
                    break;
                case "elevation": // mountains
                    g.DrawLines(p, new[] { P(r, 0.05f, 0.85f), P(r, 0.38f, 0.2f), P(r, 0.58f, 0.6f), P(r, 0.72f, 0.4f), P(r, 0.95f, 0.85f) });
                    g.DrawLine(p, P(r, 0.05f, 0.85f), P(r, 0.95f, 0.85f));
                    g.DrawLines(p, new[] { P(r, 0.28f, 0.4f), P(r, 0.38f, 0.48f), P(r, 0.46f, 0.38f) });
                    break;
                case "fit": // four corners
                    foreach (var (cx, cy, sx, sy) in new[] { (0.1f, 0.1f, 1, 1), (0.9f, 0.1f, -1, 1), (0.1f, 0.9f, 1, -1), (0.9f, 0.9f, -1, -1) })
                        g.DrawLines(p, new[] { P(r, cx, cy + sy * 0.28f), P(r, cx, cy), P(r, cx + sx * 0.28f, cy) });
                    g.DrawRectangle(p, r.X + r.Width * 0.38f, r.Y + r.Height * 0.38f, r.Width * 0.24f, r.Height * 0.24f);
                    break;
                case "takserver": // server rack: two units with lights, and a link line
                    g.DrawRectangle(p, r.X + r.Width * 0.14f, r.Y + r.Height * 0.12f, r.Width * 0.72f, r.Height * 0.28f);
                    g.DrawRectangle(p, r.X + r.Width * 0.14f, r.Y + r.Height * 0.48f, r.Width * 0.72f, r.Height * 0.28f);
                    g.DrawLine(p, P(r, 0.26f, 0.26f), P(r, 0.3f, 0.26f));
                    g.DrawLine(p, P(r, 0.26f, 0.62f), P(r, 0.3f, 0.62f));
                    g.DrawLine(p, P(r, 0.5f, 0.76f), P(r, 0.5f, 0.92f));
                    g.DrawLine(p, P(r, 0.22f, 0.92f), P(r, 0.78f, 0.92f));
                    break;
                case "network": // antenna with waves
                    g.DrawLine(p, P(r, 0.5f, 0.45f), P(r, 0.5f, 0.92f));
                    g.DrawLine(p, P(r, 0.32f, 0.92f), P(r, 0.68f, 0.92f));
                    g.DrawArc(p, RectangleF.FromLTRB(r.X + r.Width * 0.3f, r.Y + r.Height * 0.2f, r.X + r.Width * 0.7f, r.Y + r.Height * 0.6f), 200, 140);
                    g.DrawArc(p, RectangleF.FromLTRB(r.X + r.Width * 0.12f, r.Y + r.Height * 0.04f, r.X + r.Width * 0.88f, r.Y + r.Height * 0.8f), 205, 130);
                    break;
                case "settings": // gear
                    {
                        var c = P(r, 0.5f, 0.5f); float ro = r.Width * 0.42f, ri = r.Width * 0.3f;
                        var pts = new PointF[32];
                        for (int i = 0; i < 32; i++)
                        {
                            double a = i * Math.PI * 2 / 32; float rad = (i / 2) % 2 == 0 ? ro : ri;
                            pts[i] = new PointF(c.X + (float)Math.Cos(a) * rad, c.Y + (float)Math.Sin(a) * rad);
                        }
                        g.DrawPolygon(p, pts);
                        g.DrawEllipse(p, c.X - r.Width * 0.12f, c.Y - r.Width * 0.12f, r.Width * 0.24f, r.Width * 0.24f);
                    }
                    break;
                case "tablet":
                    g.DrawRectangle(p, r.X + r.Width * 0.18f, r.Y + r.Height * 0.08f, r.Width * 0.64f, r.Height * 0.84f);
                    g.DrawLine(p, P(r, 0.42f, 0.82f), P(r, 0.58f, 0.82f));
                    g.DrawLine(p, P(r, 0.3f, 0.3f), P(r, 0.7f, 0.3f));
                    g.DrawLine(p, P(r, 0.3f, 0.45f), P(r, 0.6f, 0.45f));
                    break;
                case "bug": // a beetle: body with a centre line, head, three legs a side and antennae
                    g.DrawEllipse(p, r.X + r.Width * 0.3f, r.Y + r.Height * 0.3f, r.Width * 0.4f, r.Height * 0.58f);
                    g.DrawLine(p, P(r, 0.5f, 0.42f), P(r, 0.5f, 0.86f));
                    g.DrawArc(p, r.X + r.Width * 0.38f, r.Y + r.Height * 0.16f, r.Width * 0.24f, r.Height * 0.2f, 180, 180);
                    g.DrawLine(p, P(r, 0.44f, 0.18f), P(r, 0.34f, 0.06f)); g.DrawLine(p, P(r, 0.56f, 0.18f), P(r, 0.66f, 0.06f));
                    for (int i = 0; i < 3; i++)
                    {
                        float y = 0.45f + i * 0.17f, dy = (i - 1) * 0.08f;
                        g.DrawLine(p, P(r, 0.31f, y), P(r, 0.12f, y + dy)); g.DrawLine(p, P(r, 0.69f, y), P(r, 0.88f, y + dy));
                    }
                    break;
                case "emergency": // a warning triangle with "!" (emergency / TIC alert)
                    g.DrawPolygon(p, new[] { P(r, 0.5f, 0.1f), P(r, 0.92f, 0.86f), P(r, 0.08f, 0.86f) });
                    g.DrawLine(p, P(r, 0.5f, 0.36f), P(r, 0.5f, 0.6f));
                    g.DrawLine(p, P(r, 0.5f, 0.72f), P(r, 0.5f, 0.74f));
                    break;
                case "puzzle": // a jigsaw piece: square body with a knob on top and on the right (plugins)
                    g.DrawLines(p, new[] { P(r, 0.15f, 0.3f), P(r, 0.4f, 0.3f) });
                    g.DrawArc(p, r.X + r.Width * 0.4f, r.Y + r.Height * 0.14f, r.Width * 0.2f, r.Height * 0.2f, 160, 220);
                    g.DrawLines(p, new[] { P(r, 0.6f, 0.3f), P(r, 0.85f, 0.3f), P(r, 0.85f, 0.45f) });
                    g.DrawArc(p, r.X + r.Width * 0.82f, r.Y + r.Height * 0.45f, r.Width * 0.16f, r.Height * 0.2f, 250, 220);
                    g.DrawLines(p, new[] { P(r, 0.85f, 0.65f), P(r, 0.85f, 0.88f), P(r, 0.15f, 0.88f), P(r, 0.15f, 0.3f) });
                    break;
                case "clear": // bin
                    g.DrawLine(p, P(r, 0.15f, 0.25f), P(r, 0.85f, 0.25f));
                    g.DrawLines(p, new[] { P(r, 0.4f, 0.25f), P(r, 0.4f, 0.12f), P(r, 0.6f, 0.12f), P(r, 0.6f, 0.25f) });
                    g.DrawPolygon(p, new[] { P(r, 0.25f, 0.25f), P(r, 0.75f, 0.25f), P(r, 0.7f, 0.9f), P(r, 0.3f, 0.9f) });
                    g.DrawLine(p, P(r, 0.43f, 0.4f), P(r, 0.43f, 0.75f));
                    g.DrawLine(p, P(r, 0.57f, 0.4f), P(r, 0.57f, 0.75f));
                    break;
                case "grid": // map grid
                    g.DrawRectangle(p, r.X + r.Width * 0.1f, r.Y + r.Height * 0.1f, r.Width * 0.8f, r.Height * 0.8f);
                    g.DrawLine(p, P(r, 0.37f, 0.1f), P(r, 0.37f, 0.9f)); g.DrawLine(p, P(r, 0.63f, 0.1f), P(r, 0.63f, 0.9f));
                    g.DrawLine(p, P(r, 0.1f, 0.37f), P(r, 0.9f, 0.37f)); g.DrawLine(p, P(r, 0.1f, 0.63f), P(r, 0.9f, 0.63f));
                    break;
                case "goto": // v0.9.33 Go to: a magnifier over a grid corner
                    g.DrawLine(p, P(r, 0.08f, 0.3f), P(r, 0.92f, 0.3f)); g.DrawLine(p, P(r, 0.3f, 0.08f), P(r, 0.3f, 0.92f));
                    g.DrawEllipse(p, r.X + r.Width * 0.4f, r.Y + r.Height * 0.4f, r.Width * 0.38f, r.Height * 0.38f);
                    g.DrawLine(p, P(r, 0.73f, 0.73f), P(r, 0.94f, 0.94f));
                    break;
                case "pan": // four arrows
                    g.DrawLine(p, P(r, 0.5f, 0.1f), P(r, 0.5f, 0.9f)); g.DrawLine(p, P(r, 0.1f, 0.5f), P(r, 0.9f, 0.5f));
                    foreach (var (a, b, c) in new[] { ((0.38f, 0.22f), (0.5f, 0.1f), (0.62f, 0.22f)), ((0.38f, 0.78f), (0.5f, 0.9f), (0.62f, 0.78f)), ((0.22f, 0.38f), (0.1f, 0.5f), (0.22f, 0.62f)), ((0.78f, 0.38f), (0.9f, 0.5f), (0.78f, 0.62f)) })
                        g.DrawLines(p, new[] { P(r, a.Item1, a.Item2), P(r, b.Item1, b.Item2), P(r, c.Item1, c.Item2) });
                    break;
                case "import": // package with an arrow in
                    g.DrawPolygon(p, new[] { P(r, 0.1f, 0.5f), P(r, 0.3f, 0.5f), P(r, 0.38f, 0.64f), P(r, 0.62f, 0.64f), P(r, 0.7f, 0.5f), P(r, 0.9f, 0.5f), P(r, 0.9f, 0.9f), P(r, 0.1f, 0.9f) });
                    g.DrawLine(p, P(r, 0.5f, 0.08f), P(r, 0.5f, 0.5f));
                    g.DrawLines(p, new[] { P(r, 0.34f, 0.34f), P(r, 0.5f, 0.5f), P(r, 0.66f, 0.34f) });
                    break;
                case "locate": // crosshair
                    g.DrawEllipse(p, r.X + r.Width * 0.2f, r.Y + r.Height * 0.2f, r.Width * 0.6f, r.Height * 0.6f);
                    g.DrawLine(p, P(r, 0.5f, 0.02f), P(r, 0.5f, 0.3f)); g.DrawLine(p, P(r, 0.5f, 0.7f), P(r, 0.5f, 0.98f));
                    g.DrawLine(p, P(r, 0.02f, 0.5f), P(r, 0.3f, 0.5f)); g.DrawLine(p, P(r, 0.7f, 0.5f), P(r, 0.98f, 0.5f));
                    break;
                case "north":
                    using (var red = new SolidBrush(Color.FromArgb(230, 40, 40)))
                        if (fill != null) g.FillPolygon(red, new[] { P(r, 0.5f, 0.1f), P(r, 0.75f, 0.8f), P(r, 0.5f, 0.62f), P(r, 0.25f, 0.8f) });
                        else g.DrawPolygon(p, new[] { P(r, 0.5f, 0.1f), P(r, 0.75f, 0.8f), P(r, 0.5f, 0.62f), P(r, 0.25f, 0.8f) });
                    break;
                case "plus":
                    g.DrawLine(p, P(r, 0.5f, 0.2f), P(r, 0.5f, 0.8f)); g.DrawLine(p, P(r, 0.2f, 0.5f), P(r, 0.8f, 0.5f));
                    break;
                case "minus":
                    g.DrawLine(p, P(r, 0.2f, 0.5f), P(r, 0.8f, 0.5f));
                    break;
                case "back":
                    g.DrawLines(p, new[] { P(r, 0.65f, 0.15f), P(r, 0.3f, 0.5f), P(r, 0.65f, 0.85f) });
                    break;
                default:
                    g.DrawEllipse(p, r);
                    break;
            }
        }
    }

    /// <summary>One tool: on the top bar if pinned, always in the side menu.</summary>
    public class ToolDef
    {
        public string Id, Name, Glyph;
        public Func<bool> IsActive;     // for toggles; null when not a toggle
        public Func<int> Badge;         // a red count on the icon (unread chat), or null
        public Action Run;
    }
}
