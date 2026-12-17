using System;

namespace ArmaTakMap
{
    /// <summary>
    /// Magnetic declination, the way DCS World works it out (v0.9.22, Rob: "use the DCS magnetic variations").
    /// DCS ships the NOAA World Magnetic Model coefficient files for every 5-year epoch from 1985 to 2025 in
    /// DCS World\Data\MagVar\COF and uses the one for the mission date, with its secular change. TABTAK carries the
    /// same nine files (NOAA WMM, public domain; byte-for-byte the official coefficients) in Resources/wmm and picks the
    /// model the same way: the newest epoch at or before the date (1985 for earlier dates, 2025 after 2030).
    /// With today's date this is WMM2025, which is what ArmaTAK's world_magnetic_model crate uses, so the 9-line
    /// headings still match ArmaTAK. ATAK-MIL writes 9-line headings (line 2, egress) in degrees magnetic.
    /// </summary>
    public static class Magnetic
    {
        const int NMax = 12;
        const double RefRadiusKm = 6371.2;
        const double WgsA = 6378.137, WgsF = 1 / 298.257223563;
        public static readonly int[] Epochs = { 1985, 1990, 1995, 2000, 2005, 2010, 2015, 2020, 2025 };

        /// <summary>
        /// The date used when a caller gives none: null = now. Set from the MagneticDate setting, e.g. the DCS mission
        /// date, so TABTAK's magnetic bearings match the DCS cockpits.
        /// </summary>
        public static DateTime? ModelDate;

        /// <summary>The date declination is worked out for when none is given.</summary>
        public static DateTime Now => ModelDate ?? DateTime.UtcNow;

        class Model { public int Epoch; public string Name; public double[] G, H, GDot, HDot; }
        static readonly System.Collections.Generic.Dictionary<int, Model> Models = new System.Collections.Generic.Dictionary<int, Model>();

        /// <summary>The WMM epoch DCS would use for a date: the newest one at or before it, 1985..2025.</summary>
        public static int EpochFor(double decimalYear)
        {
            int e = (int)Math.Floor(decimalYear / 5) * 5;
            return Math.Max(Epochs[0], Math.Min(Epochs[Epochs.Length - 1], e));
        }

        /// <summary>The model's name for a date, e.g. "WMM-2025".</summary>
        public static string ModelName(DateTime? when = null) => Load(EpochFor(DecimalYear((when ?? Now).ToUniversalTime()))).Name;

        static Model Load(int epoch)
        {
            lock (Models)
            {
                if (Models.TryGetValue(epoch, out var m)) return m;
                int count = (NMax + 1) * (NMax + 2) / 2 - 1;
                m = new Model { Epoch = epoch, Name = "WMM-" + epoch, G = new double[count], H = new double[count], GDot = new double[count], HDot = new double[count] };
                using (var st = typeof(Magnetic).Assembly.GetManifestResourceStream("ArmaTakMap.wmm.WMM" + epoch + ".COF"))
                using (var rd = new System.IO.StreamReader(st))
                {
                    string line; bool first = true;
                    while ((line = rd.ReadLine()) != null)
                    {
                        var f = line.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
                        if (first) { first = false; if (f.Length > 1) m.Name = f[1]; continue; }
                        if (f.Length < 6 || f[0].StartsWith("9999")) continue;
                        int n = int.Parse(f[0]), mm = int.Parse(f[1]);
                        if (n < 1 || n > NMax || mm > n) continue;
                        int i = n * (n + 1) / 2 - 1 + mm;
                        var inv = System.Globalization.CultureInfo.InvariantCulture;
                        m.G[i] = double.Parse(f[2], inv); m.H[i] = double.Parse(f[3], inv);
                        m.GDot[i] = double.Parse(f[4], inv); m.HDot[i] = double.Parse(f[5], inv);
                    }
                }
                Models[epoch] = m;
                return m;
            }
        }

        /// <summary>Decimal year of a date, e.g. 2026.93.</summary>
        public static double DecimalYear(DateTime utc)
        {
            var start = new DateTime(utc.Year, 1, 1, 0, 0, 0, DateTimeKind.Utc);
            double days = DateTime.IsLeapYear(utc.Year) ? 366 : 365;
            return utc.Year + (utc - start).TotalDays / days;
        }

