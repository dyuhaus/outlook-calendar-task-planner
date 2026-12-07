using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using TaskPlanner.App.Install;
using TaskPlanner.App.Ui;
using TaskPlanner.Infrastructure.Logging;
using TaskPlanner.Infrastructure.Storage;

namespace TaskPlanner.App
{
    /// <summary>The app itself, running from the install folder: one instance per Windows session.</summary>
    internal static class AppMain
    {
        public static int Run(string[] args)
        {
            bool Has(string flag) => args.Any(a => string.Equals(a, flag, StringComparison.OrdinalIgnoreCase));
            var finishInstall = Has("--finish-install");
            var previousVersion = args.Where(a => a.StartsWith("--previous-version=", StringComparison.OrdinalIgnoreCase)).Select(a => a.Substring("--previous-version=".Length)).FirstOrDefault();
            string? Value(string name) => args.Where(a => a.StartsWith(name + "=", StringComparison.OrdinalIgnoreCase)).Select(a => a.Substring(name.Length + 1).Trim('"')).FirstOrDefault();
            var selfTest = Has("--self-test");
            var finishOnly = Has("--finish-only");

            using (var mutex = new Mutex(false, AppInfo.InstanceMutexName))
            {
                bool owned;
                try
                {
                    owned = mutex.WaitOne(finishInstall ? TimeSpan.FromSeconds(20) : TimeSpan.Zero);
                }
                catch (AbandonedMutexException)
                {
                    owned = true;
                }

                if (!owned && selfTest)
                {
                    // The automated test run asks the running app to exit, as the installer does, and takes its place.
                    InstallerCore.StopRunningInstance(TimeSpan.FromSeconds(30));
                    try
                    {
                        owned = mutex.WaitOne(TimeSpan.FromSeconds(20));
                    }
                    catch (AbandonedMutexException)
                    {
                        owned = true;
                    }
                }

                if (!owned)
                {
                    if (selfTest || finishOnly)
                    {
                        return 4;
                    }

                    if (EventWaitHandle.TryOpenExisting(AppInfo.ShowEventName, out var show))
                    {
                        using (show)
                        {
                            show.Set();
                        }
                    }

                    return 0;
                }

                try
                {
                    var paths = new AppPaths(AppInfo.DataRoot);
                    paths.EnsureCreated();
                    var sensitive = new SensitiveValues();
                    var log = new FileLog(paths.LogsDirectory, AppInfo.FullVersion, sensitive, () => DateTime.UtcNow);
                    using (var signals = new InstanceSignals(() => log.Info("App", "app.exit-requested", LogField.Of("by", "installer"), LogField.Of("stage", "startup"))))
                    {
                        var mode = new RunMode
                        {
                            SelfTest = selfTest,
                            FinishOnly = finishOnly,
                            OutDir = Value("--out"),
                            ExpectVersion = Value("--expect-version"),
                            UpdateSinceUtc = DateTime.TryParse(Value("--update-since"), System.Globalization.CultureInfo.InvariantCulture,
                                System.Globalization.DateTimeStyles.AssumeUniversal | System.Globalization.DateTimeStyles.AdjustToUniversal, out var since) ? since : (DateTime?)null,
                        };
                        return RunOwned(paths, sensitive, log, signals, finishInstall, previousVersion, Has("--start-at-sign-in"), Has("--background"), mode);
                    }
                }
                finally
                {
                    mutex.ReleaseMutex();
                }
            }
        }

        /// <summary>The quiet modes of v0.3.3: finish an install without opening the app, or run the automated test run.</summary>
        private sealed class RunMode
        {
            public bool SelfTest { get; set; }
            public bool FinishOnly { get; set; }
            public string? OutDir { get; set; }
            public string? ExpectVersion { get; set; }
            public DateTime? UpdateSinceUtc { get; set; }
            public bool Quiet => SelfTest || FinishOnly;
        }

