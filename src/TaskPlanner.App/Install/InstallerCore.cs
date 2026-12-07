using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using Microsoft.Win32;

namespace TaskPlanner.App.Install
{
    /// <summary>
    /// Copies the program into %LOCALAPPDATA%\Programs\TaskPlanner. Framework types only: this code runs from the
    /// downloaded exe, before the dependency DLLs exist on disk. The DLLs are embedded in the exe (resources named
    /// "deps/...") and written to the install folder as normal files. Nothing is written to temp.
    /// </summary>
    internal static class InstallerCore
    {
        private const string DepsPrefix = "deps/";
        private const string ManifestName = "install-manifest.txt";

        /// <summary>True when the Settings › Apps (uninstall) entry exists.</summary>
        public static bool IsRegistered()
        {
            try
            {
                using (var key = Registry.CurrentUser.OpenSubKey(AppInfo.UninstallKeyPath))
                {
                    return key != null && !string.IsNullOrEmpty(key.GetValue("DisplayVersion") as string);
                }
            }
            catch (Exception)
            {
                return false;
            }
        }

        /// <summary>Installed version from the uninstall entry, or null when not installed.</summary>
        public static string? InstalledVersion()
        {
            try
            {
                using (var key = Registry.CurrentUser.OpenSubKey(AppInfo.UninstallKeyPath))
                {
                    var v = key?.GetValue("DisplayVersion") as string;
                    if (!string.IsNullOrEmpty(v))
                    {
                        return v;
                    }
                }

                if (File.Exists(AppInfo.InstalledExe))
                {
                    return FileVersionInfo.GetVersionInfo(AppInfo.InstalledExe).ProductVersion?.Split('+')[0];
                }
            }
            catch (Exception)
            {
            }

            return null;
        }

        /// <summary>Asks a running Task Planner to exit and waits for it. Returns false if it is still running.</summary>
        public static bool StopRunningInstance(TimeSpan timeout)
        {
            if (!IsRunning())
            {
                return true;
            }

            if (EventWaitHandle.TryOpenExisting(AppInfo.ExitEventName, out var exit))
            {
                using (exit)
                {
                    exit.Set();
                }
            }

            var deadline = DateTime.UtcNow + timeout;
            while (DateTime.UtcNow < deadline && IsRunning())
            {
                Thread.Sleep(200);
            }

            // The mutex is released just before the process ends; wait for the process itself so its files are free.
            WaitForInstalledProcessesToExit(deadline);
            return !IsRunning() && !InstalledProcessRunning();
        }

        private static void WaitForInstalledProcessesToExit(DateTime deadline)
        {
            foreach (var process in InstalledProcesses())
            {
                using (process)
                {
                    var remaining = (int)Math.Max(0, (deadline - DateTime.UtcNow).TotalMilliseconds);
                    try
                    {
                        process.WaitForExit(Math.Max(remaining, 1000));
                    }
                    catch (Exception)
                    {
                    }
                }
            }
        }

        private static bool InstalledProcessRunning()
        {
            var any = false;
            foreach (var process in InstalledProcesses())
            {
                using (process)
                {
                    any = true;
                }
            }

            return any;
        }

        /// <summary>Other running processes started from the installed exe (not this process).</summary>
        private static List<Process> InstalledProcesses()
        {
            var result = new List<Process>();
            var self = Process.GetCurrentProcess().Id;
            foreach (var p in Process.GetProcessesByName(Path.GetFileNameWithoutExtension(AppInfo.ExeName)))
            {
                string? path = null;
                try
                {
                    path = p.Id == self ? null : p.MainModule?.FileName;
                }
                catch (Exception)
                {
                }

                if (path != null && AppInfo.SamePath(path, AppInfo.InstalledExe))
                {
                    result.Add(p);
                }
                else
                {
                    p.Dispose();
                }
            }

            return result;
        }

        public static bool IsRunning()
        {
            if (Mutex.TryOpenExisting(AppInfo.InstanceMutexName, out var m))
            {
                m.Dispose();
                return true;
            }

            return false;
        }

