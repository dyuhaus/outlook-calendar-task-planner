using System;
using System.Diagnostics;

namespace TaskPlanner.App.Install
{
    /// <summary>
    /// "TaskPlanner-vX.Y.Z.exe --install-quiet" (v0.3.3, for the automated test run): the same install or update as the
    /// window's Install or Update button, without the window. Asks a running Task Planner to exit, writes the program files,
    /// then has the installed exe back up the data and write the Settings › Apps entry and shortcut ("--finish-only"), and
    /// waits for it. Framework types only. Exit codes: 0 done, 10 still running, 11 the finishing step failed, 12 it timed out, 13 copy failed.
    /// </summary>
    internal static class QuietInstaller
    {
        public static int Run()
        {
            var installed = InstallerCore.InstalledVersion();
            InstallerLog.Info("install.quiet-start", "from=" + (installed ?? "-") + " to=" + AppInfo.Version);
            if (!InstallerCore.StopRunningInstance(TimeSpan.FromSeconds(30)))
            {
                InstallerLog.Info("install.failed", "error=still-running");
                return 10;
            }

            try
            {
                var files = InstallerCore.CopyProgramFiles();
                InstallerLog.Info(installed == null ? "install.files-written" : "upgrade.files-written", "files=" + files.Count + " from=" + (installed ?? "-") + " to=" + AppInfo.Version);
            }
            catch (Exception ex)
            {
                InstallerLog.Info("install.failed", "error=" + ex.GetType().Name);
                return 13;
            }

            var args = "--finish-install --finish-only" + (installed == null ? string.Empty : " --previous-version=" + installed);
            using (var p = Process.Start(new ProcessStartInfo(AppInfo.InstalledExe, args) { UseShellExecute = false, WorkingDirectory = AppInfo.InstallDirectory }))
            {
                if (p == null || !p.WaitForExit(120000))
                {
                    InstallerLog.Info("install.failed", "error=finish-timeout");
                    return 12;
                }

                InstallerLog.Info("install.quiet-done", "code=" + p.ExitCode);
                return p.ExitCode == 0 ? 0 : 11;
            }
        }
    }
}
