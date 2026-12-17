using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;

namespace ArmaTakMap
{
    /// <summary>
    /// TABTAK's log (v0.9.24, Rob: "add a log to the app"). Every line goes to
    /// %LOCALAPPDATA%\TABTAK\logs\tabtak.log (the previous run's log is kept as tabtak.1.log; a log that passes
    /// MaxBytes during a run rolls over the same way), and the last 300 lines are also kept in memory.
    /// Report a bug attaches both files. Lines: "2026-12-15 20:01:02.345Z INFO  text". Safe from any thread.
    /// Nothing secret is written: passwords, keys and certificates are never logged.
    /// </summary>
    public static class AppLog
    {
        const int MemoryLines = 300;
        public static long MaxBytes = 2 * 1024 * 1024;
        static readonly LinkedList<string> _lines = new LinkedList<string>();
        static readonly object _lock = new object();
        static StreamWriter _file;
        static string _lastText; static int _repeats;

        public static string Dir { get; private set; }
        public static string FilePath => Dir == null ? null : Path.Combine(Dir, "tabtak.log");
        public static string PreviousPath => Dir == null ? null : Path.Combine(Dir, "tabtak.1.log");
        public static string DefaultDir => Path.Combine(Settings.UserDir, "logs");

        /// <summary>Opens the log file (dir null = DefaultDir), moving the last run's log to tabtak.1.log.
        /// Logging still works in memory if the file can't be opened.</summary>
        public static void Start(string dir = null)
        {
            lock (_lock)
            {
                CloseFile();
                Dir = dir ?? DefaultDir;
                try
                {
                    Directory.CreateDirectory(Dir);
                    Roll();
                }
                catch (Exception ex) { _lines.AddLast(Stamp(DateTime.UtcNow) + " WARN  log file not opened: " + ex.Message); }
            }
            Info(Settings.AppTitle + " log started. Windows " + Environment.OSVersion.VersionString + (Environment.Is64BitOperatingSystem ? " 64-bit" : "")
                 + ", .NET " + Environment.Version + ", " + Environment.ProcessorCount + " CPUs");
        }

        /// <summary>Closes the file (at exit).</summary>
        public static void Stop() { Info("TABTAK closing."); lock (_lock) CloseFile(); }

        static void CloseFile() { try { _file?.Dispose(); } catch { } _file = null; }

        /// <summary>tabtak.log -> tabtak.1.log, then a new tabtak.log. Caller holds the lock.</summary>
        static void Roll()
        {
            CloseFile();
            try
            {
                if (File.Exists(FilePath))
                {
                    if (File.Exists(PreviousPath)) File.Delete(PreviousPath);
                    File.Move(FilePath, PreviousPath);
                }
            }
            catch { }
            _file = new StreamWriter(new FileStream(FilePath, FileMode.Append, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete), new UTF8Encoding(false)) { AutoFlush = true };
        }

        static string Stamp(DateTime t) => t.ToString("yyyy-MM-dd HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture);

        public static void Info(string text) => Write("INFO ", text);
        public static void Warn(string text) => Write("WARN ", text);
        public static void Error(string text, Exception ex = null) => Write("ERROR", ex == null ? text : text + ": " + ex.GetType().Name + ": " + ex.Message);
        /// <summary>Same as Info (kept for older call sites).</summary>
        public static void Add(string text) => Info(text);

        static void Write(string level, string text)
        {
            if (string.IsNullOrEmpty(text)) return;
            text = text.Replace("\r", " ").Replace("\n", " ");
            if (text.Length > 2000) text = text.Substring(0, 2000) + "…";
            lock (_lock)
            {
                // The same line again (e.g. a repeating banner) is counted, not repeated.
                if (level + text == _lastText) { _repeats++; return; }
                if (_repeats > 0) Emit(Stamp(DateTime.UtcNow) + " INFO  (last line repeated " + _repeats + " more times)");
                _lastText = level + text; _repeats = 0;
                Emit(Stamp(DateTime.UtcNow) + " " + level + " " + text);
            }
        }

        static void Emit(string line)
        {
            _lines.AddLast(line);
            while (_lines.Count > MemoryLines) _lines.RemoveFirst();
            if (_file == null) return;
            try
            {
                _file.WriteLine(line);
                if (_file.BaseStream.Length > MaxBytes) Roll();
            }
            catch { CloseFile(); }
        }

        /// <summary>The last lines kept in memory (newest last).</summary>
        public static string[] Lines(int last = MemoryLines) { lock (_lock) return _lines.Skip(Math.Max(0, _lines.Count - last)).ToArray(); }

        public static void Clear() { lock (_lock) { _lines.Clear(); _lastText = null; _repeats = 0; } }

        /// <summary>The log files on disk (this run first, then the previous one), as name and contents.
        /// Read while TABTAK keeps writing: the file is shared for reading.</summary>
        public static List<KeyValuePair<string, byte[]>> ReadFiles()
        {
            var list = new List<KeyValuePair<string, byte[]>>();
            lock (_lock)
            {
                foreach (var p in new[] { FilePath, PreviousPath })
                {
                    try
                    {
                        if (p == null || !File.Exists(p)) continue;
                        using (var fs = new FileStream(p, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                        using (var ms = new MemoryStream()) { fs.CopyTo(ms); list.Add(new KeyValuePair<string, byte[]>(Path.GetFileName(p), ms.ToArray())); }
                    }
                    catch { }
                }
            }
            return list;
        }

        public static string CrashFile => Path.Combine(Settings.UserDir, "last-crash.txt");

        /// <summary>Writes the error and the recent log to last-crash.txt (best effort, never throws).</summary>
        public static void Crash(Exception ex)
        {
            try
            {
                Error("CRASH " + ex);
                Directory.CreateDirectory(Settings.UserDir);
                File.WriteAllText(CrashFile, Settings.AppTitle + " crashed " + DateTime.UtcNow.ToString("yyyy-MM-dd HH:mm:ss'Z'", CultureInfo.InvariantCulture)
                    + "\r\n\r\n" + ex + "\r\n\r\nRecent log:\r\n" + string.Join("\r\n", Lines(80)));
            }
            catch { }
        }

        /// <summary>The crash left by the last run, or null. Read once: the file is renamed so it is offered only once.</summary>
        public static string TakeCrash()
        {
            try
            {
                if (!File.Exists(CrashFile)) return null;
                string text = File.ReadAllText(CrashFile);
                string seen = Path.Combine(Settings.UserDir, "last-crash-reported.txt");
                if (File.Exists(seen)) File.Delete(seen);
                File.Move(CrashFile, seen);
                return text;
            }
            catch { return null; }
        }
    }
}
