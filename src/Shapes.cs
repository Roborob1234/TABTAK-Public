using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;

namespace ArmaTakMap
{
    /// <summary>
    /// Drawing a shape with taps (Rob, v0.8.8). Drags may not reach TABTAK inside the tablet, so every
    /// shape can be drawn with taps alone; free draw follows the pointer between two taps (and also works
    /// with a drag). Shapes are sent like ATAK's drawing tools: circle u-d-c-c, ellipse u-d-c-e,
    /// rectangle u-d-r, polyline and free draw u-d-f (a closed polyline repeats its first point).
    /// </summary>
    public class ShapeTool
    {
        public static readonly string[] Kinds = { "circle", "rectangle", "ellipse", "polyline", "free" };
        public static readonly Dictionary<string, string> Names = new Dictionary<string, string>
        {
            ["circle"] = "Circle", ["rectangle"] = "Rectangle", ["ellipse"] = "Ellipse", ["polyline"] = "Polyline", ["free"] = "Free draw",
        };

        public string Kind = "circle";
        public readonly List<GeoPoint> Pts = new List<GeoPoint>();
        /// <summary>Free draw: following the pointer (between the first and second tap, or during a drag).</summary>
        public bool Following;
        public int Argb = unchecked((int)0xFFFF0000);
        /// <summary>Called with the finished shape (no name or uid yet).</summary>
        public Action<CotEvent> Finished;
        /// <summary>Called whenever the draft changes, so the panel can refresh.</summary>
        public Action Changed;

        public void Reset() { Pts.Clear(); Following = false; Changed?.Invoke(); }
        public void SetKind(string kind) { if (Kinds.Contains(kind)) Kind = kind; Reset(); }

        public string Hint
        {
            get
            {
                int n = Pts.Count;
                switch (Kind)
                {
                    case "circle": return n == 0 ? "Circle: tap the centre." : "Circle: tap the edge.";
                    case "rectangle": return n == 0 ? "Rectangle: tap one corner." : "Rectangle: tap the opposite corner.";
                    case "ellipse": return n == 0 ? "Ellipse: tap the centre." : n == 1 ? "Ellipse: tap the end of the long axis." : "Ellipse: tap to set the width.";
                    case "polyline":
                        return n == 0 ? "Polyline: tap the first point." :
                            n == 1 ? "Polyline: tap the next point." :
                            "Polyline: tap the next point. Tap the last point again to finish, or the first point to close it.";
                    default:
                        return Following ? "Free draw: move to draw, tap to stop." : "Free draw: tap to start, then move the pointer (or drag) to draw.";
                }
            }
        }

        public bool CanFinish => (Kind == "polyline" || Kind == "free") && Pts.Count >= 2;

        /// <summary>A tap on the map. nearFirst/nearLast: the tap was on the first or last point (in pixels).</summary>
        public void Tap(double lat, double lon, bool nearFirst, bool nearLast)
        {
            var p = new GeoPoint(lat, lon);
            switch (Kind)
            {
                case "circle":
                case "rectangle":
                    Pts.Add(p);
                    if (Pts.Count == 2) Finish(); else Changed?.Invoke();
                    break;
                case "ellipse":
                    Pts.Add(p);
                    if (Pts.Count == 3) Finish(); else Changed?.Invoke();
                    break;
                case "polyline":
                    if (Pts.Count >= 3 && nearFirst) { Pts.Add(Pts[0]); Finish(); return; }
                    if (Pts.Count >= 2 && nearLast) { Finish(); return; }
                    if (Pts.Count >= 1 && nearLast) return;   // a double tap on the first point
                    Pts.Add(p); Changed?.Invoke();
                    break;
                default:
                    if (!Following) { Pts.Clear(); Pts.Add(p); Following = true; Changed?.Invoke(); }
                    else { Add(p, 0); Following = false; if (Pts.Count >= 2) Finish(); else Changed?.Invoke(); }
                    break;
            }
        }

        /// <summary>Free draw: the pointer moved. minMetres keeps about one point every few pixels.</summary>
        public void Move(double lat, double lon, double minMetres)
        {
            if (Kind == "free" && Following) Add(new GeoPoint(lat, lon), minMetres);
        }

        /// <summary>Free draw with a drag: the button went down here.</summary>
        public void DragStart(double lat, double lon) { if (Kind != "free") return; Pts.Clear(); Pts.Add(new GeoPoint(lat, lon)); Following = true; Changed?.Invoke(); }
        public void DragEnd(double lat, double lon) { if (Kind != "free" || !Following) return; Add(new GeoPoint(lat, lon), 0); Following = false; if (Pts.Count >= 2) Finish(); else Reset(); }

        void Add(GeoPoint p, double minMetres)
        {
            if (Pts.Count > 0 && Metres(Pts[Pts.Count - 1], p) < Math.Max(minMetres, 0.01)) return;
            Pts.Add(p);
        }

