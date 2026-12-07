using System;
using System.Linq;
using System.Runtime.CompilerServices;

namespace TaskPlanner.App
{
    /// <summary>
    /// Entry point. Three modes, chosen before any non-framework assembly is loaded:
    /// run from outside the install folder = install or upgrade (framework code only, because the DLLs are not
    /// beside the downloaded exe yet; "--install-quiet" without the window); "--uninstall" = remove; otherwise the app
    /// itself ("--self-test" runs the automated test run instead of the window, v0.3.3).
    /// </summary>
    internal static class Program
    {
        [STAThread]
        private static int Main(string[] args)
        {
            // Modes for the automated test run (v0.3.3): no window and no message box, only exit codes and files.
            var quiet = args.Any(a => string.Equals(a, "--install-quiet", StringComparison.OrdinalIgnoreCase)
                || string.Equals(a, "--self-test", StringComparison.OrdinalIgnoreCase)
                || string.Equals(a, "--finish-only", StringComparison.OrdinalIgnoreCase));
            try
            {
                if (args.Any(a => string.Equals(a, "--uninstall", StringComparison.OrdinalIgnoreCase)))
                {
                    return RunUninstall();
                }

                if (!AppInfo.RunningFromInstallDirectory)
                {
                    if (args.Any(a => string.Equals(a, "--install-quiet", StringComparison.OrdinalIgnoreCase)))
                    {
                        return Install.QuietInstaller.Run();
                    }

                    return quiet ? 20 : Install.BootstrapInstaller.Run(); // the self-test runs only from the installed exe
                }

                return RunApp(args);
            }
            catch (Exception ex)
            {
                if (quiet)
                {
                    Install.InstallerLog.Info("app.start-failed", "error=" + ex.GetType().Name);
                    return 1;
                }

                System.Windows.MessageBox.Show(
                    "Task Planner could not start.\n\n" + ex.GetType().Name + ": " + ex.Message,
                    AppInfo.ProductName,
                    System.Windows.MessageBoxButton.OK,
                    System.Windows.MessageBoxImage.Error);
                return 1;
            }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static int RunUninstall() => Install.UninstallEntry.Run();

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static int RunApp(string[] args) => AppMain.Run(args);
    }
}
