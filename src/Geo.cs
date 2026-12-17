using System;

namespace ArmaTakMap
{
    /// <summary>Spherical Web Mercator (EPSG:3857) in "world pixels" at a fractional zoom.</summary>
    public static class WebMercator
    {
        public const double TileSize = 256.0;
        public const double MaxLat = 85.05112878;
        public const double EarthRadius = 6378137.0;

        public static double WorldSize(double zoom) => TileSize * Math.Pow(2.0, zoom);

        public static void ToPixel(double lat, double lon, double zoom, out double x, out double y)
        {
            double s = WorldSize(zoom);
            lat = Math.Max(-MaxLat, Math.Min(MaxLat, lat));
            x = (lon + 180.0) / 360.0 * s;
            double sinLat = Math.Sin(lat * Math.PI / 180.0);
            y = (0.5 - Math.Log((1 + sinLat) / (1 - sinLat)) / (4 * Math.PI)) * s;
        }

        public static void FromPixel(double x, double y, double zoom, out double lat, out double lon)
        {
            double s = WorldSize(zoom);
            lon = x / s * 360.0 - 180.0;
            double n = Math.PI - 2.0 * Math.PI * y / s;
            lat = 180.0 / Math.PI * Math.Atan(Math.Sinh(n));
        }

        /// <summary>EPSG:3857 metres to lat/lon.</summary>
        public static void MetersToLatLon(double mx, double my, out double lat, out double lon)
        {
            lon = mx / EarthRadius * 180.0 / Math.PI;
            lat = (2 * Math.Atan(Math.Exp(my / EarthRadius)) - Math.PI / 2) * 180.0 / Math.PI;
        }

        public static void LatLonToMeters(double lat, double lon, out double mx, out double my)
        {
            mx = lon * Math.PI / 180.0 * EarthRadius;
            lat = Math.Max(-MaxLat, Math.Min(MaxLat, lat));
            my = Math.Log(Math.Tan(Math.PI / 4 + lat * Math.PI / 360.0)) * EarthRadius;
        }

        /// <summary>Ground metres per screen pixel at a latitude.</summary>
        public static double MetersPerPixel(double lat, double zoom)
            => Math.Cos(lat * Math.PI / 180.0) * 2 * Math.PI * EarthRadius / WorldSize(zoom);
    }

    public static class GeoMath
    {
        /// <summary>Great-circle distance in metres.</summary>
        public static double Distance(double lat1, double lon1, double lat2, double lon2)
        {
            double r = 6371008.8, p1 = lat1 * Math.PI / 180, p2 = lat2 * Math.PI / 180;
            double dp = p2 - p1, dl = (lon2 - lon1) * Math.PI / 180;
            double a = Math.Sin(dp / 2) * Math.Sin(dp / 2) + Math.Cos(p1) * Math.Cos(p2) * Math.Sin(dl / 2) * Math.Sin(dl / 2);
            return 2 * r * Math.Atan2(Math.Sqrt(a), Math.Sqrt(1 - a));
        }

        /// <summary>Initial bearing in degrees true.</summary>
        public static double Bearing(double lat1, double lon1, double lat2, double lon2)
        {
            double p1 = lat1 * Math.PI / 180, p2 = lat2 * Math.PI / 180, dl = (lon2 - lon1) * Math.PI / 180;
            double y = Math.Sin(dl) * Math.Cos(p2);
            double x = Math.Cos(p1) * Math.Sin(p2) - Math.Sin(p1) * Math.Cos(p2) * Math.Cos(dl);
            return (Math.Atan2(y, x) * 180 / Math.PI + 360) % 360;
        }

        public static string FormatDistance(double m)
            => m < 1000 ? $"{m:0} m" : $"{m / 1000:0.00} km";
    }

    /// <summary>WGS84 lat/lon to MGRS (AA lettering scheme), 1 m precision.</summary>
    public static class Mgrs
    {
        const string Bands = "CDEFGHJKLMNPQRSTUVWXX";
        const string RowLetters = "ABCDEFGHJKLMNPQRSTUV";
        static readonly string[] ColSets = { "ABCDEFGH", "JKLMNPQR", "STUVWXYZ" };

