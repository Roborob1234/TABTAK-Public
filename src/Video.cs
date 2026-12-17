using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security;
using System.Xml.Linq;

namespace ArmaTakMap
{
    /// <summary>
    /// A video feed riding on a CoT item (Rob, v0.9.35: "ensure the pilot's stream is attached to their CoT icon"):
    /// ATAK's &lt;__video&gt;&lt;ConnectionEntry protocol address port path alias/&gt;&lt;/__video&gt; or the older
    /// &lt;__video url="..."/&gt;. ArmaTAK puts a pilot's TGP stream on their aircraft this way (and UAV feeds).
    /// TABTAK has no video panel yet: the item's page shows the address and opens it in an external player.
    /// </summary>
    public class VideoFeed
    {
        public string Protocol = "", Address = "", Port = "", Path = "", Alias = "";

        /// <summary>Schemes TABTAK will hand to a player. Anything else (file:, a program path ...) is never opened.</summary>
        public static readonly string[] Schemes = { "rtsp", "rtsps", "rtmp", "rtmps", "srt", "udp", "rtp", "http", "https" };

        /// <summary>The stream's address, e.g. rtsp://map.clearedhot.ca:8554/8d8e30cb.</summary>
        public string Url
        {
            get
            {
                string path = Path ?? "";
                if (path.Length > 0 && !path.StartsWith("/") && !path.StartsWith("?")) path = "/" + path;
                string port = string.IsNullOrEmpty(Port) || Port == "-1" ? "" : ":" + Port;
                return Protocol + "://" + Address + port + path;
            }
        }

        /// <summary>The feed from a &lt;detail&gt;, or null when there is none or it isn't a stream address TABTAK would open.</summary>
        public static VideoFeed FromDetail(XElement det)
        {
            var v = det?.Element("__video");
            if (v == null) return null;
            var ce = v.Element("ConnectionEntry");
            VideoFeed f = null;
            if (ce != null)
            {
                f = new VideoFeed
                {
                    Protocol = ((string)ce.Attribute("protocol") ?? "").Trim().ToLowerInvariant(),
                    Address = ((string)ce.Attribute("address") ?? "").Trim(),
                    Port = ((string)ce.Attribute("port") ?? "").Trim(),
                    Path = ((string)ce.Attribute("path") ?? "").Trim(),
                    Alias = ((string)ce.Attribute("alias") ?? "").Trim(),
                };
                // ATAK writes "raw" for a plain UDP stream.
                if (f.Protocol == "raw") f.Protocol = "udp";
            }
            else
            {
                string url = ((string)v.Attribute("url") ?? "").Trim();
                if (url.Length == 0) return null;
                f = Parse(url);
                if (f == null) return null;
            }
            if (f.Alias.Length > 120) f.Alias = f.Alias.Substring(0, 120);
            return IsSafe(f) ? f : null;
        }

        /// <summary>Splits protocol://[user@]host[:port][/path]. Null when it isn't that shape.</summary>
        public static VideoFeed Parse(string url)
        {
            url = (url ?? "").Trim();
            int sep = url.IndexOf("://", StringComparison.Ordinal);
            if (sep <= 0) return null;
            string protocol = url.Substring(0, sep).ToLowerInvariant();
            string rest = url.Substring(sep + 3);
            int slash = rest.IndexOfAny(new[] { '/', '?' });
            string authority = slash < 0 ? rest : rest.Substring(0, slash);
            string path = slash < 0 ? "" : rest.Substring(slash);
            int at = authority.LastIndexOf('@');
            if (at >= 0) authority = authority.Substring(at + 1);
            string host = authority, port = "";
            int colon = authority.LastIndexOf(':');
            if (colon > 0 && !authority.EndsWith("]")) { host = authority.Substring(0, colon); port = authority.Substring(colon + 1); }
            return new VideoFeed { Protocol = protocol, Address = host, Port = port, Path = path };
        }

        /// <summary>
        /// Only network stream addresses: a known scheme, a host name or IP, a numeric port, and a path without spaces,
        /// quotes or control characters (security: the address goes to another program, and comes from the network).
        /// </summary>
        public static bool IsSafe(VideoFeed f)
        {
            if (f == null || Array.IndexOf(Schemes, f.Protocol) < 0) return false;
            if (f.Address.Length == 0 || f.Address.Length > 253) return false;
            foreach (char c in f.Address)
                if (!(char.IsLetterOrDigit(c) && c < 128) && c != '.' && c != '-' && c != '_' && c != ':' && c != '[' && c != ']') return false;
            if (f.Port.Length > 0 && f.Port != "-1" && (!int.TryParse(f.Port, NumberStyles.None, CultureInfo.InvariantCulture, out int p) || p < 1 || p > 65535)) return false;
            if (f.Path.Length > 400) return false;
            foreach (char c in f.Path)
                if (c <= ' ' || c >= 127 || c == '"' || c == '\'' || c == '<' || c == '>' || c == '\\' || c == '`' || c == '^' || c == '|') return false;
            return true;
        }

