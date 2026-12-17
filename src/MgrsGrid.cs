using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;

namespace ArmaTakMap
{
    /// <summary>
    /// v0.9.33 (Rob, feature report item 2): MGRS grid lines. Works in lat/lon only (no drawing), so the unit tests
    /// can check it; MapView turns the lines into pixels.
    ///
    /// The lines of each UTM zone are lines of constant easting or northing, cut at the zone's edge meridians; zone
    /// edges and the 8° latitude bands (the grid zone designations) are drawn as their own lines. The spacing is
    /// the finest of 100 km / 10 km / 1 km / 100 m that keeps lines at least <c>minPx</c> apart. The Norway and
    /// Svalbard zone exceptions are not drawn (no Arma terrain is there); the readout still uses them.
    /// </summary>
    public static class MgrsGrid
    {
        public static readonly double[] Spacings = { 100000, 10000, 1000, 100 };

        public class Line
        {
            /// <summary>0 = grid zone edge (zone meridian or band parallel), 1 = 100 km, 2 = 10 km, 3 = 1 km, 4 = 100 m.</summary>
            public int Level;
            /// <summary>True: a line of constant easting (runs north-south). Zone edges count as eastings, band parallels as northings.</summary>
            public bool Easting;
            /// <summary>Easting or signed northing in metres (zone edges: longitude; band parallels: latitude).</summary>
            public double Value;
            public int Zone;
            /// <summary>Pieces of the line inside its zone, each a list of (lat, lon).</summary>
            public List<List<(double Lat, double Lon)>> Parts = new List<List<(double, double)>>();
        }

        /// <summary>A label for the middle of a cell: the 100 km square letters, or the grid zone designation.</summary>
        public class CellLabel { public double Lat, Lon; public string Text; }

        public class Result
        {
            /// <summary>0 when only grid zones are drawn (zoomed out too far for 100 km lines).</summary>
            public double Spacing;
            public readonly List<Line> Lines = new List<Line>();
            public readonly List<CellLabel> Cells = new List<CellLabel>();
        }

        /// <summary>The finest spacing whose lines are at least minPx apart at this scale; 0 = none (only grid zones).</summary>
        public static double SpacingFor(double metersPerPixel, double minPx)
        {
            double best = 0;
            foreach (var s in Spacings) if (s / metersPerPixel >= minPx) best = s;
            return best;
        }

        public static int LevelOf(double value)
        {
            double v = Math.Abs(Math.Round(value));
            if (v % 100000 == 0) return 1;
            if (v % 10000 == 0) return 2;
            if (v % 1000 == 0) return 3;
            return 4;
        }

        /// <summary>
        /// The label at a line's edge: the digits that change at this spacing, e.g. 34 for easting 634000 at 1 km, 345
        /// for 634500 at 100 m, 3 for 630000 at 10 km. Coarser lines show their own digits (00 for a 100 km line at 1 km).
        /// </summary>
        public static string EdgeLabel(double value, double spacing)
        {
            if (spacing <= 0 || spacing >= 100000) return "";
            double v = Math.Round(value);
            if (v < 0) v += 10000000;                              // signed northing south of the equator
            long inSquare = (long)(v % 100000);
            int digits = spacing >= 10000 ? 1 : spacing >= 1000 ? 2 : 3;
            long shown = inSquare / (long)Math.Pow(10, 5 - digits);
            return shown.ToString(new string('0', digits), CultureInfo.InvariantCulture);
        }

