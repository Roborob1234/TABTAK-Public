using System;
using System.IO;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;

namespace ArmaTakMap
{
    /// <summary>
    /// v0.9.37 (Rob: "add a checker to TABTAK to confirm it's the latest version"). TABTAK reads a small version file,
    /// latest.json in the root of the TABTAK repository, and says when a newer release is out:
    ///   {"version": "0.9.37", "url": "https://github.com/.../releases", "notes": "What changed"}
    /// A GitHub "latest release" answer (tag_name, html_url, body) is read the same way, so UpdateUrl= can point at
    /// .../releases/latest too. Nothing is downloaded or installed: TABTAK only tells you and opens the page.
    /// The check is https only (http only for this PC, for testing), the answer is capped at 64 KB, and the page it
    /// opens must be https.
    /// </summary>
    public sealed class UpdateInfo
    {
        public string Version = "", Url = "", Notes = "";
    }

    public static class UpdateCheck
    {
        public const string DefaultUrl = "https://raw.githubusercontent.com/Roborob1234/TABTAK-Public/main/latest.json";
        public const string DefaultPage = "https://github.com/Roborob1234/TABTAK-Public/releases";

        /// <summary>Reads a latest.json or a GitHub release answer. Null when it has no usable version.</summary>
        public static UpdateInfo Parse(string json)
        {
            if (string.IsNullOrWhiteSpace(json)) return null;
            string ver = Field(json, "version") ?? Field(json, "tag_name");
            if (ver == null) return null;
            ver = ver.Trim().TrimStart('v', 'V');
            if (ParseVersion(ver) == null) return null;
            var u = new UpdateInfo { Version = ver, Url = Field(json, "url") ?? Field(json, "html_url") ?? "", Notes = Field(json, "notes") ?? Field(json, "body") ?? "" };
            if (!SafePage(u.Url)) u.Url = "";
            if (u.Notes.Length > 500) u.Notes = u.Notes.Substring(0, 500) + "…";
            return u;
        }

        /// <summary>A top-level string field of a small JSON object (enough for these two flat shapes).</summary>
        static string Field(string json, string name)
        {
            var m = Regex.Match(json, "\"" + Regex.Escape(name) + "\"\\s*:\\s*\"((?:[^\"\\\\]|\\\\.)*)\"");
            if (!m.Success) return null;
            try { return Regex.Unescape(m.Groups[1].Value); } catch (ArgumentException) { return m.Groups[1].Value; }
        }

        /// <summary>"0.9.37" -> {0,9,37}; up to four numbers, anything else is null.</summary>
        public static int[] ParseVersion(string v)
        {
            if (string.IsNullOrWhiteSpace(v)) return null;
            var parts = v.Trim().TrimStart('v', 'V').Split('.');
            if (parts.Length < 1 || parts.Length > 4) return null;
            var n = new int[4];
            for (int i = 0; i < parts.Length; i++)
                if (!int.TryParse(parts[i], System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out n[i])) return null;
            return n;
        }

        /// <summary>Below zero when a is older than b, zero when the same, above zero when newer. Unreadable = 0.</summary>
        public static int Compare(string a, string b)
        {
            var x = ParseVersion(a); var y = ParseVersion(b);
            if (x == null || y == null) return 0;
            for (int i = 0; i < 4; i++) if (x[i] != y[i]) return x[i].CompareTo(y[i]);
            return 0;
        }

        public static bool IsNewer(UpdateInfo u, string current) => u != null && Compare(u.Version, current) > 0;

        /// <summary>Only https pages are opened.</summary>
        public static bool SafePage(string url) =>
            Uri.TryCreate(url ?? "", UriKind.Absolute, out var u) && u.Scheme == Uri.UriSchemeHttps;

        /// <summary>The check address is https, or http on this PC (tests).</summary>
        public static bool SafeSource(string url) =>
            Uri.TryCreate(url ?? "", UriKind.Absolute, out var u) && (u.Scheme == Uri.UriSchemeHttps || (u.Scheme == Uri.UriSchemeHttp && u.IsLoopback));

        /// <summary>Fetches and reads the version file. Throws on network errors or a refused address.</summary>
        public static UpdateInfo Fetch(string url)
        {
            if (!SafeSource(url)) throw new InvalidOperationException("the update address must be https");
            ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
            var req = (HttpWebRequest)WebRequest.Create(url);
            req.UserAgent = "TABTAK/" + Settings.AppVersion + " (update check)";
            req.Accept = "application/json";
            req.Timeout = 15000; req.ReadWriteTimeout = 15000;
            using (var resp = req.GetResponse())
            using (var s = resp.GetResponseStream())
            {
                var ms = new MemoryStream(); var buf = new byte[8192]; int n;
                while ((n = s.Read(buf, 0, buf.Length)) > 0)
                {
                    ms.Write(buf, 0, n);
                    if (ms.Length > 64 * 1024) throw new InvalidDataException("the version file is too big");
                }
                var u = Parse(Encoding.UTF8.GetString(ms.ToArray()));
                if (u == null) throw new InvalidDataException("no version in the answer");
                return u;
            }
        }
    }
}
