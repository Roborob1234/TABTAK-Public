using System;
using System.Threading;
using System.Windows.Forms;

namespace ArmaTakMap
{
    /// <summary>What every start does before the window opens. It never touches Field Tablet entries:
    /// those are written only on request (Add to Field Tablet, or --register).</summary>
    public static class Startup
    {
        public static string BeforeWindow() { var note = Settings.MigrateFromOldName(); BuiltInMaps.Install(); return note; }
    }

    static class Program
    {
        const string MutexName = "TABTAK.SingleInstance";
        const string WakeName = "TABTAK.Wake";

        [STAThread]
        static int Main(string[] args)
        {
            Startup.BeforeWindow();
            var settings = Settings.Load();
            for (int i = 0; i < args.Length; i++)
            {
                string a = args[i].ToLowerInvariant();
                if (a == "--register")
                {
                    try { Console.WriteLine(FieldTablet.Register()); return 0; }
                    catch (Exception ex) { Console.Error.WriteLine(ex.Message); return 1; }
                }
                if (a == "--bench") return Bench.Cli(settings);
                if (a == "--self-port" && i + 1 < args.Length && int.TryParse(args[++i], out int sp)) settings.SelfPort = sp;
                else if (a == "--team-port" && i + 1 < args.Length && int.TryParse(args[++i], out int tp)) settings.TeamPort = tp;
                else if (a == "--imagery" && i + 1 < args.Length) settings.Imagery = args[++i];
                else if (a == "--elevation" && i + 1 < args.Length) settings.Elevation = args[++i];
            }

            // One copy owns the UDP ports. A second launch (e.g. from the tablet) wakes the first instead.
            using (var mutex = new Mutex(true, MutexName, out bool first))
            using (var wake = new EventWaitHandle(false, EventResetMode.AutoReset, WakeName))
            {
                if (!first) { wake.Set(); return 0; }
                // v0.9.24: the log file (logs\tabtak.log; the last run's is kept as tabtak.1.log). Report a bug attaches both.
                AppLog.Start();
                AppLog.Info("Program " + System.Reflection.Assembly.GetExecutingAssembly().Location + (args.Length > 0 ? ", arguments: " + string.Join(" ", args) : ""));

                // v0.9.24: an error that would close TABTAK is written to last-crash.txt, and the next start offers a bug report.
                // An error on the window's thread no longer shows .NET's error box: TABTAK keeps running and offers the report.
                AppDomain.CurrentDomain.UnhandledException += (o, e) => { if (e.ExceptionObject is Exception ex) AppLog.Crash(ex); };
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                // Tablet entries are only written on request (Add to Field Tablet or --register), never at start.
                var form = new MainForm(settings);
                form.StartupNote = Settings.TakeStartupNote();
                Application.ThreadException += (o, e) => form.OnAppError(e.Exception);
                var waiter = new Thread(() =>
                {
                    while (wake.WaitOne())
                    {
                        try { form.BeginInvoke((Action)form.BringToFront2); } catch { return; }
                    }
                }) { IsBackground = true };
                waiter.Start();
                Application.Run(form);
                AppLog.Stop();
                return 0;
            }
        }
    }
}
