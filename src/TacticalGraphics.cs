using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;

namespace ArmaTakMap
{
    /// <summary>
    /// MIL-STD-2525C multi-point tactical graphics (drawings carrying &lt;__milsym id="G..."&gt;) drawn from their
    /// control points, the way ATAK and ArmaTAK send them:
    ///   axes of advance / counterattack: centre line tip first, arrowhead width point inside __milsym;
    ///   directions of attack: tip first; block: bar end, bar end, stem end; delay: tip, end of line, arc point;
    ///   retain: centre, radius point; screen / guard / cover: vertex, tip, tip.
    /// Areas, phase lines and boundaries keep their outline and get their 2525C label (NAI 1, PL GOLD ...).
    /// Single-point graphics (decision points ...) are markers and use the pre-rendered symbols instead.
    /// </summary>
    public static class TacticalGraphics
    {
        public enum Kind { None, Axis, Arrow, Block, Delay, Retain, Screen, Area, PhaseLine, Boundary, Line }

        public static bool IsGraphic(CotEvent e) => e.Sidc != null && e.Sidc.Length >= 10 && e.Sidc[0] == 'G';

        static string Fn(string sidc) => sidc.Substring(4, 6).Replace('*', '-');

        public static Kind KindOf(string sidc)
        {
            if (sidc == null || sidc.Length < 10 || sidc[0] != 'G') return Kind.None;
            char c = sidc[2];
            string f = Fn(sidc);
            if ((c == 'G' && f.StartsWith("OLA")) || (c == 'T' && f.StartsWith("K"))) return Kind.Axis;
            if (c == 'G' && f.StartsWith("OLK")) return Kind.Arrow;
            if ((c == 'T' && f.StartsWith("B")) || (c == 'M' && f.StartsWith("OEB"))) return Kind.Block;
            if (c == 'T' && f.StartsWith("L")) return Kind.Delay;
            if (c == 'T' && f.StartsWith("Q")) return Kind.Retain;
            if (c == 'T' && (f.StartsWith("US") || f.StartsWith("UG") || f.StartsWith("UC"))) return Kind.Screen;
            if (c == 'G' && f.StartsWith("GLP")) return Kind.PhaseLine;
            if (c == 'G' && f.StartsWith("GLB")) return Kind.Boundary;
            if ((c == 'G' && (f.StartsWith("GA") || f.StartsWith("OA") || f.StartsWith("DA") || f.StartsWith("SA")))
                || (c == 'M' && (f.StartsWith("OG") || f.StartsWith("OFA")))
                || (c == 'F' && f.StartsWith("A")) || (c == 'S' && f.StartsWith("A"))) return Kind.Area;
            return Kind.Line;
        }

        /// <summary>The graphic's map label: its 2525C abbreviation and unique designation (T), e.g. "NAI 1", "PL GOLD".</summary>
        public static string Label(CotEvent e)
        {
            string t = e.Mod("T");
            string Join(string a) => (a + " " + t).Trim();
            if (!IsGraphic(e)) return e.Callsign;
            string f = Fn(e.Sidc);
            char c = e.Sidc[2];
            switch (KindOf(e.Sidc))
            {
                case Kind.PhaseLine: return Join("PL");
                case Kind.Boundary: return string.IsNullOrEmpty(e.Mod("T1")) ? t : t + " / " + e.Mod("T1");
                case Kind.Block: return "B";
                case Kind.Delay: return "D";
                case Kind.Retain: return "R";
                case Kind.Screen: return f.StartsWith("UG") ? "G" : f.StartsWith("UC") ? "C" : "S";
                case Kind.Area:
                    if (c == 'G' && f.StartsWith("SAN")) return Join("NAI");
                    if (c == 'G' && f.StartsWith("SAT")) return Join("TAI");
                    if (c == 'G' && f.StartsWith("DAE")) return Join("EA");
                    if (c == 'G' && f.StartsWith("OAO")) return Join("OBJ");
                    if (c == 'G' && f.StartsWith("GAA")) return Join("AA");
                    break;
            }
            if (!string.IsNullOrEmpty(t) && KindOf(e.Sidc) != Kind.Axis && KindOf(e.Sidc) != Kind.Arrow) return t;
            return !string.IsNullOrEmpty(e.Callsign) ? e.Callsign : t;
        }

        // ---------- geometry helpers (screen space) ----------

        static PointF Add(PointF a, PointF v, float k = 1) => new PointF(a.X + v.X * k, a.Y + v.Y * k);
        static PointF Sub(PointF a, PointF b) => new PointF(a.X - b.X, a.Y - b.Y);
        static float Len(PointF v) => (float)Math.Sqrt(v.X * v.X + v.Y * v.Y);
        static PointF Norm(PointF v) { float l = Len(v); return l < 1e-4f ? new PointF(1, 0) : new PointF(v.X / l, v.Y / l); }
        static PointF Perp(PointF v) => new PointF(-v.Y, v.X);
        static float Dot(PointF a, PointF b) => a.X * b.X + a.Y * b.Y;
        static PointF Mid(PointF a, PointF b) => new PointF((a.X + b.X) / 2, (a.Y + b.Y) / 2);

        static PointF[] Offset(IList<PointF> pts, float d)
        {
            var o = new PointF[pts.Count];
            for (int i = 0; i < pts.Count; i++)
            {
                PointF n;
                if (i == 0) n = Perp(Norm(Sub(pts[1], pts[0])));
                else if (i == pts.Count - 1) n = Perp(Norm(Sub(pts[i], pts[i - 1])));
                else
                {
                    var n1 = Perp(Norm(Sub(pts[i], pts[i - 1])));
                    var n2 = Perp(Norm(Sub(pts[i + 1], pts[i])));
                    n = Norm(new PointF(n1.X + n2.X, n1.Y + n2.Y));
                    float cos = Math.Max(Dot(n, n1), 0.5f);
                    n = new PointF(n.X / cos, n.Y / cos);
                }
                o[i] = Add(pts[i], n, d);
            }
            return o;
        }

