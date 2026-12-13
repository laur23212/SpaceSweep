using System;
using System.Threading;
using System.Windows.Forms;

namespace SpaceSweep
{
    static class Program
    {
        static MainForm form;

        [STAThread]
        static void Main(string[] args)
        {
            try { Native.SetProcessDPIAware(); } catch { }
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);

            string shotDir = null;
            for (int i = 0; i < args.Length; i++)
                if (args[i] == "--shot" && i + 1 < args.Length) shotDir = args[i + 1];

            Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
            Application.ThreadException += (o, e) => OnError(e.Exception, shotDir);
            AppDomain.CurrentDomain.UnhandledException += (o, e) => OnError(e.ExceptionObject as Exception, shotDir);

            form = new MainForm(shotDir);
            Application.Run(form);
        }

        static void OnError(Exception ex, string shotDir)
        {
            if (form != null) form.LogUnhandled(ex);
            if (shotDir != null) { Environment.Exit(3); return; }
            MessageBox.Show("Something went wrong:\n\n" + (ex != null ? ex.Message : "unknown error") +
                "\n\nSpaceSweep will keep running, but you may want to rescan.", "SpaceSweep",
                MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }
}