        public static string FromLatLon(double lat, double lon)
        {
            if (double.IsNaN(lat) || double.IsNaN(lon) || lat < -80 || lat > 84) return "";
            lon = ((lon + 180) % 360 + 360) % 360 - 180;
            int zone = (int)Math.Floor((lon + 180) / 6) + 1;
            if (zone > 60) zone = 60;
            if (lat >= 56 && lat < 64 && lon >= 3 && lon < 12) zone = 32;
            if (lat >= 72 && lat < 84)
            {
                if (lon >= 0 && lon < 9) zone = 31;
                else if (lon >= 9 && lon < 21) zone = 33;
                else if (lon >= 21 && lon < 33) zone = 35;
                else if (lon >= 33 && lon < 42) zone = 37;
            }

            ToUtm(lat, lon, zone, out double easting, out double northing);
            char band = Bands[(int)Math.Floor((lat + 80) / 8)];
            int set = zone % 6; if (set == 0) set = 6;
            string cols = ColSets[(set - 1) % 3];
            int e100k = (int)Math.Floor(easting / 100000);
            if (e100k < 1 || e100k > 8) return "";
            char col = cols[e100k - 1];
            int n100k = (int)Math.Floor(northing / 100000) % 20;
            int offset = (set % 2 == 0) ? 5 : 0;
            char row = RowLetters[(n100k + offset) % 20];
            int e = (int)Math.Floor(easting % 100000);
            int n = (int)Math.Floor(northing % 100000);
            return $"{zone}{band} {col}{row} {e:00000} {n:00000}";
        }

        /// <summary>
        /// v0.9.33: UTM (zone, easting, "signed" northing: negative south of the equator, i.e. northing - 10,000,000)
        /// back to WGS84 lat/lon (Snyder's inverse transverse Mercator). Signed northings let grid lines run
        /// across the equator without a jump.
        /// </summary>
        public static void FromUtm(int zone, double easting, double signedNorthing, out double lat, out double lon)
        {
            const double a = 6378137.0, f = 1 / 298.257223563, k0 = 0.9996;
            double e2 = f * (2 - f), ep2 = e2 / (1 - e2);
            double lon0 = (zone - 1) * 6 - 180 + 3;
            double x = easting - 500000, y = signedNorthing;
            double e4 = e2 * e2, e6 = e4 * e2;
            double mu = y / k0 / (a * (1 - e2 / 4 - 3 * e4 / 64 - 5 * e6 / 256));
            double se = Math.Sqrt(1 - e2), e1 = (1 - se) / (1 + se);
            double phi1 = mu + (3 * e1 / 2 - 27 * Math.Pow(e1, 3) / 32) * Math.Sin(2 * mu)
                + (21 * e1 * e1 / 16 - 55 * Math.Pow(e1, 4) / 32) * Math.Sin(4 * mu)
                + (151 * Math.Pow(e1, 3) / 96) * Math.Sin(6 * mu)
                + (1097 * Math.Pow(e1, 4) / 512) * Math.Sin(8 * mu);
            double sin = Math.Sin(phi1), cos = Math.Cos(phi1), tan = Math.Tan(phi1);
            double N1 = a / Math.Sqrt(1 - e2 * sin * sin);
            double T1 = tan * tan, C1 = ep2 * cos * cos;
            double R1 = a * (1 - e2) / Math.Pow(1 - e2 * sin * sin, 1.5);
            double D = x / (N1 * k0);
            double phi = phi1 - (N1 * tan / R1) * (D * D / 2 - (5 + 3 * T1 + 10 * C1 - 4 * C1 * C1 - 9 * ep2) * Math.Pow(D, 4) / 24
                + (61 + 90 * T1 + 298 * C1 + 45 * T1 * T1 - 252 * ep2 - 3 * C1 * C1) * Math.Pow(D, 6) / 720);
            double lam = (D - (1 + 2 * T1 + C1) * Math.Pow(D, 3) / 6
                + (5 - 2 * C1 + 28 * T1 - 3 * C1 * C1 + 8 * ep2 + 24 * T1 * T1) * Math.Pow(D, 5) / 120) / cos;
            lat = phi * 180 / Math.PI;
            lon = lon0 + lam * 180 / Math.PI;
        }

        /// <summary>The UTM zone MGRS uses at a point (with the Norway and Svalbard exceptions).</summary>
        public static int ZoneOf(double lat, double lon)
        {
            lon = ((lon + 180) % 360 + 360) % 360 - 180;
            int zone = (int)Math.Floor((lon + 180) / 6) + 1;
            if (zone > 60) zone = 60;
            if (lat >= 56 && lat < 64 && lon >= 3 && lon < 12) zone = 32;
            if (lat >= 72 && lat < 84)
            {
                if (lon >= 0 && lon < 9) zone = 31;
                else if (lon >= 9 && lon < 21) zone = 33;
                else if (lon >= 21 && lon < 33) zone = 35;
                else if (lon >= 33 && lon < 42) zone = 37;
            }
            return zone;
        }