        /// <summary>Lines for a view bounded by north/south latitudes and west/east longitudes, at this spacing.</summary>
        public static Result Build(double north, double south, double west, double east, double spacing)
        {
            var r = new Result { Spacing = spacing };
            north = Math.Min(84, north); south = Math.Max(-80, south);
            west = Math.Max(-180, west); east = Math.Min(180, east);
            if (north <= south || east <= west) return r;

            // Grid zone edges: zone meridians and band parallels.
            for (double lon = Math.Ceiling((west + 180) / 6) * 6 - 180; lon <= east; lon += 6)
                r.Lines.Add(new Line { Level = 0, Easting = true, Value = lon, Parts = { new List<(double, double)> { (north, lon), (south, lon) } } });
            foreach (double lat in BandEdges().Where(l => l > south && l < north))
                r.Lines.Add(new Line { Level = 0, Easting = false, Value = lat, Parts = { new List<(double, double)> { (lat, west), (lat, east) } } });

            int z0 = Zone(west), z1 = Zone(east - 1e-9);
            if (spacing <= 0)
            {
                // Zoomed out: name each grid zone in view.
                for (int z = z0; z <= z1; z++)
                    foreach (var (bs, bn) in Bands())
                    {
                        double lo = Math.Max(west, -180 + (z - 1) * 6), hi = Math.Min(east, -180 + z * 6);
                        double la = Math.Max(south, bs), lb = Math.Min(north, bn);
                        if (hi <= lo || lb <= la) continue;
                        r.Cells.Add(new CellLabel { Lat = (la + lb) / 2, Lon = (lo + hi) / 2, Text = z + BandLetter((bs + bn) / 2).ToString() });
                    }
                return r;
            }

            for (int z = z0; z <= z1; z++)
            {
                double zw = -180 + (z - 1) * 6, ze = zw + 6;
                double lo = Math.Max(west, zw), hi = Math.Min(east, ze);
                if (hi <= lo) continue;
                // Easting / northing span of the part of the view in this zone (sampled; the box's edges are curves in UTM).
                double minE = double.MaxValue, maxE = double.MinValue, minN = double.MaxValue, maxN = double.MinValue;
                const int k = 8;
                for (int i = 0; i <= k; i++)
                    for (int j = 0; j <= k; j++)
                    {
                        double la = south + (north - south) * i / k, lg = lo + (hi - lo) * j / k;
                        Utm(la, lg, z, out double e, out double n);
                        minE = Math.Min(minE, e); maxE = Math.Max(maxE, e); minN = Math.Min(minN, n); maxN = Math.Max(maxN, n);
                    }
                double e0 = Math.Floor(minE / spacing) * spacing, e1 = Math.Ceiling(maxE / spacing) * spacing;
                double n0 = Math.Floor(minN / spacing) * spacing, n1 = Math.Ceiling(maxN / spacing) * spacing;
                if ((e1 - e0) / spacing > 400 || (n1 - n0) / spacing > 400) continue;   // a guard; the spacing keeps this far smaller

                for (double e = e0; e <= e1 + 0.5; e += spacing)
                {
                    if (e <= 0 || e >= 1000000) continue;
                    var line = new Line { Level = LevelOf(e), Easting = true, Value = e, Zone = z };
                    Trace(line, t => (e, n0 + (n1 - n0) * t), z, north, south, lo, hi);
                    if (line.Parts.Count > 0) r.Lines.Add(line);
                }
                for (double n = n0; n <= n1 + 0.5; n += spacing)
                {
                    var line = new Line { Level = LevelOf(n), Easting = false, Value = n, Zone = z };
                    Trace(line, t => (e0 + (e1 - e0) * t, n), z, north, south, lo, hi);
                    if (line.Parts.Count > 0) r.Lines.Add(line);
                }

                // 100 km square letters in the middle of each square (at 100 km and 10 km spacing).
                if (spacing >= 10000)
                    for (double e = Math.Floor(minE / 100000) * 100000; e < maxE; e += 100000)
                        for (double n = Math.Floor(minN / 100000) * 100000; n < maxN; n += 100000)
                        {
                            // The middle of the part of the square inside the zone.
                            double sumLa = 0, sumLo = 0; int cnt = 0;
                            for (int i = 1; i < 6; i++)
                                for (int j = 1; j < 6; j++)
                                {
                                    Mgrs.FromUtm(z, e + 100000 * i / 6.0, n + 100000 * j / 6.0, out double la, out double lg);
                                    if (lg < zw || lg > ze) continue;
                                    sumLa += la; sumLo += lg; cnt++;
                                }
                            if (cnt == 0) continue;
                            double cl = sumLa / cnt, cg = sumLo / cnt;
                            if (cl < south || cl > north || cg < lo || cg > hi) continue;
                            string id = Mgrs.SquareId(z, e + 50000, n + 50000);
                            if (id.Length == 2) r.Cells.Add(new CellLabel { Lat = cl, Lon = cg, Text = id });
                        }
            }
            return r;
        }