        /// <summary>ATAK's &lt;__video&gt; for our own PLI (when ArmaTAK gave us one).</summary>
        public string ToDetailXml(string uid, string alias)
        {
            string X(string s) => SecurityElement.Escape(s ?? "");
            return $"<__video><ConnectionEntry protocol=\"{X(Protocol)}\" path=\"{X(Path)}\" address=\"{X(Address)}\" port=\"{X(string.IsNullOrEmpty(Port) ? "-1" : Port)}\" uid=\"{X(uid)}\" alias=\"{X(alias)}\" roverPort=\"-1\" rtspReliable=\"0\" ignoreEmbeddedKLV=\"False\" networkTimeout=\"0\" bufferTime=\"-1\"/></__video>";
        }

        /// <summary>
        /// Players looked for, in order: the VideoPlayer setting, VLC, ffplay (beside TABTAK.exe or on PATH).
        /// Null when none is found (then Windows' own handler for the scheme is tried).
        /// </summary>
        public static string FindPlayer(string setting)
        {
            var candidates = new List<string>();
            if (!string.IsNullOrWhiteSpace(setting)) candidates.Add(Environment.ExpandEnvironmentVariables(setting.Trim().Trim('"')));
            foreach (var env in new[] { "ProgramFiles", "ProgramFiles(x86)", "ProgramW6432" })
            {
                string pf = Environment.GetEnvironmentVariable(env);
                if (!string.IsNullOrEmpty(pf)) candidates.Add(System.IO.Path.Combine(pf, "VideoLAN", "VLC", "vlc.exe"));
            }
            candidates.Add(System.IO.Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "ffplay.exe"));
            foreach (var dir in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(System.IO.Path.PathSeparator))
            {
                if (dir.Trim().Length == 0) continue;
                try { candidates.Add(System.IO.Path.Combine(dir.Trim(), "vlc.exe")); candidates.Add(System.IO.Path.Combine(dir.Trim(), "ffplay.exe")); } catch { }
            }
            return candidates.FirstOrDefault(c => { try { return File.Exists(c); } catch { return false; } });
        }

        /// <summary>The player's arguments for this stream (quoted; the URL is already checked by IsSafe).</summary>
        public static string PlayerArgs(string player, VideoFeed f, string title)
        {
            string file = (player ?? "").Substring((player ?? "").LastIndexOfAny(new[] { '\\', '/' }) + 1);
            string name = System.IO.Path.GetFileNameWithoutExtension(file).ToLowerInvariant();
            string t = new string((title ?? "").Where(c => c >= ' ' && c != '"' && c != '\\').ToArray());
            if (name == "ffplay")
                return (f.Protocol == "rtsp" ? "-rtsp_transport tcp " : "") + "-fflags nobuffer -window_title \"" + t + "\" \"" + f.Url + "\"";
            if (name == "vlc")
                return (f.Protocol == "rtsp" ? "--rtsp-tcp " : "") + "--network-caching=300 --meta-title=\"" + t + "\" \"" + f.Url + "\"";
            return "\"" + f.Url + "\"";
        }

        /// <summary>Opens the stream in an external player. Returns a sentence for the user.</summary>
        public static string Open(VideoFeed f, string playerSetting, string title)
        {
            if (!IsSafe(f)) return "That video address can't be opened.";
            string player = FindPlayer(playerSetting);
            try
            {
                if (player != null)
                {
                    Process.Start(new ProcessStartInfo(player, PlayerArgs(player, f, title)) { UseShellExecute = false });
                    return "Opening " + f.Url + " in " + System.IO.Path.GetFileNameWithoutExtension(player) + ".";
                }
                Process.Start(new ProcessStartInfo(f.Url) { UseShellExecute = true });
                return "Opening " + f.Url + ".";
            }
            catch (Exception ex)
            {
                AppLog.Add("Video: could not open " + f.Url + ": " + ex.Message);
                return "No video player found. Install VLC (videolan.org) or set VideoPlayer= in settings.ini, or copy the address into your player.";
            }
        }
    }
}