        /// <summary>Writes the program files. Returns the relative paths written.</summary>
        public static IReadOnlyList<string> CopyProgramFiles()
        {
            var dir = AppInfo.InstallDirectory;
            Directory.CreateDirectory(dir);
            var written = new List<string>();
            var assembly = typeof(InstallerCore).Assembly;

            foreach (var name in assembly.GetManifestResourceNames().Where(n => n.StartsWith(DepsPrefix, StringComparison.Ordinal)).OrderBy(n => n, StringComparer.Ordinal))
            {
                var relative = name.Substring(DepsPrefix.Length);
                if (relative.IndexOfAny(new[] { '/', '\\' }) >= 0 || relative.Contains(".."))
                {
                    continue; // only flat file names are expected
                }

                var bytes = ReadResource(assembly, name);
                WriteFile(Path.Combine(dir, relative), bytes);
                written.Add(relative);

                if (string.Equals(relative, "msalruntime.dll", StringComparison.OrdinalIgnoreCase))
                {
                    // MSAL's native interop also looks here, as in the build output.
                    var nativeRelative = Path.Combine("runtimes", "win-x64", "native", "msalruntime.dll");
                    WriteFile(Path.Combine(dir, nativeRelative), bytes);
                    written.Add(nativeRelative);
                }
            }

            // The exe itself, written as a new file (the downloaded file's mark-of-the-web stays on the download).
            WriteFile(AppInfo.InstalledExe, File.ReadAllBytes(AppInfo.SelfPath));
            written.Add(AppInfo.ExeName);

            RemoveStaleFiles(dir, written);
            File.WriteAllLines(Path.Combine(dir, ManifestName), written);
            return written;
        }

        /// <summary>
        /// Deletes every program file except the running exe (the uninstaller runs from it and loads none of the DLLs).
        /// Returns the relative paths that could not be deleted.
        /// </summary>
        public static IReadOnlyList<string> DeleteProgramFilesExceptSelf()
        {
            var dir = AppInfo.InstallDirectory;
            var failed = new List<string>();
            if (!Directory.Exists(dir))
            {
                return failed;
            }

            foreach (var file in Directory.GetFiles(dir, "*", SearchOption.AllDirectories))
            {
                if (AppInfo.SamePath(file, AppInfo.SelfPath))
                {
                    continue;
                }

                try
                {
                    File.Delete(file);
                }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
                {
                    failed.Add(file.Substring(dir.Length).TrimStart(Path.DirectorySeparatorChar));
                }
            }

            foreach (var sub in Directory.GetDirectories(dir, "*", SearchOption.AllDirectories).OrderByDescending(d => d.Length))
            {
                try
                {
                    if (!Directory.EnumerateFileSystemEntries(sub).Any())
                    {
                        Directory.Delete(sub);
                    }
                }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
                {
                }
            }

            return failed;
        }

        public static void LaunchInstalled(string arguments)
        {
            Process.Start(new ProcessStartInfo(AppInfo.InstalledExe, arguments)
            {
                UseShellExecute = false,
                WorkingDirectory = AppInfo.InstallDirectory,
            });
        }

        private static void RemoveStaleFiles(string dir, IReadOnlyCollection<string> current)
        {
            var manifest = Path.Combine(dir, ManifestName);
            if (!File.Exists(manifest))
            {
                return;
            }

            var keep = new HashSet<string>(current, StringComparer.OrdinalIgnoreCase);
            foreach (var line in File.ReadAllLines(manifest))
            {
                var relative = line.Trim();
                if (relative.Length == 0 || keep.Contains(relative) || relative.Contains("..") || Path.IsPathRooted(relative))
                {
                    continue;
                }

                var path = Path.Combine(dir, relative);
                try
                {
                    if (File.Exists(path))
                    {
                        File.Delete(path);
                    }
                }
                catch (IOException)
                {
                }
                catch (UnauthorizedAccessException)
                {
                }
            }
        }

        private static byte[] ReadResource(Assembly assembly, string name)
        {
            using (var s = assembly.GetManifestResourceStream(name) ?? throw new InvalidOperationException("Missing resource " + name))
            using (var ms = new MemoryStream())
            {
                s.CopyTo(ms);
                return ms.ToArray();
            }
        }

        private static void WriteFile(string path, byte[] bytes)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            for (var attempt = 1; ; attempt++)
            {
                try
                {
                    File.WriteAllBytes(path, bytes);
                    return;
                }
                catch (IOException) when (attempt < 40)
                {
                    Thread.Sleep(250); // a just-closed Task Planner, or a virus scan, may hold the file for a moment
                }
            }
        }
    }
}
