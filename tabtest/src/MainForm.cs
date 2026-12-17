using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows.Forms;

namespace TabTest
{
    public class MainForm : Form
    {
        readonly AppSettings _s = AppSettings.Load();
        readonly ConcurrentQueue<string> _logQ = new ConcurrentQueue<string>();
        readonly Timer _ui = new Timer { Interval = 200 };

        TextBox _host, _gnss, _cot, _listenPort;
        CheckBox _listen, _nmea, _verbose, _showXml, _stress;
        ComboBox _scenario;
        Label _desc, _status, _listenStatus;
        NumericUpDown _loops, _stressUnits;
        TextBox _speed, _rate, _stressRate;
        Button _start, _stop, _deleteAll, _open, _edit, _saveCopy, _reload, _check, _folder, _clearLog, _saveLog;
        ListBox _log;

        List<ScenarioEntry> _entries = new List<ScenarioEntry>();
        Scenario _current;
        Runner _runner;
        UdpSink _sink;
        ReturnListener _listener;
        Player _lastPlayer;
        long _lastSent; DateTime _lastStat = DateTime.UtcNow; double _msgRate;

        public MainForm()
        {
            Text = "TABTEST " + Program.Version + " - CoT test sender for TABTAK";
            Font = new Font("Segoe UI", 9f);
            ClientSize = new Size(880, 640);
            MinimumSize = new Size(760, 520);
            StartPosition = FormStartPosition.CenterScreen;
            BuildUi();
            LoadSettingsIntoUi();
            RefreshList(_s.Scenario);
            _ui.Tick += (s, e) => UiTick();
            _ui.Start();
            StartListener();
            FormClosing += (s, e) => { StopRun(); _listener?.Dispose(); SaveSettings(); };
        }

        // ---------- layout ----------
        Label L(string text, int x, int y, int w = 0)
        {
            var l = new Label { Text = text, Left = x, Top = y + 3, AutoSize = w == 0 };
            if (w > 0) l.Width = w;
            Controls.Add(l); return l;
        }
        TextBox Tb(int x, int y, int w) { var t = new TextBox { Left = x, Top = y, Width = w }; Controls.Add(t); return t; }
        Button Bt(string text, int x, int y, int w, EventHandler click) { var b = new Button { Text = text, Left = x, Top = y - 1, Width = w, Height = 26 }; b.Click += click; Controls.Add(b); return b; }
        CheckBox Cb(string text, int x, int y) { var c = new CheckBox { Text = text, Left = x, Top = y + 1, AutoSize = true }; Controls.Add(c); return c; }

