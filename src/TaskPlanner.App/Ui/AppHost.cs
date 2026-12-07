using System;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Interop;
using TaskPlanner.Core.Views;
using TaskPlanner.Infrastructure.Logging;
using TaskPlanner.Infrastructure.Storage;

namespace TaskPlanner.App.Ui
{
    /// <summary>Owns the WPF application, main window, tray icon, theme and controller.</summary>
    internal sealed class AppHost
    {
        private readonly System.Windows.Application _app;
        private readonly AppPaths _paths;
        private readonly ILog _log;
        private readonly bool _startInBackground;
        private readonly MainViewModel _vm = new MainViewModel();
        private readonly AppController _controller;
        private ThemeManager? _theme;
        private MainWindow? _window;
        private TrayIcon? _tray;
        private readonly InstanceSignals _signals;
        private IntPtr _windowHandle;

        public AppHost(System.Windows.Application app, AppPaths paths, AppSettings settings, TasksFile tasks, ILog log, SensitiveValues sensitive, InstanceSignals signals, bool startInBackground)
        {
            _app = app;
            _signals = signals;
            _paths = paths;
            _log = log;
            _startInBackground = startInBackground;
            _controller = new AppController(paths, settings, tasks, log, sensitive, _vm, () => _windowHandle, Notify, () => _theme?.ActiveTheme ?? "-");
            _controller.WeekReady += (week, snapshot) => _window?.RenderWeek(week, snapshot);
            _app.Startup += OnStartup;
            _app.DispatcherUnhandledException += (s, e) =>
            {
                _log.Exception(LogLevel.Error, "App", "ui.unhandled", e.Exception);
                e.Handled = true;
                System.Windows.MessageBox.Show("Something went wrong. Task Planner keeps running; details are in the log.", AppInfo.ProductName, MessageBoxButton.OK, MessageBoxImage.Warning);
            };
        }

        public bool IsDarkTheme => _theme?.IsDark ?? false;

        /// <summary>Settings › Appearance: one global theme, applied to every window at once and kept across restarts.</summary>
        public void SetTheme(string preference)
        {
            _controller.SaveThemePreference(preference);
            if (_theme != null)
            {
                _theme.Preference = preference;
                _theme.Apply();
            }
        }

        internal AppController Controller => _controller;

        /// <summary>For window actions that fail outside the controller: logged with the action's name.</summary>
        internal void LogFailure(string action, Exception ex) => _log.Exception(LogLevel.Error, "App", "action.failed", ex, LogField.Of("action", action));

        public void AddTask()
        {
            ShowWindow();
            _window?.OpenEditor(_controller.NewTask(), true);
        }

        public void Notify(string title, string text) => _tray?.Notify(title, text);

        public void SyncNow()
        {
            ShowWindow();
            if (!_controller.IsConfigured)
            {
                ShowSetup();
                return;
            }

            Fire(() => _controller.RefreshAsync(true), "sync");
        }

        /// <summary>Sign in by hand: the only action that clears a C11 stop.</summary>
        public void Reconnect()
        {
            ShowWindow();
            if (!_controller.IsConfigured)
            {
                ShowSetup();
                return;
            }

            Fire(() => _controller.ReconnectAsync(), "reconnect");
        }

        public void UseBrowserSignIn()
        {
            ShowWindow();
            if (!_controller.IsConfigured)
            {
                ShowSetup();
                return;
            }

            Fire(() => _controller.UseBrowserSignInAsync(), "use-browser");
        }

        public void SignOut()
        {
            if (_controller.IsConfigured)
            {
                Fire(() => _controller.SignOutAsync(), "sign-out");
            }
        }

        public void Rebind()
        {
            if (!_controller.CanRebind)
            {
                return;
            }

            var answer = System.Windows.MessageBox.Show(_window!,
                "Use the account that is signed in now for Task Planner from now on?\n\nTask Planner will forget the account it was set up with. Choose this only if the signed-in account is the right one.",
                "Use this account instead", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No);
            if (answer == MessageBoxResult.Yes)
            {
                _controller.RebindToCurrentAccount();
            }
        }

        public void ShowSetup()
        {
            ShowWindow();
            var dialog = new FirstRunWindow(_controller.TenantId, _controller.ClientId) { Owner = _window };
            if (dialog.ShowDialog() == true)
            {
                var tenantId = dialog.TenantId;
                var clientId = dialog.ClientId;
                Fire(async () =>
                {
                    await _controller.ConfigureAsync(tenantId, clientId);
                    await _controller.RefreshAsync(true);
                }, "setup");
            }
        }

        public void SetStartAtSignIn(bool enabled)
        {
            try
            {
                _controller.SetStartAtSignIn(enabled);
            }
            catch (Exception ex)
            {
                _log.Exception(LogLevel.Warn, "Settings", "setting.start-at-sign-in-failed", ex);
                _vm.StartAtSignIn = !enabled;
            }
        }

        public void ExportLogs()
        {
            ShowWindow();
            new ExportWindow(_controller.BuildExport(), _log) { Owner = _window }.ShowDialog();
        }

        public void OpenLogsFolder()
        {
            Process.Start(new ProcessStartInfo("explorer.exe", "\"" + _paths.LogsDirectory + "\"") { UseShellExecute = false });
        }

