using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;

namespace TaskPlanner.App.Install
{
    /// <summary>Settings › Apps › Task Planner › Uninstall (SPEC sections 13 and 14). Framework types only.</summary>
    public partial class UninstallWindow : Window
    {
        public UninstallWindow()
        {
            InitializeComponent();
            DataPath.Text = AppInfo.FriendlyPath(AppInfo.DataRoot) + ". If you keep it, a later install picks it up again.";
        }

        private bool _busy;

        public int ExitCode { get; private set; } = 1;

        private async void Uninstall_Click(object sender, RoutedEventArgs e)
        {
            _busy = true;
            UninstallButton.IsEnabled = false;
            CancelButton.IsEnabled = false;
            DeleteData.IsEnabled = false;
            var deleteData = DeleteData.IsChecked == true;
            Status.Text = "Removing...";
            Status.Visibility = Visibility.Visible;
            try
            {
                if (!await Task.Run(() => InstallerCore.StopRunningInstance(TimeSpan.FromSeconds(20))))
                {
                    throw new InvalidOperationException("Task Planner is still running. Exit it from its tray icon (or Task Manager), then try again.");
                }

                Registration.SetStartAtSignIn(false);
                Registration.RemoveShortcut();

                // Remove the program files from this process; only the running exe is left for later.
                var failed = await Task.Run(() => InstallerCore.DeleteProgramFilesExceptSelf());
                if (failed.Count > 0)
                {
                    // Keep the Settings › Apps entry so uninstall can be run again.
                    throw new InvalidOperationException("Some program files are in use (" + string.Join(", ", failed.Take(3)) + "). Restart Windows and run Uninstall again.");
                }

                Registration.RemoveUninstallEntry();
                if (deleteData)
                {
                    DeleteDataFolder();
                }
                else
                {
                    InstallerLog.Info("uninstall.complete", "dataKept=true");
                }

                var exeRemains = !ScheduleExeRemoval();
                ExitCode = 0;
                _busy = false;
                if (exeRemains)
                {
                    MessageBox.Show(this,
                        "Task Planner is uninstalled, but a Windows policy blocks the helper that removes the last file. Delete this folder by hand:\n\n"
                        + AppInfo.FriendlyPath(AppInfo.InstallDirectory),
                        "Uninstall Task Planner", MessageBoxButton.OK, MessageBoxImage.Information);
                }

                Close();
            }
            catch (Exception ex)
            {
                _busy = false;
                Status.Text = "Uninstall did not finish: " + ex.Message;
                UninstallButton.IsEnabled = true;
                CancelButton.IsEnabled = true;
                DeleteData.IsEnabled = true;
            }
        }

        protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
        {
            e.Cancel = _busy;
            base.OnClosing(e);
        }

        private void Cancel_Click(object sender, RoutedEventArgs e) => Close();

        private static string CheckedFolder(string path, string mustEndWith)
        {
            var full = Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar);
            var localAppData = Path.GetFullPath(AppInfo.LocalAppData).TrimEnd(Path.DirectorySeparatorChar);
            if (!full.StartsWith(localAppData + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
                || !full.EndsWith(Path.DirectorySeparatorChar + mustEndWith, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException("Unexpected folder location; nothing was deleted.");
            }

            return full;
        }

        /// <summary>The data folder holds no open files (each log write closes the file), so it is removed directly.</summary>
        private static void DeleteDataFolder()
        {
            var dataDir = CheckedFolder(AppInfo.DataRoot, "TaskPlanner");
            if (Directory.Exists(dataDir))
            {
                Directory.Delete(dataDir, true);
            }
        }

        /// <summary>
        /// The running exe cannot delete itself, so a hidden cmd.exe removes it and the empty program folder after this
        /// process exits, retrying for up to about 30 seconds. Returns false when a Windows policy disables cmd.exe.
        /// Only the known program folder is ever removed.
        /// </summary>
        private static bool ScheduleExeRemoval()
        {
            var installDir = CheckedFolder(AppInfo.InstallDirectory, Path.Combine("Programs", "TaskPlanner"));
            if (CommandPromptDisabledByPolicy())
            {
                return false;
            }

            var command = "/d /c for /l %i in (1,1,15) do (ping -n 3 127.0.0.1 >nul & rd /s /q \"" + installDir + "\" 2>nul & if not exist \"" + installDir + "\" exit /b 0)";
            try
            {
                Process.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "cmd.exe"), command)
                {
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    WindowStyle = ProcessWindowStyle.Hidden,
                    WorkingDirectory = Path.GetTempPath(),
                });
                return true;
            }
            catch (Exception)
            {
                return false;
            }
        }

        private static bool CommandPromptDisabledByPolicy()
        {
            try
            {
                foreach (var root in new[] { Microsoft.Win32.Registry.CurrentUser, Microsoft.Win32.Registry.LocalMachine })
                {
                    using (var key = root.OpenSubKey(@"Software\Policies\Microsoft\Windows\System"))
                    {
                        if (key?.GetValue("DisableCMD") is int value && value == 1)
                        {
                            return true;
                        }
                    }
                }
            }
            catch (Exception)
            {
            }

            return false;
        }
    }
}