        static int Zone(double lon) => Math.Max(1, Math.Min(60, (int)Math.Floor((lon + 180) / 6) + 1));

        static void Utm(double lat, double lon, int zone, out double e, out double signedN)
        {
            Mgrs.ToUtm(lat, lon, zone, out e, out double n);
            signedN = lat < 0 ? n - 10000000 : n;
        }

        static IEnumerable<double> BandEdges()
        {
            for (int lat = -72; lat <= 72; lat += 8) yield return lat;
        }

        static IEnumerable<(double S, double N)> Bands()
        {
            for (int lat = -80; lat < 72; lat += 8) yield return (lat, lat + 8);
            yield return (72, 84);
        }

        static char BandLetter(double lat) => "CDEFGHJKLMNPQRSTUVWXX"[Math.Max(0, Math.Min(20, (int)Math.Floor((lat + 80) / 8)))];

        /// <summary>Samples a UTM line (t from 0 to 1) and keeps the parts inside the zone and the view, cut exactly at the edges.</summary>
        static void Trace(Line line, Func<double, (double E, double N)> at, int zone, double north, double south, double lo, double hi)
        {
            const int steps = 32;
            (double Lat, double Lon) Pt(double t) { var (e, n) = at(t); Mgrs.FromUtm(zone, e, n, out double la, out double lg); return (la, lg); }
            // A little slack so lines run to the view's edge; the drawing is clipped to the map anyway.
            double padLa = (north - south) * 0.02, padLo = (hi - lo) * 0.02;
            int zw = -180 + (zone - 1) * 6, ze = zw + 6;
            bool In((double Lat, double Lon) p) => p.Lon >= zw && p.Lon <= ze && p.Lon >= lo - padLo && p.Lon <= hi + padLo
                                                    && p.Lat >= south - padLa && p.Lat <= north + padLa;
            List<(double, double)> cur = null;
            double prevT = 0; var prev = Pt(0); bool prevIn = In(prev);
            if (prevIn) { cur = new List<(double, double)> { prev }; }
            for (int i = 1; i <= steps; i++)
            {
                double t = (double)i / steps;
                var p = Pt(t); bool pin = In(p);
                if (pin != prevIn)
                {
                    // Find the crossing between prevT and t.
                    double a = prevT, b = t;
                    for (int it = 0; it < 30; it++) { double m = (a + b) / 2; if (In(Pt(m)) == prevIn) a = m; else b = m; }
                    var edge = Pt(prevIn ? a : b);
                    if (prevIn) { cur.Add(edge); if (cur.Count > 1) line.Parts.Add(cur); cur = null; }
                    else cur = new List<(double, double)> { edge };
                }
                if (pin) cur.Add(p);
                prev = p; prevIn = pin; prevT = t;
            }
            if (cur != null && cur.Count > 1) line.Parts.Add(cur);
        }
    }