        void BuildUi()
        {
            int y = 12;
            L("Target address", 12, y); _host = Tb(110, y, 120);
            L("Own position port", 245, y); _gnss = Tb(360, y, 55);
            L("CoT port", 430, y); _cot = Tb(490, y, 55);
            _nmea = Cb("Own position as NMEA (ArmaTAK \"WinTAK\" mode)", 560, y);

            y += 32;
            _listen = Cb("Listen on port", 12, y); _listenPort = Tb(118, y, 55);
            L("for markers and chat that TABTAK sends to ArmaTAK", 180, y);
            _listenStatus = L("", 500, y, 360); _listenStatus.ForeColor = Color.DimGray; _listenStatus.AutoSize = false; _listenStatus.Width = 360;
            _listen.CheckedChanged += (s, e) => StartListener();

            y += 40;
            L("Scenario", 12, y);
            _scenario = new ComboBox { Left = 110, Top = y, Width = 360, DropDownStyle = ComboBoxStyle.DropDownList };
            _scenario.SelectedIndexChanged += (s, e) => LoadSelected(true);
            Controls.Add(_scenario);
            _open = Bt("Open file...", 480, y, 85, (s, e) => OpenFile());
            _edit = Bt("Edit", 570, y, 55, (s, e) => EditSelected());
            _saveCopy = Bt("Save copy...", 630, y, 90, (s, e) => SaveCopy());
            _reload = Bt("Reload", 725, y, 65, (s, e) => RefreshList(Selected?.Path ?? Selected?.Title));
            _folder = Bt("Folder", 795, y, 70, (s, e) => OpenFolder());
            _folder.Anchor = _reload.Anchor = AnchorStyles.Top | AnchorStyles.Left;

            y += 30;
            _desc = new Label { Left = 110, Top = y, Width = 750, Height = 48, ForeColor = Color.DimGray, Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right };
            Controls.Add(_desc);

            y += 54;
            L("Loops", 12, y);
            _loops = new NumericUpDown { Left = 110, Top = y, Width = 60, Minimum = 0, Maximum = 100000 }; Controls.Add(_loops);
            L("(0 = until Stop)", 175, y);
            L("Speed x", 290, y); _speed = Tb(345, y, 45);
            L("Unit updates/s", 405, y); _rate = Tb(505, y, 45);
            _check = Bt("Check script", 570, y, 100, (s, e) => CheckScript());

            y += 32;
            _stress = Cb("Stress: add", 12, y);
            _stressUnits = new NumericUpDown { Left = 110, Top = y, Width = 70, Minimum = 1, Maximum = 20000 }; Controls.Add(_stressUnits);
            L("extra units, each updating", 185, y); _stressRate = Tb(345, y, 45); L("times/s", 395, y);

            y += 38;
            _start = Bt("Start", 12, y, 100, (s, e) => StartRun());
            _start.Font = new Font(Font, FontStyle.Bold);
            _stop = Bt("Stop", 118, y, 80, (s, e) => StopRun());
            _deleteAll = Bt("Delete all from map", 204, y, 140, (s, e) => DeleteAll());
            _status = L("Stopped", 360, y, 500); _status.AutoSize = false; _status.Width = 500; _status.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;

            y += 34;
            _verbose = Cb("Log every message", 12, y);
            _showXml = Cb("Show XML", 150, y);
            _clearLog = Bt("Clear log", 690, y, 80, (s, e) => _log.Items.Clear());
            _saveLog = Bt("Save log...", 775, y, 90, (s, e) => SaveLog());
            _clearLog.Anchor = _saveLog.Anchor = AnchorStyles.Top | AnchorStyles.Right;

            y += 30;
            _log = new ListBox
            {
                Left = 12, Top = y, Width = ClientSize.Width - 24, Height = ClientSize.Height - y - 12,
                Anchor = AnchorStyles.Top | AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right,
                Font = new Font("Consolas", 9f), HorizontalScrollbar = true, IntegralHeight = false,
                SelectionMode = SelectionMode.MultiExtended,
            };
            _log.KeyDown += (s, e) => { if (e.Control && e.KeyCode == Keys.C) CopyLog(); };
            Controls.Add(_log);
            _stop.Enabled = false;
        }

        void LoadSettingsIntoUi()
        {
            _host.Text = _s.Host; _gnss.Text = _s.GnssPort.ToString(); _cot.Text = _s.CotPort.ToString(); _listenPort.Text = _s.ListenPort.ToString();
            _listen.Checked = _s.Listen; _nmea.Checked = _s.Nmea; _verbose.Checked = _s.Verbose; _showXml.Checked = _s.ShowXml;
            _loops.Value = Math.Max(0, Math.Min(100000, _s.Loops));
            _speed.Text = F(_s.Speed); _rate.Text = F(_s.Rate);
            _stress.Checked = _s.Stress; _stressUnits.Value = Math.Max(1, Math.Min(20000, _s.StressUnits)); _stressRate.Text = F(_s.StressRate);
        }

        static string F(double d) => d.ToString("0.##", CultureInfo.InvariantCulture);
        static bool Dbl(TextBox t, out double v) => double.TryParse(t.Text.Trim().Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out v) && v > 0;
        static bool Port(TextBox t, out int p) => int.TryParse(t.Text.Trim(), out p) && p > 0 && p < 65536;

        void SaveSettings()
        {
            _s.Host = _host.Text.Trim();
            if (Port(_gnss, out int g)) _s.GnssPort = g;
            if (Port(_cot, out int c)) _s.CotPort = c;
            if (Port(_listenPort, out int l)) _s.ListenPort = l;
            _s.Listen = _listen.Checked; _s.Nmea = _nmea.Checked; _s.Verbose = _verbose.Checked; _s.ShowXml = _showXml.Checked;
            _s.Loops = (int)_loops.Value;
            if (Dbl(_speed, out double sp)) _s.Speed = sp;
            if (Dbl(_rate, out double r)) _s.Rate = r;
            _s.Stress = _stress.Checked; _s.StressUnits = (int)_stressUnits.Value;
            if (Dbl(_stressRate, out double sr)) _s.StressRate = sr;
            var sel = Selected;
            if (sel != null) _s.Scenario = sel.Path ?? sel.Title;
            _s.Save();
        }