        /// <summary>Declination in degrees (east positive) at sea level on the given date; 0 if it cannot be worked out.</summary>
        public static double Declination(double lat, double lon, DateTime? when = null)
        {
            if (double.IsNaN(lat) || double.IsNaN(lon) || Math.Abs(lat) > 89.99) return 0;
            double year = DecimalYear((when ?? Now).ToUniversalTime());
            var model = Load(EpochFor(year));
            double t = year - model.Epoch;
            var G = model.G; var H = model.H; var GDot = model.GDot; var HDot = model.HDot;
            double phi = lat * Math.PI / 180, lambda = lon * Math.PI / 180;

            // Geodetic (WGS84, height 0) to geocentric spherical.
            double e2 = WgsF * (2 - WgsF);
            double sinPhi = Math.Sin(phi), cosPhi = Math.Cos(phi);
            double rc = WgsA / Math.Sqrt(1 - e2 * sinPhi * sinPhi);
            double p = rc * cosPhi, z = rc * (1 - e2) * sinPhi;
            double r = Math.Sqrt(p * p + z * z);
            double phiC = Math.Asin(z / r);

            // Schmidt semi-normalised associated Legendre functions of cos(colatitude), and their colatitude derivatives.
            double x = Math.Sin(phiC), s = Math.Cos(phiC);
            var P = new double[NMax + 1, NMax + 1];
            var dP = new double[NMax + 1, NMax + 1];
            P[0, 0] = 1;
            for (int n = 1; n <= NMax; n++)
                for (int m = 0; m <= n; m++)
                {
                    if (m == n) { P[n, m] = s * P[n - 1, m - 1]; dP[n, m] = s * dP[n - 1, m - 1] + x * P[n - 1, m - 1]; }
                    else if (n == 1) { P[n, m] = x * P[n - 1, m]; dP[n, m] = x * dP[n - 1, m] - s * P[n - 1, m]; }
                    else
                    {
                        double k = ((n - 1.0) * (n - 1.0) - m * m) / ((2.0 * n - 1) * (2.0 * n - 3));
                        P[n, m] = x * P[n - 1, m] - k * P[n - 2, m];
                        dP[n, m] = x * dP[n - 1, m] - s * P[n - 1, m] - k * dP[n - 2, m];
                    }
                }
            var S = new double[NMax + 1, NMax + 1];
            S[0, 0] = 1;
            for (int n = 1; n <= NMax; n++)
            {
                S[n, 0] = S[n - 1, 0] * (2.0 * n - 1) / n;
                for (int m = 1; m <= n; m++) S[n, m] = S[n, m - 1] * Math.Sqrt((n - m + 1.0) * (m == 1 ? 2 : 1) / (n + m));
            }

            double bTheta = 0, bPhi = 0, bR = 0;
            int i = 0;
            for (int n = 1; n <= NMax; n++)
            {
                double ar = Math.Pow(RefRadiusKm / r, n + 2);
                for (int m = 0; m <= n; m++, i++)
                {
                    double g = G[i] + t * GDot[i], h = H[i] + t * HDot[i];
                    double cm = Math.Cos(m * lambda), sm = Math.Sin(m * lambda);
                    double pnm = P[n, m] * S[n, m], dpnm = dP[n, m] * S[n, m];
                    bR += (n + 1) * ar * (g * cm + h * sm) * pnm;
                    bTheta -= ar * (g * cm + h * sm) * dpnm;
                    bPhi += ar * m * (g * sm - h * cm) * pnm;
                }
            }
            if (s < 1e-8) return 0;
            bPhi /= s;
            double north = -bTheta, east = bPhi, down = -bR;
            double psi = phiC - phi;
            double X = north * Math.Cos(psi) - down * Math.Sin(psi);
            double d = Math.Atan2(east, X) * 180 / Math.PI;
            return double.IsNaN(d) ? 0 : d;
        }

        /// <summary>A true bearing as degrees magnetic, 0-360 (on the MagneticDate setting's date when none is given).</summary>
        public static double ToMagnetic(double trueBearing, double lat, double lon, DateTime? when = null)
            => ((trueBearing - Declination(lat, lon, when)) % 360 + 360) % 360;
    }
}

namespace ArmaTakMap
{
    /// <summary>
    /// How TABTAK shows bearings and headings (v0.9.22, Rob): true (default, Rob's rule since v0.8.4) or magnetic with the
    /// DCS model (<see cref="Magnetic"/>). Set from the Bearings setting. The 9-line is always magnetic (ATAK-MIL's format).
    /// </summary>
    public static class Bearings
    {
        public static bool UseMagnetic;

        /// <summary>A true bearing at a place as shown: magnetic when the setting says so.</summary>
        public static double Shown(double trueBearing, double lat, double lon)
            => UseMagnetic ? Magnetic.ToMagnetic(trueBearing, lat, lon) : ((trueBearing % 360) + 360) % 360;

        public static string Suffix => UseMagnetic ? "M" : "T";

        /// <summary>"090°T" or "087°M"; "---°" when the bearing is unknown.</summary>
        public static string Format(double trueBearing, double lat, double lon)
        {
            if (double.IsNaN(trueBearing)) return "---°";
            int deg = (int)Math.Round(Shown(trueBearing, lat, lon)) % 360;
            return deg.ToString("000") + "°" + Suffix;
        }

        /// <summary>"4.6° E" style declination at a place on the model date.</summary>
        public static string DeclinationText(double lat, double lon)
        {
            double d = Magnetic.Declination(lat, lon);
            return Math.Abs(d).ToString("0.0", System.Globalization.CultureInfo.InvariantCulture) + "° " + (d >= 0 ? "E" : "W");
        }
    }
}