    /// <summary>
    /// v0.9.33: what "Go to" accepts. A full MGRS (37S FS 12345 67890, any 0 to 10 figures, spaces optional), a grid
    /// without its zone (FS 123 678, taken in the zone at the reference point), digits alone (1234 5678: the square
    /// nearest the reference point), or lat/lon in decimal degrees or degrees/minutes/seconds (32.45, 36.6 or
    /// 32°27'N 36°36'E). Anything else is a name to look up (callsign or marker).
    /// </summary>
    public static class GoToParser
    {
        public class Place
        {
            public double Lat, Lon;
            /// <summary>Size of the square the grid names, in metres (10,000 for a 4-figure grid); 0 for lat/lon.</summary>
            public double Precision;
            /// <summary>South-west corner of the grid square (zone, easting, signed northing), for drawing the square.</summary>
            public int Zone; public double E0, N0;
            /// <summary>What was understood, e.g. "37S FS 12 67 (1 km square)" or "32.45000, 36.60000".</summary>
            public string Text;
        }

        public const string NotAPlace = "Not a grid or a lat/lon.";

        static readonly Regex Full = new Regex(@"^(\d{1,2})([C-HJ-NP-X])([A-HJ-NP-Z])([A-HJ-NP-V])(\d{0,10})$", RegexOptions.CultureInvariant);
        static readonly Regex Square = new Regex(@"^([A-HJ-NP-Z])([A-HJ-NP-V])(\d{0,10})$", RegexOptions.CultureInvariant);
        static readonly Regex Digits = new Regex(@"^\d{2,10}$", RegexOptions.CultureInvariant);

        /// <summary>Reads a grid or a lat/lon. refLat/refLon (own position or map centre) settles partial grids. Null with an error when it isn't one.</summary>
        public static Place Parse(string input, double refLat, double refLon, out string error)
        {
            error = null;
            string raw = (input ?? "").Trim();
            if (raw.Length == 0) { error = "Type a grid, a lat/lon, a callsign or a marker name."; return null; }
            string up = raw.ToUpperInvariant();
            string compact = Regex.Replace(up, @"[\s\-]", "");

            var m = Full.Match(compact);
            if (m.Success)
            {
                int zone = int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
                if (zone < 1 || zone > 60) { error = $"Zone {zone} doesn't exist (1 to 60)."; return null; }
                char band = m.Groups[2].Value[0];
                double refN = Mgrs.BandMidNorthing(band, zone);
                return FromSquare(zone, m.Groups[3].Value[0], m.Groups[4].Value[0], m.Groups[5].Value, refN, band, out error);
            }
            m = Square.Match(compact);
            if (m.Success && !LooksLikeLatLon(up))
            {
                if (!RefOk(refLat, refLon, out error)) return null;
                char c = m.Groups[1].Value[0], r = m.Groups[2].Value[0];
                // The zone of the reference, or a neighbour whose columns use that letter, whichever lands nearer.
                Place best = null; double bestD = double.MaxValue; string err = null;
                int rz = Mgrs.ZoneOf(refLat, refLon);
                foreach (int z in new[] { rz, rz - 1, rz + 1 })
                {
                    if (z < 1 || z > 60) continue;
                    Mgrs.ToUtm(refLat, refLon, z, out _, out double rn); if (refLat < 0) rn -= 10000000;
                    var p = FromSquare(z, c, r, m.Groups[3].Value, rn, null, out string e2);
                    if (p == null) { err = err ?? e2; continue; }
                    double d = GeoMath.Distance(refLat, refLon, p.Lat, p.Lon);
                    if (d < bestD) { bestD = d; best = p; }
                }
                if (best == null) { error = err ?? "That 100 km square isn't near here."; return null; }
                return best;
            }
            m = Digits.Match(compact);
            if (m.Success && !LooksLikeLatLon(up))
            {
                if (compact.Length % 2 != 0) { error = "A grid needs as many easting figures as northing figures (4, 6, 8 or 10 in all)."; return null; }
                if (!RefOk(refLat, refLon, out error)) return null;
                int zone = Mgrs.ZoneOf(refLat, refLon);
                Mgrs.ToUtm(refLat, refLon, zone, out double re, out double rn); if (refLat < 0) rn -= 10000000;
                Split(compact, out double de, out double dn, out double prec);
                // The square (of the 3 x 3 around the reference's) whose point is nearest the reference.
                double bx = 0, by = 0, bd = double.MaxValue;
                for (int i = -1; i <= 1; i++)
                    for (int j = -1; j <= 1; j++)
                    {
                        double e = Math.Floor(re / 100000) * 100000 + i * 100000 + de + prec / 2;
                        double n = Math.Floor(rn / 100000) * 100000 + j * 100000 + dn + prec / 2;
                        double d = (e - re) * (e - re) + (n - rn) * (n - rn);
                        if (d < bd && e > 0 && e < 1000000) { bd = d; bx = e - prec / 2; by = n - prec / 2; }
                    }
                return Make(zone, bx, by, prec);
            }
            var ll = ParseLatLon(up);
            if (ll != null) return ll;
            error = NotAPlace;
            return null;
        }