        // ---------- scenarios ----------
        ScenarioEntry Selected => _scenario.SelectedItem as ScenarioEntry;

        void RefreshList(string select)
        {
            _entries = Library.BuiltIns().Concat(Library.Files(_s.Opened)).ToList();
            _scenario.Items.Clear();
            foreach (var e in _entries) _scenario.Items.Add(e);
            int idx = _entries.FindIndex(e => select != null && (string.Equals(e.Path, select, StringComparison.OrdinalIgnoreCase) || (e.BuiltIn && e.Title == select)));
            _scenario.SelectedIndex = _entries.Count == 0 ? -1 : Math.Max(0, idx);
        }

        void LoadSelected(bool setRate)
        {
            var e = Selected;
            if (e == null) return;
            try { _current = e.Load(); }
            catch (Exception ex) { _current = null; _desc.Text = "Can't read: " + ex.Message; return; }
            var sc = _current;
            string where = $"{sc.Origin.Lat.ToString("0.0000", CultureInfo.InvariantCulture)} N {sc.Origin.Lon.ToString("0.0000", CultureInfo.InvariantCulture)} E";
            string summary = $"{sc.Units.Count} moving contacts, {sc.Actions.Count} timed steps, {sc.Length:0} s per loop, around {where}.";
            _desc.Text = (sc.Description.Length > 0 ? sc.Description + "\n" : "") + summary +
                (sc.Ok ? "" : $"  {sc.Errors.Count} error(s): see the log.");
            _desc.ForeColor = sc.Ok ? Color.DimGray : Color.Firebrick;
            if (setRate) _rate.Text = F(sc.Rate);
            _edit.Text = e.BuiltIn ? "View" : "Edit";
            string key = sc.Source + "|" + string.Join("|", sc.Errors.Concat(sc.Warnings));
            if ((!sc.Ok || sc.Warnings.Count > 0) && key != _lastReported) ReportProblems(sc);
            _lastReported = key;
        }
        string _lastReported;

        void ReportProblems(Scenario sc)
        {
            foreach (var er in sc.Errors) Log("ERROR " + er);
            foreach (var w in sc.Warnings) Log("warning " + w);
        }

        void CheckScript()
        {
            LoadSelected(false);
            if (_current == null) return;
            Log($"Checked \"{_current.Name}\": {_current.Errors.Count} error(s), {_current.Warnings.Count} warning(s)");
            if (_current.Ok && _current.Warnings.Count == 0) Log("Script is OK");
            else ReportProblems(_current);
        }

        void OpenFile()
        {
            using (var d = new OpenFileDialog { Filter = "TABTEST scenarios (*.txt)|*.txt|All files|*.*", InitialDirectory = Directory.Exists(Library.ScenarioDir) ? Library.ScenarioDir : Library.ExeDir })
            {
                if (d.ShowDialog(this) != DialogResult.OK) return;
                if (!_s.Opened.Contains(d.FileName)) _s.Opened.Insert(0, d.FileName);
                RefreshList(d.FileName);
            }
        }

        void EditSelected()
        {
            var e = Selected;
            if (e == null) return;
            string path = e.Path;
            if (e.BuiltIn)
            {
                // Built-ins live inside the EXE: show a read-only temp copy. Save copy... makes an editable one.
                path = Path.Combine(Path.GetTempPath(), "TABTEST-" + Library.FileNameOf(e));
                File.WriteAllText(path, e.ReadText(), new UTF8Encoding(false));
                Log("Built-in scenarios can't be changed. Use Save copy... to make one you can edit.");
            }
            try { Process.Start("notepad.exe", "\"" + path + "\""); }
            catch { try { Process.Start(path); } catch (Exception ex) { Log("Can't open an editor: " + ex.Message); } }
        }

