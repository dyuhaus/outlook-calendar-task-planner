using System;
using System.Threading.Tasks;
using System.Windows;

namespace TaskPlanner.App.Install
{
    /// <summary>Install or upgrade prompt shown when the downloaded exe runs. Framework types only.</summary>
    public partial class InstallWindow : Window
    {
        private readonly string? _installedVersion;
        private bool _busy;

        public InstallWindow()
        {
            InitializeComponent();
            _installedVersion = InstallerCore.InstalledVersion();
            var target = AppInfo.FriendlyPath(AppInfo.InstallDirectory);
            if (_installedVersion == null)
            {
                Body.Text = "Task Planner v" + AppInfo.Version + " will be installed for your Windows account only, in " + target + ".";
            }
            else if (!InstallerCore.IsRegistered())
            {
                // Program files left by an earlier uninstall, with no Settings › Apps entry (Gate 2 log review): an install,
                // not an update. The data is still backed up first, as for an update.
                InstallerLog.Info("install.leftover-found", "version=" + _installedVersion);
                Body.Text = "Task Planner v" + AppInfo.Version + " will be installed for your Windows account only, in " + target
                    + ". Files left there by an earlier uninstall (v" + _installedVersion + ") will be replaced, and your data is backed up first.";
            }
            else
            {
                Heading.Text = "Update Task Planner";
                Title = "Update Task Planner";
                InstallButton.Content = "Update";
                Body.Text = "Version " + _installedVersion + " is installed. This replaces it with v" + AppInfo.Version
                    + " and keeps your settings, data and sign-in. Your data is backed up first.";
                StartAtSignIn.Visibility = Visibility.Collapsed; // keep the existing choice
            }
        }

        public int ExitCode { get; private set; } = 1;

        protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
        {
            // Closing mid-copy would end the process with the program half written.
            e.Cancel = _busy;
            base.OnClosing(e);
        }

        private async void Install_Click(object sender, RoutedEventArgs e)
        {
            _busy = true;
            InstallButton.IsEnabled = false;
            CancelButton.IsEnabled = false;
            StartAtSignIn.IsEnabled = false;
            ShowStatus("Installing...");
            var startAtSignIn = StartAtSignIn.IsChecked == true;
            try
            {
                var stopped = await Task.Run(() => InstallerCore.StopRunningInstance(TimeSpan.FromSeconds(20)));
                if (!stopped)
                {
                    throw new InvalidOperationException("Task Planner is still running. Exit it from its tray icon, then try again.");
                }

                var files = await Task.Run(() => InstallerCore.CopyProgramFiles());
                InstallerLog.Info(_installedVersion == null ? "install.files-written" : "upgrade.files-written",
                    "files=" + files.Count + " from=" + (_installedVersion ?? "-") + " to=" + AppInfo.Version);

                var args = "--finish-install";
                if (_installedVersion != null)
                {
                    args += " --previous-version=" + _installedVersion;
                }

                if (startAtSignIn && StartAtSignIn.Visibility == Visibility.Visible)
                {
                    args += " --start-at-sign-in";
                }

                InstallerCore.LaunchInstalled(args);
                ExitCode = 0;
                _busy = false;
                Close();
            }
            catch (Exception ex)
            {
                _busy = false;
                InstallerLog.Info("install.failed", "error=" + ex.GetType().Name);
                ShowStatus("Installation did not finish: " + ex.Message);
                InstallButton.IsEnabled = true;
                CancelButton.IsEnabled = true;
                StartAtSignIn.IsEnabled = true;
            }
        }

        private void Cancel_Click(object sender, RoutedEventArgs e) => Close();

        private void ShowStatus(string text)
        {
            Status.Text = text;
            Status.Visibility = Visibility.Visible;
        }
    }
}