        public void CopyDiagnostics()
        {
            try
            {
                System.Windows.Clipboard.SetText(_controller.DiagnosticsText());
                Notify("Task Planner", "Diagnostics copied to the clipboard.");
            }
            catch (Exception ex)
            {
                _log.Exception(LogLevel.Warn, "App", "clipboard.failed", ex);
            }
        }

        private void OnStartup(object sender, StartupEventArgs e)
        {
            try
            {
                _app.Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri("pack://application:,,,/TaskPlanner;component/Ui/Styles.xaml") });
                _theme = new ThemeManager(_app) { Preference = _controller.ThemePreference };
                _theme.Apply();
                _theme.Changed += (s, a) =>
                {
                    foreach (Window w in _app.Windows)
                    {
                        WindowChrome.Apply(w, _theme.IsDark);
                    }
                };

                System.Windows.Forms.Application.EnableVisualStyles();
                _window = new MainWindow(this, _vm);
                ApplySavedWindowSize(_window);
                _windowHandle = new WindowInteropHelper(_window).EnsureHandle();
                _tray = new TrayIcon(OnUi(ShowWindow), OnUi(SyncNow), OnUi(ExportLogs), OnUi(ShowAbout), OnUi(Exit));
                _signals.Attach(
                    () => _app.Dispatcher.BeginInvoke(new Action(() =>
                    {
                        _log.Info("App", "app.exit-requested", LogField.Of("by", "installer"));
                        Exit();
                    })),
                    () => _app.Dispatcher.BeginInvoke(new Action(ShowWindow)));

                _controller.Start();
                if (!_startInBackground || !_controller.IsConfigured)
                {
                    ShowWindow();
                }
            }
            catch (Exception ex)
            {
                // Without a window or tray icon the app must not linger: log, tell the user, and stop.
                _log.Exception(LogLevel.Fatal, "App", "ui.startup-failed", ex);
                _tray?.Dispose();
                System.Windows.MessageBox.Show("Task Planner could not start its window:\n\n" + ex.GetType().Name + ": " + ex.Message + "\n\nDetails are in the log in " + AppInfo.FriendlyPath(_paths.LogsDirectory) + ".",
                    AppInfo.ProductName, MessageBoxButton.OK, MessageBoxImage.Error);
                _app.Shutdown(1);
                return;
            }

            if (!_controller.IsConfigured)
            {
                ShowSetup();
            }
            else
            {
                Fire(() => _controller.RefreshAsync(false), "startup-sync");
            }
        }

        /// <summary>Tray menu clicks run later on the WPF dispatcher, outside WinForms' menu handling, so errors reach the app's handler.</summary>
        private Action OnUi(Action action) => () => _app.Dispatcher.BeginInvoke(action);

        /// <summary>Runs a controller task from a button; any failure is logged and shown instead of being lost.</summary>
        private async void Fire(Func<Task> work, string what)
        {
            try
            {
                await work();
            }
            catch (Exception ex)
            {
                _log.Exception(LogLevel.Error, "App", "action.failed", ex, LogField.Of("action", what));
                _vm.SetBanner("That did not work (" + ex.GetType().Name + "). Details are in the log.", BannerAction.SignIn);
            }
        }

        private void ShowAbout()
        {
            ShowWindow();
            _window?.ShowPage("about");
        }

        private void ShowWindow()
        {
            if (_window == null)
            {
                return;
            }

            _window.Show();
            if (_window.WindowState == WindowState.Minimized)
            {
                _window.WindowState = WindowState.Normal;
            }

            _window.Activate();
        }

        /// <summary>Opens at the size kept from last time, cut to fit this screen, or at the default size (v0.3.1).</summary>
        private void ApplySavedWindowSize(MainWindow window)
        {
            var saved = _controller.SavedWindowSize;
            var work = SystemParameters.WorkArea;
            var size = WindowSize.Fit(saved.Width, saved.Height, work.Width, work.Height);
            window.Width = size.Width;
            window.Height = size.Height;

            // The kept place, if it is still on a screen (v0.3.2); otherwise the window opens centred.
            var place = WindowSize.Place(saved.Left, saved.Top, size.Width, size.Height,
                SystemParameters.VirtualScreenLeft, SystemParameters.VirtualScreenTop, SystemParameters.VirtualScreenWidth, SystemParameters.VirtualScreenHeight);
            if (place != null)
            {
                window.WindowStartupLocation = WindowStartupLocation.Manual;
                window.Left = place.Value.Left;
                window.Top = place.Value.Top;
            }
            if (saved.Maximized)
            {
                window.WindowState = WindowState.Maximized;
            }
        }

        /// <summary>Keeps the window's size and place in settings.json, so the next start opens there.</summary>
        internal void KeepWindowSize()
        {
            try
            {
                var size = _window?.SizeToKeep();
                if (size != null)
                {
                    _controller.KeepWindowSize(size.Value.Width, size.Value.Height, size.Value.Left, size.Value.Top, size.Value.Maximized);
                }
            }
            catch (Exception ex)
            {
                _log.Exception(LogLevel.Warn, "App", "window.size-not-kept", ex); // never stops a hide or an exit
            }
        }

        private void Exit()
        {
            _log.Info("App", "app.exit");
            if (_window != null && _window.IsVisible)
            {
                KeepWindowSize();
            }

            _controller.Dispose();
            _theme?.Dispose();
            _tray?.Dispose();
            if (_window != null)
            {
                _window.AllowClose = true;
                _window.Close();
            }

            _app.Shutdown();
        }
    }
}