        private static int RunOwned(AppPaths paths, SensitiveValues sensitive, FileLog log, InstanceSignals signals, bool finishInstall, string? previousVersion, bool startAtSignIn, bool background, RunMode mode)
        {
            var purged = log.PurgeOld();
            log.Info("App", "app.start",
                LogField.Of("windows", SystemInfo.Windows),
                LogField.Of("netfx", SystemInfo.NetFramework),
                LogField.Of("x64", Environment.Is64BitProcess),
                LogField.Of("elevated", SystemInfo.IsElevated),
                LogField.Of("background", background),
                LogField.Of("finishInstall", finishInstall),
                LogField.Of("mode", mode.SelfTest ? "self-test" : mode.FinishOnly ? "finish-only" : "app"),
                LogField.Of("logsPurged", purged));
            AppDomain.CurrentDomain.UnhandledException += (s, e) => log.Exception(LogLevel.Fatal, "App", "app.crash", e.ExceptionObject as Exception ?? new Exception("unknown"));
            TaskScheduler.UnobservedTaskException += (s, e) =>
            {
                log.Exception(LogLevel.Error, "App", "task.unobserved", e.Exception);
                e.SetObserved();
            };

            if (finishInstall)
            {
                FinishInstall(paths, previousVersion, log, mode.Quiet);
            }

            if (!TryLoad(paths.SettingsFile, log, mode.Quiet, out AppSettings? loadedSettings) || !TryLoad(paths.TasksFile, log, mode.Quiet, out TasksFile? loadedTasks))
            {
                return 2;
            }

            if (mode.FinishOnly)
            {
                KeepRegistrationCurrent(loadedSettings ?? new AppSettings(), log);
                log.Info("App", "app.stopped", LogField.Of("code", 0), LogField.Of("mode", "finish-only"));
                return 0;
            }

            var settings = loadedSettings ?? new AppSettings();
            var tasks = loadedTasks ?? new TasksFile();
            TasksFile.RegisterSensitive(tasks, sensitive);
            var dropped = TasksFile.Sanitize(tasks);
            if (dropped > 0)
            {
                log.Warn("Tasks", "tasks.repaired", LogField.Of("dropped", dropped)); // the file itself is rewritten at the next save
            }
            if (settings.Rules == null || Core.Planning.RulesValidation.Validate(settings.Rules).Count > 0)
            {
                log.Warn("Settings", "rules.invalid", LogField.Of("using", "defaults"));
                settings.Rules = new Core.Planning.PlanningRules();
            }

            if (finishInstall && startAtSignIn && !settings.StartAtSignIn)
            {
                settings.StartAtSignIn = true;
                JsonFileStore.Save(paths.SettingsFile, settings);
            }

            KeepRegistrationCurrent(settings, log);

            if (mode.SelfTest)
            {
                var outDir = string.IsNullOrWhiteSpace(mode.OutDir) ? System.IO.Path.Combine(paths.Root, "self-test") : mode.OutDir!;
                var code = SelfTest.SelfTestHost.Run(paths, settings, tasks, log, sensitive, outDir, mode.ExpectVersion, mode.UpdateSinceUtc);
                log.Info("App", "app.stopped", LogField.Of("code", code), LogField.Of("mode", "self-test"));
                return code;
            }

            try
            {
                var app = new System.Windows.Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
                var host = new AppHost(app, paths, settings, tasks, log, sensitive, signals, background);
                var code = app.Run();
                GC.KeepAlive(host);
                log.Info("App", "app.stopped", LogField.Of("code", code));
                return code;
            }
            catch (Exception ex)
            {
                log.Exception(LogLevel.Fatal, "App", "app.crash", ex);
                throw;
            }
        }

        /// <summary>
        /// Second half of install or upgrade, run by the newly installed exe before it opens any data: back up the data
        /// files (upgrade only), then write the uninstall entry and Start menu shortcut. Runs even if this version then
        /// refuses the data (for example after a rollback), so Settings › Apps always shows the installed version.
        /// </summary>
        private static void FinishInstall(AppPaths paths, string? previousVersion, ILog log, bool quiet)
        {
            try
            {
                if (!string.IsNullOrEmpty(previousVersion))
                {
                    var backup = BackupService.CreatePreUpgradeBackup(paths, previousVersion!, DateTime.UtcNow);
                    log.Info("Installer", "upgrade.backup", LogField.Of("created", backup != null), LogField.Of("from", previousVersion));
                }

                Registration.WriteUninstallEntry();
                Registration.WriteShortcut();
                log.Info("Installer", string.IsNullOrEmpty(previousVersion) ? "install.complete" : "upgrade.complete",
                    LogField.Of("from", previousVersion), LogField.Of("to", AppInfo.Version));
            }
            catch (Exception ex)
            {
                log.Exception(LogLevel.Error, "Installer", "install.registration-failed", ex);
                if (quiet)
                {
                    return;
                }

                MessageBox.Show("Task Planner is installed, but its Start menu shortcut or Settings › Apps entry could not be written:\n\n" + ex.Message,
                    AppInfo.ProductName, MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }

        /// <summary>Repairs the startup entry so it always matches the setting and points at this exe.</summary>
        /// <summary>Reads a data file. A newer format or an unreadable file stops the app and leaves the file untouched.</summary>
        private static bool TryLoad<T>(string path, ILog log, bool quiet, out T? value)
            where T : class, IVersionedData
        {
            var name = System.IO.Path.GetFileName(path);
            try
            {
                value = JsonFileStore.Load<T>(path);
                return true;
            }
            catch (NewerDataFormatException ex)
            {
                log.Error("App", "data.newer-format", LogField.Of("file", name));
                if (!quiet)
                {
                    MessageBox.Show(ex.Message + "\n\nInstall the newer version again, or restore a backup. The file was not changed.", AppInfo.ProductName, MessageBoxButton.OK, MessageBoxImage.Error);
                }
            }
            catch (DataFileCorruptException ex)
            {
                log.Exception(LogLevel.Error, "App", "data.unreadable", ex, LogField.Of("file", name));
                if (!quiet)
                {
                    MessageBox.Show("Task Planner cannot read " + AppInfo.FriendlyPath(path) + " and has left it untouched.\n\nRestore it from the backups folder, or move or rename it to start again.",
                    AppInfo.ProductName, MessageBoxButton.OK, MessageBoxImage.Error);
                }
            }

            value = null;
            return false;
        }

        private static void KeepRegistrationCurrent(AppSettings settings, ILog log)
        {
            try
            {
                Registration.SetStartAtSignIn(settings.StartAtSignIn);
            }
            catch (Exception ex)
            {
                log.Exception(LogLevel.Warn, "Installer", "registration.repair-failed", ex);
            }
        }
    }
}