        static bool RefOk(double lat, double lon, out string error)
        {
            error = null;
            if (double.IsNaN(lat) || double.IsNaN(lon) || lat < -80 || lat > 84) { error = "Give the zone too (e.g. 37S FS 123 456): there's no position to take it from."; return false; }
            return true;
        }

        static bool LooksLikeLatLon(string up) => up.IndexOfAny(new[] { '.', ',', '°', '\'', '"', '′', '″' }) >= 0;

        static void Split(string digits, out double e, out double n, out double precision)
        {
            int k = digits.Length / 2;
            double scale = Math.Pow(10, 5 - k);
            e = k == 0 ? 0 : long.Parse(digits.Substring(0, k), CultureInfo.InvariantCulture) * scale;
            n = k == 0 ? 0 : long.Parse(digits.Substring(k), CultureInfo.InvariantCulture) * scale;
            precision = scale;     // the square the grid names: 100 km for none, 10 km for 4 figures ... 1 m for 10
        }

        static Place FromSquare(int zone, char col, char row, string digits, double refNorthing, char? band, out string error)
        {
            error = null;
            if (digits.Length % 2 != 0) { error = "A grid needs as many easting figures as northing figures (4, 6, 8 or 10 in all)."; return null; }
            if (!Mgrs.SquareOrigin(zone, col, row, refNorthing, out double e0, out double n0))
            {
                error = $"{col}{row} is not a 100 km square in zone {zone}."; return null;
            }
            Split(digits, out double de, out double dn, out double prec);
            var p = Make(zone, e0 + de, n0 + dn, prec);
            if (band.HasValue && Math.Abs(p.Lat - (-80 + "CDEFGHJKLMNPQRSTUVWX".IndexOf(band.Value) * 8 + 4)) > 9)
            {
                error = $"{zone}{band} {col}{row} doesn't exist (that square isn't in band {band})."; return null;
            }
            return p;
        }

        static Place Make(int zone, double e0, double n0, double precision)
        {
            double half = precision / 2;     // the middle of the square
            Mgrs.FromUtm(zone, e0 + half, n0 + half, out double lat, out double lon);
            int k = precision >= 100000 ? 0 : (int)Math.Round(5 - Math.Log10(precision));
            string sq = Mgrs.SquareId(zone, e0 + half, n0 + half);
            char band = "CDEFGHJKLMNPQRSTUVWXX"[Math.Max(0, Math.Min(20, (int)Math.Floor((lat + 80) / 8)))];
            long ee = (long)Math.Round(((e0 % 100000) + 100000) % 100000), nn = (long)Math.Round(((n0 % 100000) + 100000) % 100000);
            string digits = k == 0 ? "" : " " + (ee / (long)Math.Pow(10, 5 - k)).ToString(new string('0', k)) + " " + (nn / (long)Math.Pow(10, 5 - k)).ToString(new string('0', k));
            string size = precision >= 1000 ? $"{precision / 1000:0} km square" : precision > 1 ? $"{precision:0} m square" : "1 m";
            return new Place { Lat = lat, Lon = lon, Precision = precision, Zone = zone, E0 = e0, N0 = n0, Text = $"{zone}{band} {sq}{digits} ({size})" };
        }

