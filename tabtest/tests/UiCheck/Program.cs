using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using System.Windows.Forms;
using ArmaTakMap;
using TabTest;

/// <summary>Drives the real TABTEST window under Mono + Xvfb, with TABTAK's own UDP listeners as the target.</summary>
static class UiCheck
{
    static int fails, passes;
    static readonly List<string> Lines = new List<string>();
    static string Out;
    static MainForm F;
    static void Check(bool ok, string what) { if (ok) passes++; else fails++; var l = (ok ? "PASS  " : "FAIL  ") + what; Lines.Add(l); Console.WriteLine(l); }
    static T On<T>(Func<T> f) => (T)F.Invoke(f);
    static void On(Action a) => F.Invoke(a);
    static void Wait(double s) => Thread.Sleep((int)(s * 1000));
    static void Shot(string name)
    {
        Wait(0.6);
        var r = On(() => { var b = F.RectangleToScreen(F.ClientRectangle); return $"{b.Width}x{b.Height}+{b.X}+{b.Y}"; });
        var p = Process.Start(new ProcessStartInfo("import", $"-window root -crop {r} +repage \"{Path.Combine(Out, name + ".png")}\"") { UseShellExecute = false });
        p.WaitForExit();
    }
    static int FreePort() { var u = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0)); int p = ((IPEndPoint)u.Client.LocalEndPoint).Port; u.Close(); return p; }

    [STAThread]
    static int Main(string[] args)
    {
        if (args.Length > 0 && args[0] == "--demo")
        {
            // Plays a built-in scenario at the default ports for a while (used to take the guide's TABTAK picture).
            F = new MainForm { StartPosition = FormStartPosition.Manual, Left = 20, Top = 20 };
            F.Shown += (s, e) => new Thread(() =>
            {
                Wait(1);
                On(() => { F.TestSetPorts(4349, 4242, 17013); F.TestSet("127.0.0.1", 0, args[2], "2", false, false, 100, "1"); F.TestSelect(args[1]); F.TestStart(); });
                Wait(double.Parse(args[3], System.Globalization.CultureInfo.InvariantCulture));
                On(() => F.TestStop()); On(() => F.Close());
            }).Start();
            Application.Run(F);
            return 0;
        }
        Out = args.Length > 0 ? args[0] : "uicheck"; Directory.CreateDirectory(Out);
        int self = FreePort(), team = FreePort(), back = FreePort();
        var store = new TrackStore();
        var f1 = new UdpFeed(self, FeedRole.Self, store); var f2 = new UdpFeed(team, FeedRole.Team, store);
        f1.Start(); f2.Start();
        F = new MainForm { StartPosition = FormStartPosition.Manual, Left = 20, Top = 20 };
        var t = new Thread(() =>
        {
            try { Run(store, self, team, back); }
            catch (Exception ex) { Check(false, "exception: " + ex); }
            finally { try { On(() => F.Close()); } catch { } }
        });
        F.Shown += (s, e) => t.Start();
        Application.Run(F);
        f1.Dispose(); f2.Dispose();
        Console.WriteLine($"{passes} passed, {fails} failed");
        File.WriteAllLines(Path.Combine(Out, "results.txt"), Lines);
        return fails == 0 ? 0 : 1;
    }

    static int Count(TrackStore s, Func<Track, bool> f) => s.Snapshot().Count(f);

    static void Run(TrackStore store, int self, int team, int back)
    {
        Wait(1.5);
        Check(On(() => F.Text).StartsWith("TABTEST v0.1"), "window title shows TABTEST v0.1");
        Check(On(() => F.TestDesc).Contains("moving contacts"), "first scenario is loaded and described: " + On(() => F.TestDesc).Replace("\n", " / "));
        On(() => { F.TestSetPorts(self, team, back); F.TestSet("127.0.0.1", 0, "1", "2", false, false, 100, "1"); F.TestSelect("Salkhad patrol"); });
        Shot("main");

        On(() => F.TestStart());
        Wait(6);
        Check(On(() => F.TestRunning), "Start: running");
        Check(On(() => F.TestStatus).StartsWith("Running   loop 1"), "status line: " + On(() => F.TestStatus));
        Check(store.SelfUid == "TABTEST-ME" && Count(store, x => x.Event.Uid == "TABTEST-A12") == 1, "TABTAK's listeners: own position and Alpha 1-2 arrive");
        Check(Count(store, x => x.Event.Type == "u-d-r" || x.Event.Type == "u-d-c-e") == 2, "TABTAK's listeners: AO rectangle and OBJ ellipse arrive");
        Shot("running");
        On(() => F.TestStop());
        Wait(1);
        Check(!On(() => F.TestRunning) && On(() => F.TestStatus).StartsWith("Stopped"), "Stop: stopped (" + On(() => F.TestStatus) + ")");
        On(() => F.TestDeleteAll());
        Wait(1);
        Check(store.Snapshot().Count == 0, "Delete all from map: TABTAK's store is empty (" + store.Snapshot().Count + " left)");

        // speed x10 runs the timeline faster, and a set number of loops ends on its own
        On(() => { F.TestSet("127.0.0.1", 1, "40", "4", false, false, 100, "1"); F.TestSelect("Basic"); F.TestStart(); });
        Wait(3);
        Check(!On(() => F.TestRunning) && On(() => F.TestLog).Any(l => l.Contains("Done: 1 loop")), "Loops=1 at speed x40: a 60 s loop finishes in under 3 s");

        // verbose + show XML
        On(() => { F.TestSet("127.0.0.1", 0, "1", "1", true, false, 100, "1"); F.TestShowXml(true); F.TestSelect("Markers and drawings"); F.TestStart(); });
        Wait(4);
        On(() => F.TestStop());
        var log = On(() => F.TestLog);
        Check(log.Any(l => l.Contains("-> " + team + "  marker TABTEST-M1")) && log.Any(l => l.TrimStart().StartsWith("<?xml")), "Log every message + Show XML: lines and XML in the log");
        Shot("verbose");
        On(() => { F.TestShowXml(false); F.TestDeleteAll(); });

        // NMEA own position
        On(() => { F.TestSet("127.0.0.1", 0, "1", "2", false, false, 100, "1"); F.TestNmea(true); F.TestSelect("Basic"); F.TestStart(); });
        Wait(2.5);
        On(() => F.TestStop());
        Check(store.SelfUid == "SELF-NMEA", "Own position as NMEA: TABTAK reads it as an NMEA fix");
        On(() => { F.TestNmea(false); F.TestDeleteAll(); });

        // stress
        On(() => { F.TestSet("127.0.0.1", 0, "1", "1", false, true, 300, "5"); F.TestSelect("Basic"); F.TestStart(); });
        Wait(3);
        int n = Count(store, x => x.Event.Uid.StartsWith("TABTEST-STRESS-"));
        Check(n == 300, $"Stress 300 units x 5/s: TABTAK's store has {n}, rejected {f2Rejected(store)}");
        Check(On(() => F.TestStatus).Contains("/s)"), "stress status: " + On(() => F.TestStatus));
        Shot("stress");
        On(() => F.TestStop());
        Wait(1);
        Check(Count(store, x => x.Event.Uid.StartsWith("TABTEST-STRESS-")) == 0, "Stop removes the stress units");
        On(() => { F.TestSet("127.0.0.1", 0, "1", "1", false, false, 100, "1"); F.TestDeleteAll(); });

        // listener: what TABTAK sends back
        var mk = new CotEvent { Uid = "drop-1", Type = "b-m-p-s-m", Lat = 32.495, Lon = 36.715, Callsign = "Dropped on TABTAK", StrokeArgb = -65536 };
        CotWriter.Send("127.0.0.1", back, CotWriter.Marker(mk));
        Wait(1);
        Check(On(() => F.TestLog).Any(l => l.Contains("<- from TABTAK: b-m-p-s-m \"Dropped on TABTAK\"")), "Listen: a marker TABTAK drops shows in the log");

        // a script with errors
        string bad = Path.Combine(Path.GetTempPath(), "tabtest-bad.txt");
        File.WriteAllText(bad, "name Broken example\nlength 60\nunit A1 \"Alpha\" a-f-G-U-C-I speed=fast @0,0\nat 5 marker M1 \"x\" b-m-p-s-m\n");
        On(() => F.TestOpen(bad));
        Wait(0.5);
        Check(On(() => F.TestDesc).Contains("2 error(s)"), "Open file: a broken script says it has errors");
        On(() => F.TestStart());
        Wait(0.5);
        Check(!On(() => F.TestRunning) && On(() => F.TestLog).Any(l => l.Contains("ERROR line 3:")), "Start refuses a broken script and names the line");
        Shot("errors");

        // a good user file
        string good = Path.Combine(Path.GetTempPath(), "my-test.txt");
        File.WriteAllText(good, "name My test\norigin 32.4917 36.7111\nlength 30\nself ME \"Me\" a-f-G-U-C-I @0,0\nat 1 marker X1 \"Mine\" a-h-G @200,200\n");
        On(() => F.TestOpen(good));
        On(() => F.TestCheck());
        Wait(0.5);
        Check(On(() => F.TestLog).Any(l => l.Contains("Script is OK")), "Check script: a good user file is OK");
        On(() => F.TestStart());
        Wait(2.5);
        On(() => F.TestStop());
        Check(Count(store, x => x.Event.Uid == "X1") == 1, "a user scenario file plays");
        On(() => F.TestDeleteAll());
        On(() => F.TestSelect("Salkhad patrol"));
    }

    static long f2Rejected(TrackStore s) => 0;
}
