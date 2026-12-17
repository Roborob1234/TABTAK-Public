using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace ArmaTakMap
{
    /// <summary>
    /// v0.9.24 (Rob): "Report a bug". The player fills in what happened; TABTAK adds the version, Windows,
    /// what it is connected to, the settings (passwords taken out) and its log files (always), saves it with a picture
    /// of the map as a zip under %LOCALAPPDATA%\TABTAK\bugreports, and opens a ready-filled GitHub issue on
    /// the TABTAK repository (BugReportRepo=). Nothing is sent by TABTAK itself and no key or token is built in:
    /// the player submits the issue in their own browser, signed in to their own GitHub account, and drags the
    /// zip into it. Issues are titled "[Bug] ..." and carry the marker below so a weekly review can find them.
    /// </summary>
    public class BugReport
    {
        public const string Marker = "<!-- tabtak-bug-report v1 -->";
        public const string DefaultRepo = "Roborob1234/TABTAK";
        /// <summary>GitHub refuses very long links; the body in the link is cut to this and the zip has it all.</summary>
        public const int MaxUrlBody = 5500;

        public string Title = "", What = "", Steps = "", Expected = "", Reporter = "";
        public bool IncludeSettings = true, IncludeScreenshot = true;
        /// <summary>The log files (tabtak.log, tabtak.1.log): always put in the zip under logs/.</summary>
        public List<KeyValuePair<string, byte[]>> LogFiles = new List<KeyValuePair<string, byte[]>>();
        public DateTime CreatedUtc = DateTime.UtcNow;
        /// <summary>Lines describing the app's state (connections, map, terrain, contacts): filled by MainForm.</summary>
        public List<string> State = new List<string>();
        public string SettingsText = "";
        public string[] Log = new string[0];
        public string Crash;

        public string IssueTitle => "[Bug] " + (string.IsNullOrWhiteSpace(Title) ? Short(What, 70) : Title.Trim());

        static string Short(string s, int n)
        {
            s = (s ?? "").Trim().Replace("\r", " ").Replace("\n", " ");
            if (s.Length == 0) return "(no description)";
            return s.Length <= n ? s : s.Substring(0, n - 1).TrimEnd() + "…";
        }

        static string Or(string s, string none) => string.IsNullOrWhiteSpace(s) ? none : s.Trim();

        /// <summary>The report as Markdown. full=false leaves out the settings and cuts the log (for the link).</summary>
        public string Markdown(bool full = true)
        {
            var sb = new StringBuilder();
            sb.AppendLine(Marker);
            sb.AppendLine("### What happened");
            sb.AppendLine(Or(What, "_(not filled in)_"));
            sb.AppendLine();
            sb.AppendLine("### Steps to make it happen");
            sb.AppendLine(Or(Steps, "_(not filled in)_"));
            sb.AppendLine();
            sb.AppendLine("### What you expected");
            sb.AppendLine(Or(Expected, "_(not filled in)_"));
            sb.AppendLine();
            sb.AppendLine("### About this report");
            sb.AppendLine("- Reported by: " + Or(Reporter, "(not given)"));
            sb.AppendLine("- Version: " + Settings.AppTitle);
            sb.AppendLine("- When: " + CreatedUtc.ToString("yyyy-MM-dd HH:mm'Z'", CultureInfo.InvariantCulture));
            sb.AppendLine("- Windows: " + Environment.OSVersion.VersionString + (Environment.Is64BitOperatingSystem ? " (64-bit)" : ""));
            foreach (var s in State) sb.AppendLine("- " + s);
            if (IncludeScreenshot) sb.AppendLine("- Screenshot: screenshot.png in the report zip");
            if (LogFiles.Count > 0) sb.AppendLine("- Log files: " + string.Join(", ", LogFiles.Select(f => "logs/" + f.Key + " (" + (f.Value.Length + 1023) / 1024 + " KB)")) + " in the report zip");
            if (!string.IsNullOrEmpty(Crash))
            {
                sb.AppendLine();
                sb.AppendLine("### Crash from the last run");
                sb.AppendLine("```");
                sb.AppendLine(full ? Crash.Trim() : Short(Crash, 1200));
                sb.AppendLine("```");
            }
            if (Log.Length > 0)
            {
                sb.AppendLine();
                sb.AppendLine("### Recent log" + (full ? " (the whole log is in logs/ in the zip)" : " (last lines; the zip has the log files)"));
                sb.AppendLine("```");
                foreach (var l in full ? Log : Log.Skip(Math.Max(0, Log.Length - 25))) sb.AppendLine(l);
                sb.AppendLine("```");
            }
            if (full && IncludeSettings && SettingsText.Length > 0)
            {
                sb.AppendLine();
                sb.AppendLine("### Settings (passwords removed)");
                sb.AppendLine("```ini");
                sb.AppendLine(SettingsText.TrimEnd());
                sb.AppendLine("```");
            }
            if (!full)
            {
                sb.AppendLine();
                sb.AppendLine("_Please drag the report zip (it opened in Explorer) into this box before you submit._");
            }
            return sb.ToString();
        }

        static readonly Regex Secret = new Regex(@"^(\s*[^=#;]*(password|passwd|secret|token|apikey|api_key|privatekey)[^=]*=)(.*)$",
            RegexOptions.IgnoreCase | RegexOptions.Multiline);

        /// <summary>The settings file with every password, secret or token value replaced.</summary>
        public static string Redact(string ini)
            => Secret.Replace(ini ?? "", m => m.Groups[1].Value + (m.Groups[3].Value.Trim().Length > 0 ? "(removed)" : ""));

        /// <summary>A link that opens GitHub's new-issue page with the title and the (short) report filled in.</summary>
        public string IssueUrl(string repo)
        {
            if (!ValidRepo(repo)) repo = DefaultRepo;
            string body = Markdown(false);
            string enc = Uri.EscapeDataString(body);
            // Cut the body (not mid-escape) until the link is short enough.
            while (enc.Length > MaxUrlBody && body.Length > 200)
            {
                body = body.Substring(0, body.Length * 4 / 5) + "\n…(cut, see the zip)";
                enc = Uri.EscapeDataString(body);
            }
            return "https://github.com/" + repo + "/issues/new?labels=bug&title=" + Uri.EscapeDataString(IssueTitle) + "&body=" + enc;
        }

        public static bool ValidRepo(string repo) => repo != null && Regex.IsMatch(repo, @"^[A-Za-z0-9-]{1,39}/[A-Za-z0-9._-]{1,100}$");

        public static string Folder => Path.Combine(Settings.UserDir, "bugreports");

        /// <summary>
        /// Saves report.md (and screenshot.png) as bugreports\TABTAK-bug-&lt;time&gt;.zip and returns its path.
        /// screenshotPng is the map picture as PNG bytes (null = none).
        /// </summary>
        public string Save(byte[] screenshotPng, string folder = null)
        {
            folder = folder ?? Folder;
            Directory.CreateDirectory(folder);
            string name = "TABTAK-bug-" + CreatedUtc.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
            string zip = Path.Combine(folder, name + ".zip");
            for (int i = 2; File.Exists(zip); i++) zip = Path.Combine(folder, name + "-" + i + ".zip");
            using (var fs = File.Create(zip))
            using (var z = new ZipArchive(fs, ZipArchiveMode.Create))
            {
                var md = z.CreateEntry("report.md");
                using (var w = new StreamWriter(md.Open(), new UTF8Encoding(false))) w.Write(Markdown(true));
                foreach (var f in LogFiles)
                {
                    var le = z.CreateEntry("logs/" + f.Key);
                    using (var s = le.Open()) s.Write(f.Value, 0, f.Value.Length);
                }
                if (IncludeScreenshot && screenshotPng != null && screenshotPng.Length > 0)
                {
                    var png = z.CreateEntry("screenshot.png", CompressionLevel.NoCompression);
                    using (var s = png.Open()) s.Write(screenshotPng, 0, screenshotPng.Length);
                }
            }
            AppLog.Add("Bug report saved: " + Path.GetFileName(zip));
            return zip;
        }
    }
}
