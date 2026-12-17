using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;

namespace ArmaTakMap
{
    /// <summary>
    /// v0.9.21: the repo's mapsources XMLs (Salkhad Sat/Topo and the four DCS layers) are built into the EXE and written
    /// to UserDir\mapsources on every start, so a tester who copies only TABTAK.exe still lists the DCS layers.
    /// All of a terrain's layers ship together: TABTAK fetches terrains.json for a terrain only when mapsources has no
    /// XML for it, so shipping one Salkhad XML alone would hide the others.
    /// </summary>
    public static class BuiltInMaps
    {
        const string Prefix = "ArmaTakMap.mapsources.";

        public static string[] Names => typeof(BuiltInMaps).Assembly.GetManifestResourceNames()
            .Where(n => n.StartsWith(Prefix, StringComparison.Ordinal) && n.EndsWith(".xml", StringComparison.OrdinalIgnoreCase))
            .Select(n => n.Substring(Prefix.Length)).OrderBy(n => n, StringComparer.OrdinalIgnoreCase).ToArray();

        public static byte[] Read(string fileName)
        {
            using (var s = typeof(BuiltInMaps).Assembly.GetManifestResourceStream(Prefix + fileName))
            {
                if (s == null) return null;
                var ms = new MemoryStream(); s.CopyTo(ms); return ms.ToArray();
            }
        }

        /// <summary>Writes each built-in XML into dir when it is missing or differs. Returns how many files were written.</summary>
        public static int Install(string dir = null)
        {
            int written = 0;
            try
            {
                dir = dir ?? Path.Combine(Settings.UserDir, "mapsources");
                Directory.CreateDirectory(dir);
                foreach (var name in Names)
                {
                    try
                    {
                        var bytes = Read(name);
                        if (bytes == null) continue;
                        string path = Path.Combine(dir, name);
                        if (File.Exists(path) && File.ReadAllBytes(path).SequenceEqual(bytes)) continue;
                        File.WriteAllBytes(path, bytes);
                        written++;
                    }
                    catch { /* a locked or read-only file: keep what is there */ }
                }
            }
            catch { }
            return written;
        }
    }
}
