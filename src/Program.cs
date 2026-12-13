using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Windows.Forms;

namespace SpaceSweep
{
    static class Program
    {
        static MainForm form;

        [STAThread]
        static int Main(string[] args)
        {
            try { Native.SetProcessDPIAware(); } catch { }
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);

            string shotDir = Arg(args, "--shot");
            bool silent = args.Contains("--silent");

            // Update helper: this is the NEW exe, replacing the old one once it has closed.
            if (args.Contains("--apply-update"))
            {
                int pid;
                int.TryParse(Arg(args, "--pid"), out pid);
                return Updater.ApplyUpdate(pid, Arg(args, "--target"), args.Contains("--relaunch"));
            }
            if (args.Contains("--install"))
            {
                try
                {
                    string exe = Updater.Install(args.Contains("--desktop"));
                    if (!silent) MessageBox.Show("SpaceSweep is installed:\n\n" + exe, "SpaceSweep");
                    return 0;
                }
                catch (Exception ex)
                {
                    if (!silent) MessageBox.Show("Installing failed:\n\n" + ex.Message, "SpaceSweep");
                    return 1;
                }
            }
            if (args.Contains("--uninstall"))
            {
                if (!silent && MessageBox.Show("Remove SpaceSweep from this PC?\n\nIts settings and Start menu shortcut are removed too. Nothing it scanned is touched.",
                        "SpaceSweep", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return 1;
                // Close other running copies of the installed SpaceSweep.
                int me = Process.GetCurrentProcess().Id;
                foreach (var p in Process.GetProcessesByName("SpaceSweep"))
                {
                    try
                    {
                        if (p.Id != me && string.Equals(Locks.ExePath(p.Id), Updater.InstalledExe, StringComparison.OrdinalIgnoreCase))
                        {
                            p.CloseMainWindow();
                            if (!p.WaitForExit(3000)) p.Kill();
                        }
                    }
                    catch { }
                }
                Updater.Uninstall();
                if (!silent) MessageBox.Show("SpaceSweep was removed.", "SpaceSweep");
                return 0;
            }

            Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
            Application.ThreadException += (o, e) => OnError(e.Exception, shotDir);
            AppDomain.CurrentDomain.UnhandledException += (o, e) => OnError(e.ExceptionObject as Exception, shotDir);

            form = new MainForm(shotDir);
            Application.Run(form);
            return 0;
        }

        static string Arg(string[] args, string name)
        {
            for (int i = 0; i < args.Length - 1; i++)
                if (args[i] == name) return args[i + 1];
            return null;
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
