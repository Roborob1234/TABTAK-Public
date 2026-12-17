using System;
using System.Reflection;
using System.Windows.Forms;

namespace TabTest
{
    public static class Program
    {
        public static string Version
        {
            get { var v = Assembly.GetExecutingAssembly().GetName().Version; return "v" + v.Major + "." + v.Minor + (v.Build > 0 ? "." + v.Build : ""); }
        }

        [STAThread]
        static void Main()
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.Run(new MainForm());
        }
    }
}