        /// <summary>The two 100 km square letters for a zone and its easting / signed northing.</summary>
        public static string SquareId(int zone, double easting, double signedNorthing)
        {
            int set = zone % 6; if (set == 0) set = 6;
            int e100k = (int)Math.Floor(easting / 100000);
            if (e100k < 1 || e100k > 8) return "";
            double n = signedNorthing < 0 ? signedNorthing + 10000000 : signedNorthing;
            int n100k = (int)Math.Floor(n / 100000) % 20;
            int offset = (set % 2 == 0) ? 5 : 0;
            return "" + ColSets[(set - 1) % 3][e100k - 1] + RowLetters[(n100k + offset) % 20];
        }

        /// <summary>
        /// Easting and signed northing of a 100 km square's south-west corner in a zone, from its letters; the
        /// row letters repeat every 2,000 km, so the cycle nearest refNorthing is taken. False when the column
        /// letter isn't used in this zone.
        /// </summary>
        public static bool SquareOrigin(int zone, char col, char row, double refNorthing, out double e0, out double n0)
        {
            e0 = n0 = 0;
            int set = zone % 6; if (set == 0) set = 6;
            int ci = ColSets[(set - 1) % 3].IndexOf(char.ToUpperInvariant(col));
            int ri = RowLetters.IndexOf(char.ToUpperInvariant(row));
            if (ci < 0 || ri < 0) return false;
            int offset = (set % 2 == 0) ? 5 : 0;
            int n100k = ((ri - offset) % 20 + 20) % 20;
            e0 = (ci + 1) * 100000.0;
            double baseN = n100k * 100000.0;      // within one 2,000 km cycle, counted from the equator
            n0 = baseN + 2000000.0 * Math.Round((refNorthing - baseN - 50000) / 2000000.0);
            return true;
        }

        /// <summary>Signed northing of the middle of a latitude band (C..X), at the zone's central meridian.</summary>
        public static double BandMidNorthing(char band, int zone)
        {
            int i = Bands.IndexOf(char.ToUpperInvariant(band));
            if (i < 0) return double.NaN;
            double lat = -80 + i * 8 + (i == 20 ? 6 : 4);    // X is 72..84
            ToUtm(lat, (zone - 1) * 6 - 180 + 3, zone, out _, out double n);
            return lat < 0 ? n - 10000000 : n;
        }

        public static bool IsBand(char c) => c != 'I' && c != 'O' && Bands.IndexOf(char.ToUpperInvariant(c)) >= 0;

        public static void ToUtm(double lat, double lon, int zone, out double easting, out double northing)
        {
            const double a = 6378137.0, f = 1 / 298.257223563, k0 = 0.9996;
            double e2 = f * (2 - f), ep2 = e2 / (1 - e2);
            double lon0 = (zone - 1) * 6 - 180 + 3;
            double phi = lat * Math.PI / 180, lam = (lon - lon0) * Math.PI / 180;
            double sin = Math.Sin(phi), cos = Math.Cos(phi), tan = Math.Tan(phi);
            double N = a / Math.Sqrt(1 - e2 * sin * sin);
            double T = tan * tan, C = ep2 * cos * cos, A = cos * lam;
            double e4 = e2 * e2, e6 = e4 * e2;
            double M = a * ((1 - e2 / 4 - 3 * e4 / 64 - 5 * e6 / 256) * phi
                - (3 * e2 / 8 + 3 * e4 / 32 + 45 * e6 / 1024) * Math.Sin(2 * phi)
                + (15 * e4 / 256 + 45 * e6 / 1024) * Math.Sin(4 * phi)
                - (35 * e6 / 3072) * Math.Sin(6 * phi));
            easting = k0 * N * (A + (1 - T + C) * Math.Pow(A, 3) / 6
                + (5 - 18 * T + T * T + 72 * C - 58 * ep2) * Math.Pow(A, 5) / 120) + 500000;
            northing = k0 * (M + N * tan * (A * A / 2 + (5 - T + 9 * C + 4 * C * C) * Math.Pow(A, 4) / 24
                + (61 - 58 * T + T * T + 600 * C - 330 * ep2) * Math.Pow(A, 6) / 720));
            if (lat < 0) northing += 10000000;
        }
    }
}