        static void Arrowhead(Graphics g, Pen pen, PointF from, PointF tip, float size, bool filled = false)
        {
            var d = Norm(Sub(tip, from));
            var n = Perp(d);
            var b = Add(tip, d, -size);
            var head = new[] { Add(b, n, size * 0.6f), tip, Add(b, n, -size * 0.6f) };
            if (filled) using (var br = new SolidBrush(pen.Color)) g.FillPolygon(br, head);
            else g.DrawLines(pen, head);
        }

        /// <summary>
        /// Draws a multi-point graphic. pts are the shape's vertices on screen (ATAK order); widthPoint is the
        /// &lt;__milsym&gt; control point, if any. Returns where its label goes, or null to use the usual spot.
        /// </summary>
        public static PointF? Draw(Graphics g, CotEvent e, PointF[] pts, PointF? widthPoint, Pen pen, float dpi)
        {
            var kind = KindOf(e.Sidc);
            float head = 12 * dpi;
            switch (kind)
            {
                case Kind.Axis:
                {
                    if (pts.Length < 2) return null;
                    var tip = pts[0];
                    var d = Norm(Sub(tip, pts[1]));
                    var n = Perp(d);
                    float leg = Len(Sub(tip, pts[1]));
                    float half, back;
                    if (widthPoint.HasValue)
                    {
                        var w = Sub(widthPoint.Value, tip);
                        back = Math.Min(Math.Max(-Dot(w, d), 4 * dpi), leg * 0.9f);
                        half = Math.Max(Math.Abs(Dot(w, n)), 4 * dpi);
                    }
                    else { half = Math.Max(leg * 0.12f, 8 * dpi); back = Math.Min(half * 1.8f, leg * 0.45f); }
                    var baseP = Add(tip, d, -back);
                    var centre = pts.Skip(1).Reverse().Concat(new[] { baseP }).ToList(); // rear .. base of the head
                    float shaft = half * 0.55f;
                    var left = Offset(centre, shaft);
                    var right = Offset(centre, -shaft);
                    var outline = new List<PointF>(left) { Add(baseP, n, half), tip, Add(baseP, n, -half) };
                    outline.AddRange(right.Reverse());
                    g.DrawLines(pen, outline.ToArray());
                    if (e.Sidc[2] == 'G' && Fn(e.Sidc).StartsWith("OLAGM"))
                    {
                        // Main attack: a second arrowhead inside the head.
                        var b2 = Add(tip, d, -back * 0.45f);
                        g.DrawLines(pen, new[] { Add(baseP, n, half * 0.55f), b2, Add(baseP, n, -half * 0.55f) });
                    }
                    var mid = centre[centre.Count / 2];
                    return centre.Count == 2 ? Mid(centre[0], centre[1]) : mid;
                }
                case Kind.Arrow:
                {
                    if (pts.Length < 2) return null;
                    var line = pts.Reverse().ToArray(); // rear .. tip
                    g.DrawLines(pen, line);
                    Arrowhead(g, pen, line[line.Length - 2], line[line.Length - 1], head, Fn(e.Sidc).StartsWith("OLKGM"));
                    return Mid(line[0], line[line.Length - 1]);
                }
                case Kind.Block:
                {
                    if (pts.Length < 3) return null;
                    var m = Mid(pts[0], pts[1]);
                    g.DrawLine(pen, pts[0], pts[1]);
                    g.DrawLine(pen, m, pts[2]);
                    return Mid(m, pts[2]);
                }
                case Kind.Delay:
                {
                    if (pts.Length < 3) return null;
                    var tip = pts[0]; var end = pts[1];
                    g.DrawLine(pen, end, tip);
                    Arrowhead(g, pen, end, tip, head);
                    // Half circle at the end of the line, on the side of the arc point.
                    float r = Math.Max(Len(Sub(pts[2], end)) / 2, 4 * dpi);
                    var c = Add(end, Norm(Sub(pts[2], end)), r);
                    float a0 = (float)(Math.Atan2(end.Y - c.Y, end.X - c.X) * 180 / Math.PI);
                    var d = Norm(Sub(tip, end));
                    // Sweep away from the arrow.
                    float sweep = Dot(Perp(Norm(Sub(end, c))), d) > 0 ? -180 : 180;
                    g.DrawArc(pen, c.X - r, c.Y - r, 2 * r, 2 * r, a0, sweep);
                    return Mid(end, tip);
                }
                case Kind.Retain:
                {
                    if (pts.Length < 2) return null;
                    var c = pts[0];
                    float r = Math.Max(Len(Sub(pts[1], c)), 6 * dpi);
                    g.DrawEllipse(pen, c.X - r, c.Y - r, 2 * r, 2 * r);
                    for (int i = 0; i < 12; i++)
                    {
                        double a = i * Math.PI / 6;
                        var u = new PointF((float)Math.Cos(a), (float)Math.Sin(a));
                        g.DrawLine(pen, Add(c, u, r), Add(c, u, r + Math.Max(r * 0.18f, 4 * dpi)));
                    }
                    return c;
                }
                case Kind.Screen:
                {
                    if (pts.Length < 3) return null;
                    var v = pts[0];
                    for (int i = 1; i < pts.Length; i++)
                    {
                        g.DrawLine(pen, v, pts[i]);
                        Arrowhead(g, pen, v, pts[i], head * 0.8f);
                    }
                    return v;
                }
                default:
                    return null; // areas and lines: the normal outline
            }
        }
    }
}