        /// <summary>Decimal degrees ("32.45, 36.6", "-32.45 36.6"), with hemisphere letters ("32.45N 36.6E", "N32.45 E36.6"),
        /// or degrees and minutes / minutes and seconds ("32°27'04"N 36°36'E", "32 27 04 N 36 36 00 E").</summary>
        public static Place ParseLatLon(string text)
        {
            string up = (text ?? "").ToUpperInvariant().Trim();
            if (up.Length == 0 || Regex.IsMatch(up, @"[A-DF-MO-RT-VX-Z]")) return null;   // only N, S, E, W letters
            string norm = Regex.Replace(up, "[°'\"′″º]", " ");
            List<string> halves;
            var hemi = Regex.Matches(norm, "[NSEW]");
            if (hemi.Count == 2)
            {
                // Letters after the numbers ("32.4N 36.6E") or before them ("N32.4 E36.6").
                bool before = Regex.IsMatch(norm, @"^\s*[NSEW]");
                var parts = before ? Regex.Split(norm.Trim(), @"(?=[NSEW])").Where(x => x.Trim().Length > 0).ToList()
                                   : Regex.Split(norm.Trim(), @"(?<=[NSEW])").Where(x => x.Trim().Length > 0).ToList();
                if (parts.Count != 2) return null;
                halves = parts;
            }
            else if (hemi.Count == 0)
            {
                if (norm.Contains(","))
                {
                    halves = norm.Split(',').ToList();
                    if (halves.Count != 2) return null;
                }
                else
                {
                    var tok = norm.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
                    if (tok.Length != 2 && tok.Length != 4 && tok.Length != 6) return null;
                    if (tok.Length == 2 && !(tok[0].Contains(".") || tok[1].Contains("."))) return null;   // "12 34" is a grid
                    int h = tok.Length / 2;
                    halves = new List<string> { string.Join(" ", tok.Take(h)), string.Join(" ", tok.Skip(h)) };
                }
            }
            else return null;
            if (!Angle(halves[0], out double a, out char ha) || !Angle(halves[1], out double b, out char hb)) return null;
            // With letters, either order works (E 36.6 N 32.4).
            double lat, lon;
            if (ha == 'E' || ha == 'W' || hb == 'N' || hb == 'S') { lat = b; lon = a; var t = ha; ha = hb; hb = t; }
            else { lat = a; lon = b; }
            if (ha == 'S') lat = -lat;
            if (hb == 'W') lon = -lon;
            if (ha != '\0' && ha != 'N' && ha != 'S') return null;
            if (hb != '\0' && hb != 'E' && hb != 'W') return null;
            if (Math.Abs(lat) > 90 || Math.Abs(lon) > 180) return null;
            return new Place
            {
                Lat = lat, Lon = lon, Precision = 0,
                Text = lat.ToString("0.00000", CultureInfo.InvariantCulture) + ", " + lon.ToString("0.00000", CultureInfo.InvariantCulture),
            };
        }

        static bool Angle(string s, out double deg, out char hemi)
        {
            deg = 0; hemi = '\0';
            var hm = Regex.Match(s, "[NSEW]");
            if (hm.Success) hemi = hm.Value[0];
            string nums = Regex.Replace(s, "[NSEW]", " ");
            var tok = nums.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            if (tok.Length < 1 || tok.Length > 3) return false;
            double[] v = new double[tok.Length];
            for (int i = 0; i < tok.Length; i++)
                if (!double.TryParse(tok[i], NumberStyles.Float, CultureInfo.InvariantCulture, out v[i])) return false;
            for (int i = 1; i < v.Length; i++) if (v[i] < 0 || v[i] >= 60) return false;
            double sign = v[0] < 0 ? -1 : 1;
            deg = Math.Abs(v[0]) + (v.Length > 1 ? v[1] / 60 : 0) + (v.Length > 2 ? v[2] / 3600 : 0);
            deg *= sign;
            return true;
        }
    }
}
