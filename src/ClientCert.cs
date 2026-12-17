using System;
using System.IO;
using System.Net;
using System.Security.Cryptography.X509Certificates;

namespace ArmaTakMap
{
    /// <summary>
    /// The TABTAK client certificate (Rob, v0.9.10). Map servers that ask for one (tiles.clearedhot.ca:8448, the
    /// DCS-derived maps) get it; servers that don't ask never see it. It is built into the EXE; a
    /// tabtak-client.p12 next to the EXE replaces it (a new certificate without a new release).
    /// </summary>
    public static class ClientCert
    {
        const string Password = "tabtak";
        static X509Certificate2 _cert;
        static bool _loaded;
        static readonly object _lock = new object();

        /// <summary>Where it came from: "built in", the override file's path, or why there is none.</summary>
        public static string Source { get; private set; } = "";

        public static X509Certificate2 Get()
        {
            lock (_lock)
            {
                if (_loaded) return _cert;
                _loaded = true;
                try
                {
                    byte[] p12 = null;
                    string file = Path.Combine(Settings.ExeDir, "tabtak-client.p12");
                    if (File.Exists(file)) { p12 = File.ReadAllBytes(file); Source = file; }
                    else { p12 = ReadResource(); Source = "built in"; }
                    if (p12 == null) { Source = "none"; return null; }
                    // UserKeySet, not EphemeralKeySet: Windows TLS (SChannel) cannot sign with an ephemeral key.
                    // Nothing is added to the certificate store; the temporary key goes when TABTAK closes.
                    _cert = new X509Certificate2(p12, Password, X509KeyStorageFlags.UserKeySet);
                }
                catch (Exception ex) { _cert = null; Source = "unreadable: " + ex.Message; }
                return _cert;
            }
        }

        static byte[] ReadResource()
        {
            using (var s = typeof(ClientCert).Assembly.GetManifestResourceStream("ArmaTakMap.tabtak-client.p12"))
            {
                if (s == null) return null;
                var ms = new MemoryStream(); s.CopyTo(ms); return ms.ToArray();
            }
        }

        /// <summary>Offers the certificate on an https request (sent only if the server asks for one).</summary>
        public static void Attach(HttpWebRequest req)
        {
            if (req == null || !string.Equals(req.RequestUri.Scheme, "https", StringComparison.OrdinalIgnoreCase)) return;
            var c = Get();
            if (c != null) req.ClientCertificates.Add(c);
        }

        public static string Describe()
        {
            var c = Get();
            return c == null ? "No client certificate (" + Source + ")."
                : "Client certificate " + c.GetNameInfo(X509NameType.SimpleName, false) + ", valid to " + c.NotAfter.ToString("yyyy-MM-dd") + " (" + Source + ").";
        }
    }
}
