using System;
using System.Globalization;
using System.IO;
using System.IO.Compression;

namespace ArmaTakMap
{
    /// <summary>
    /// EGM96 geoid height, for showing CoT heights (HAE, above the WGS84 ellipsoid) as MSL: MSL = HAE - N.
    /// ArmaTAK adds the same EGM96 N (its egm96 crate) when it turns Arma's sea-level heights into HAE, so this
    /// gives back Arma's own height above sea level. Embedded as a 1° grid in decimetres (geoid.bin, deflated),
    /// sampled from that same model; bilinear between grid points is within about a metre in most places.
    /// </summary>
    public static class Geoid
    {
        const int Rows = 181, Cols = 361; // lat 90 .. -90, lon -180 .. 180, 1° steps
        static readonly short[] _grid = Load();

        static short[] Load()
        {
            try
            {
                using (var s = typeof(Geoid).Assembly.GetManifestResourceStream("ArmaTakMap.geoid.bin"))
                using (var z = new DeflateStream(s, CompressionMode.Decompress))
                using (var r = new BinaryReader(z))
                {
                    var g = new short[Rows * Cols];
                    for (int i = 0; i < g.Length; i++) g[i] = r.ReadInt16();
                    return g;
                }
            }
            catch { return null; }
        }

        public static bool Available => _grid != null;

        /// <summary>Geoid height N above the ellipsoid in metres (bilinear), or 0 if the table is missing.</summary>
        public static double Undulation(double lat, double lon)
        {
            if (_grid == null || double.IsNaN(lat) || double.IsNaN(lon)) return 0;
            lon = ((lon + 180) % 360 + 360) % 360 - 180;
            double y = 90 - Math.Max(-90, Math.Min(90, lat)), x = lon + 180;
            int r0 = Math.Min(Rows - 2, (int)Math.Floor(y)), c0 = Math.Min(Cols - 2, (int)Math.Floor(x));
            double fy = y - r0, fx = x - c0;
            double v00 = _grid[r0 * Cols + c0], v01 = _grid[r0 * Cols + c0 + 1];
            double v10 = _grid[(r0 + 1) * Cols + c0], v11 = _grid[(r0 + 1) * Cols + c0 + 1];
            return ((v00 * (1 - fx) + v01 * fx) * (1 - fy) + (v10 * (1 - fx) + v11 * fx) * fy) / 10.0;
        }

        /// <summary>Height above mean sea level in metres for a CoT HAE.</summary>
        public static double MslFromHae(double hae, double lat, double lon) => hae - Undulation(lat, lon);
    }

    /// <summary>Heights are shown in feet (above mean sea level).</summary>
    public static class Units
    {
        public const double FeetPerMetre = 3.280839895;
        public static double Feet(double metres) => metres * FeetPerMetre;
        /// <summary>"1,234 ft" (no reference datum).</summary>
        public static string Ft(double metres) => double.IsNaN(metres) ? "---- ft" : Feet(metres).ToString("#,0", CultureInfo.InvariantCulture) + " ft";
        /// <summary>"1,234 ft MSL".</summary>
        public static string FtMsl(double metresMsl) => Ft(metresMsl) + " MSL";
    }
}
