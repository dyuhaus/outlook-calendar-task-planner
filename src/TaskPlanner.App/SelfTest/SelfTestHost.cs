using System;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Interop;
using TaskPlanner.App.Ui;
using TaskPlanner.Infrastructure.Logging;
using TaskPlanner.Infrastructure.Storage;

namespace TaskPlanner.App.SelfTest
{
    /// <summary>
    /// Runs <see cref="SelfTestRunner"/> on a WPF dispatcher, as the window's controller expects, with no visible window:
    /// a 1-pixel window off screen gives Windows sign-in (WAM) its parent handle. No tray icon, no timers, no auto-sync.
    /// </summary>
    internal static class SelfTestHost
    {
        public static int Run(AppPaths paths, AppSettings settings, TasksFile tasks, FileLog log, SensitiveValues sensitive, string outDir, string? expectVersion, DateTime? updateSinceUtc)
        {
            var app = new System.Windows.Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            app.DispatcherUnhandledException += (s, e) =>
            {
                log.Exception(LogLevel.Error, "SelfTest", "selftest.unhandled", e.Exception);
                e.Handled = true;
            };
            app.Startup += async (s, e) =>
            {
                var code = 3;
                Window? anchor = null;
                try
                {
                    anchor = new Window
                    {
                        Width = 1, Height = 1, Left = -32000, Top = -32000, WindowStyle = WindowStyle.None, ShowInTaskbar = false,
                        ShowActivated = false, ResizeMode = ResizeMode.NoResize, Title = AppInfo.ProductName + " test run",
                    };
                    anchor.Show();
                    var handle = new WindowInteropHelper(anchor).Handle;
                    var first = true;
                    AppController Make()
                    {
                        AppSettings st;
                        TasksFile tk;
                        if (first)
                        {
                            first = false;
                            st = settings;
                            tk = tasks;
                        }
                        else
                        {
                            // A restart (check 10): everything read again from disk.
                            st = JsonFileStore.Load<AppSettings>(paths.SettingsFile) ?? new AppSettings();
                            tk = JsonFileStore.Load<TasksFile>(paths.TasksFile) ?? new TasksFile();
                            TasksFile.RegisterSensitive(tk, sensitive);
                            TasksFile.Sanitize(tk);
                            if (st.Rules == null || Core.Planning.RulesValidation.Validate(st.Rules).Count > 0)
                            {
                                st.Rules = new Core.Planning.PlanningRules();
                            }

                            log.Info("SelfTest", "selftest.restart");
                        }

                        return new AppController(paths, st, tk, log, sensitive, new MainViewModel(), () => handle,
                            (title, text) => log.Info("SelfTest", "selftest.notification"), () => "-");
                    }

                    var runner = new SelfTestRunner(paths, Make, log, outDir, expectVersion, updateSinceUtc);
                    code = await runner.RunAsync();
                }
                catch (Exception ex)
                {
                    log.Exception(LogLevel.Error, "SelfTest", "selftest.crash", ex);
                    try
                    {
                        Directory.CreateDirectory(outDir);
                        File.WriteAllText(Path.Combine(outDir, "app-results.txt"), "Task Planner automated test run\nOverall: FAILED\nThe test run could not start: " + ex.GetType().Name + " (details in the app log)\n", new UTF8Encoding(false));
                    }
                    catch (Exception)
                    {
                    }
                }
                finally
                {
                    anchor?.Close();
                    app.Shutdown(code);
                }
            };

            return app.Run();
        }
    }
}