        void SaveCopy()
        {
            var e = Selected;
            if (e == null) return;
            Directory.CreateDirectory(Library.ScenarioDir);
            using (var d = new SaveFileDialog { Filter = "TABTEST scenarios (*.txt)|*.txt", InitialDirectory = Library.ScenarioDir, FileName = "my-" + Library.FileNameOf(e).Replace("my-", "") })
            {
                if (d.ShowDialog(this) != DialogResult.OK) return;
                File.WriteAllText(d.FileName, e.ReadText(), new UTF8Encoding(false));
                if (!d.FileName.StartsWith(Library.ScenarioDir, StringComparison.OrdinalIgnoreCase) && !_s.Opened.Contains(d.FileName)) _s.Opened.Insert(0, d.FileName);
                RefreshList(d.FileName);
                Log("Saved " + d.FileName + ". Click Edit to change it, then Reload.");
            }
        }

        void OpenFolder()
        {
            Directory.CreateDirectory(Library.ScenarioDir);
            try { Process.Start("explorer.exe", "\"" + Library.ScenarioDir + "\""); } catch (Exception ex) { Log(ex.Message); }
        }

        // ---------- running ----------
        void StartRun()
        {
            if (_runner != null && _runner.Running) return;
            LoadSelected(false);
            if (_current == null) { Log("Pick a scenario first"); return; }
            if (!_current.Ok) { Log("The script has errors, so it can't start:"); ReportProblems(_current); return; }
            if (!Port(_gnss, out int g) || !Port(_cot, out int c)) { Log("Ports must be numbers from 1 to 65535"); return; }
            if (!Dbl(_speed, out double speed) || !Dbl(_rate, out double rate)) { Log("Speed and updates/s must be numbers above 0"); return; }
            double sRate = 1; if (_stress.Checked && !Dbl(_stressRate, out sRate)) { Log("Stress updates/s must be a number above 0"); return; }
            try { _sink?.Dispose(); _sink = new UdpSink(_host.Text.Trim(), g, c); }
            catch (Exception ex) { Log("Target address: " + ex.Message); return; }
            _sink.OnSent = (port, what, xml) =>
            {
                if (!_verbose.Checked && !_showXml.Checked) return;
                if (what.StartsWith("stress") && !_verbose.Checked) return;
                _logQ.Enqueue($"  -> {port}  {what}" + (_showXml.Checked ? "\n" + xml : ""));
            };
            var o = new RunOptions
            {
                Loops = (int)_loops.Value, Speed = speed, Rate = rate, SelfAsNmea = _nmea.Checked,
                StressUnits = _stress.Checked ? (int)_stressUnits.Value : 0, StressRate = sRate,
            };
            _runner = new Runner(_current, _sink, o) { Log = s => _logQ.Enqueue(Stamp() + s) };
            _runner.Finished = () => BeginInvoke(new Action(RunEnded));
            _lastPlayer = _runner.Player;
            Log($"Start \"{_current.Name}\" to {_host.Text.Trim()} (own position {g}{(o.SelfAsNmea ? " as NMEA" : "")}, CoT {c}), " +
                $"{(o.Loops == 0 ? "loops until Stop" : o.Loops + " loop(s)")}, speed x{F(speed)}, {F(rate)} updates/s");
            _runner.Start();
            SetRunning(true);
            SaveSettings();
        }

        void StopRun()
        {
            if (_runner == null || !_runner.Running) return;
            _runner.Stop();
            Log("Stopped");
        }

        void RunEnded() { SetRunning(false); }

        void SetRunning(bool on)
        {
            _start.Enabled = !on; _stop.Enabled = on;
            foreach (Control c in new Control[] { _scenario, _host, _gnss, _cot, _nmea, _loops, _speed, _rate, _stress, _stressUnits, _stressRate, _open, _reload })
                c.Enabled = !on;
        }

        void DeleteAll()
        {
            if (_lastPlayer == null) { Log("Nothing sent yet"); return; }
            if (_runner != null && _runner.Running) StopRun();
            int n = _lastPlayer.DeleteEverything();
            Log($"Sent {n} delete(s) for everything this run put on the map");
        }

        // ---------- listener ----------
        void StartListener()
        {
            _listener?.Dispose(); _listener = null;
            if (!_listen.Checked) { _listenStatus.Text = "off"; return; }
            if (!Port(_listenPort, out int p)) { _listenStatus.Text = "bad port"; return; }
            _listener = new ReturnListener
            {
                OnMessage = (sum, raw) => _logQ.Enqueue(Stamp() + "<- from TABTAK: " + sum + (_showXml.Checked ? "\n" + raw : "")),
            };
            _listener.Start(p);
            _listenStatus.Text = _listener.Error ?? $"listening on {p}";
            _listenStatus.ForeColor = _listener.Error != null ? Color.Firebrick : Color.DimGray;
        }