        public void Undo() { if (Pts.Count > 0) Pts.RemoveAt(Pts.Count - 1); if (Pts.Count == 0) Following = false; Changed?.Invoke(); }

        public void Finish()
        {
            var ev = Build(null);
            Following = false;
            Pts.Clear();
            if (ev != null) Finished?.Invoke(ev);
            Changed?.Invoke();
        }

        /// <summary>The shape as it stands, with the pointer as the next point (cursor may be null).</summary>
        public CotEvent Build(GeoPoint? cursor)
        {
            var pts = new List<GeoPoint>(Pts);
            int need = Kind == "ellipse" ? 3 : Kind == "polyline" || Kind == "free" ? int.MaxValue : 2;
            if (cursor.HasValue && pts.Count > 0 && pts.Count < need && !(Kind == "free" && !Following)) pts.Add(cursor.Value);
            if (pts.Count < 2) return null;
            var now = DateTime.UtcNow;
            var ev = new CotEvent { StrokeArgb = Argb, FillArgb = Argb & 0x00FFFFFF, Time = now, Start = now, Stale = now + CotWriter.MarkLife, Remarks = "From TABTAK" };
            var c = pts[0];
            switch (Kind)
            {
                case "circle":
                {
                    double r = Math.Max(1, Metres(c, pts[1]));
                    ev.Type = "u-d-c-c"; ev.Lat = c.Lat; ev.Lon = c.Lon;
                    ev.HasEllipse = true; ev.EllipseMajor = ev.EllipseMinor = r; ev.EllipseAngle = 360;
                    break;
                }
                case "ellipse":
                {
                    double major = Math.Max(1, Metres(c, pts[1]));
                    double angle = Bearing(c, pts[1]);
                    double minor = pts.Count > 2 ? Math.Abs(CrossTrack(c, angle, pts[2])) : major / 2;
                    ev.Type = "u-d-c-e"; ev.Lat = c.Lat; ev.Lon = c.Lon;
                    ev.HasEllipse = true; ev.EllipseMajor = major; ev.EllipseMinor = Math.Max(1, minor); ev.EllipseAngle = angle;
                    break;
                }
                case "rectangle":
                {
                    var a = pts[0]; var b = pts[1];
                    ev.Type = "u-d-r"; ev.Closed = true;
                    ev.Points.AddRange(new[] { new GeoPoint(a.Lat, a.Lon), new GeoPoint(a.Lat, b.Lon), new GeoPoint(b.Lat, b.Lon), new GeoPoint(b.Lat, a.Lon) });
                    ev.Lat = (a.Lat + b.Lat) / 2; ev.Lon = (a.Lon + b.Lon) / 2;
                    break;
                }
                default:
                {
                    if (Kind == "free" && pts.Count > 400) pts = Thin(pts, 400);
                    ev.Type = "u-d-f";
                    ev.Points.AddRange(pts);
                    var f = pts[0]; var l = pts[pts.Count - 1];
                    ev.Closed = pts.Count > 2 && f.Lat == l.Lat && f.Lon == l.Lon;
                    ev.Lat = pts.Average(p => p.Lat); ev.Lon = pts.Average(p => p.Lon);
                    break;
                }
            }
            return ev;
        }

        static List<GeoPoint> Thin(List<GeoPoint> pts, int max)
        {
            var o = new List<GeoPoint>();
            double step = (pts.Count - 1) / (double)(max - 1);
            for (int i = 0; i < max; i++) o.Add(pts[(int)Math.Round(i * step)]);
            return o;
        }

        static void Local(GeoPoint o, GeoPoint p, out double east, out double north)
        {
            north = (p.Lat - o.Lat) * 111320.0;
            east = (p.Lon - o.Lon) * 111320.0 * Math.Cos(o.Lat * Math.PI / 180);
        }

        public static double Metres(GeoPoint a, GeoPoint b) { Local(a, b, out double e, out double n); return Math.Sqrt(e * e + n * n); }
        public static double Bearing(GeoPoint a, GeoPoint b) { Local(a, b, out double e, out double n); double d = Math.Atan2(e, n) * 180 / Math.PI; return d < 0 ? d + 360 : d; }
        static double CrossTrack(GeoPoint c, double bearing, GeoPoint p)
        {
            Local(c, p, out double e, out double n);
            double a = bearing * Math.PI / 180;
            return e * Math.Cos(a) - n * Math.Sin(a);
        }

        /// <summary>Moves the whole shape so its anchor point is at lat, lon.</summary>
        public static void MoveTo(CotEvent ev, double lat, double lon)
        {
            double dLat = lat - ev.Lat, dLon = lon - ev.Lon;
            for (int i = 0; i < ev.Points.Count; i++) ev.Points[i] = new GeoPoint(ev.Points[i].Lat + dLat, ev.Points[i].Lon + dLon);
            ev.Lat = lat; ev.Lon = lon;
        }
    }
}