        // ---------- log ----------
        static string Stamp() => DateTime.Now.ToString("HH:mm:ss ", CultureInfo.InvariantCulture);
        void Log(string s) => _logQ.Enqueue(Stamp() + s);

        void UiTick()
        {
            int n = 0;
            if (_log.Items.Count > 0 || !_logQ.IsEmpty) _log.BeginUpdate();
            while (n < 500 && _logQ.TryDequeue(out string line))
            {
                foreach (var part in line.Split('\n')) _log.Items.Add(part);
                n++;
            }
            while (_log.Items.Count > 5000) _log.Items.RemoveAt(0);
            if (n > 0) _log.TopIndex = Math.Max(0, _log.Items.Count - 1);
            _log.EndUpdate();
            if (_listener != null && _listener.Error == null) _listenStatus.Text = $"listening on {_listenPort.Text}: {_listener.Received} received";

            var now = DateTime.UtcNow;
            double dt = (now - _lastStat).TotalSeconds;
            if (_sink != null && dt >= 1)
            {
                long sent = _sink.Sent;
                _msgRate = (sent - _lastSent) / dt; _lastSent = sent; _lastStat = now;
            }
            if (_runner != null && _runner.Running && _current != null)
            {
                _status.Text = $"Running   loop {_runner.Player.Loop}{((int)_loops.Value > 0 ? "/" + _loops.Value : "")}   t = {_runner.ScenarioTime:0.0} / {_current.Length:0} s   " +
                    $"sent {_sink.Sent} ({_msgRate:0.#}/s)" + (_sink.Errors > 0 ? $"   send errors {_sink.Errors}" : "");
            }
            else if (_sink != null) _status.Text = $"Stopped   sent {_sink.Sent}" + (_sink.Errors > 0 ? $", send errors {_sink.Errors} ({_sink.LastError})" : "");
        }

        void CopyLog()
        {
            var sb = new StringBuilder();
            foreach (var i in _log.SelectedItems) sb.AppendLine(i.ToString());
            if (sb.Length > 0) Clipboard.SetText(sb.ToString());
        }

        void SaveLog()
        {
            using (var d = new SaveFileDialog { Filter = "Text (*.txt)|*.txt", FileName = "tabtest-log.txt" })
            {
                if (d.ShowDialog(this) != DialogResult.OK) return;
                File.WriteAllLines(d.FileName, _log.Items.Cast<object>().Select(o => o.ToString()));
            }
        }

        // ---------- for the release check ----------
        public void TestSelect(string titleStart)
        {
            int i = _entries.FindIndex(e => e.Title.StartsWith(titleStart, StringComparison.OrdinalIgnoreCase));
            if (i >= 0) _scenario.SelectedIndex = i;
        }
        public void TestStart() => StartRun();
        public void TestStop() => StopRun();
        public void TestCheck() => CheckScript();
        public void TestSet(string host, int loops, string speed, string rate, bool verbose, bool stress, int stressUnits, string stressRate)
        {
            _host.Text = host; _loops.Value = loops; _speed.Text = speed; _rate.Text = rate; _verbose.Checked = verbose;
            _stress.Checked = stress; _stressUnits.Value = stressUnits; _stressRate.Text = stressRate;
        }
        public void TestSetPorts(int gnss, int cot, int listen) { _gnss.Text = gnss.ToString(); _cot.Text = cot.ToString(); _listenPort.Text = listen.ToString(); StartListener(); }
        public void TestOpen(string path) { if (!_s.Opened.Contains(path)) _s.Opened.Insert(0, path); RefreshList(path); }
        public bool TestRunning => _runner != null && _runner.Running;
        public string TestStatus => _status.Text;
        public string TestDesc => _desc.Text;
        public List<string> TestLog => _log.Items.Cast<object>().Select(o => o.ToString()).ToList();
        public void TestDeleteAll() => DeleteAll();
        public void TestNmea(bool on) => _nmea.Checked = on;
        public void TestShowXml(bool on) => _showXml.Checked = on;
    }
}
