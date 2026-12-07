using System;
using System.IO;
using System.Reflection;

namespace TaskPlanner.App
{
    /// <summary>Names, paths and versions. Framework types only: also used by the bootstrap installer.</summary>
    internal static class AppInfo
    {
        public const string ProductName = "Task Planner";
        public const string ExeName = "TaskPlanner.exe";
        public const string UninstallKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\TaskPlanner";
        public const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
        public const string RunValueName = "TaskPlanner";
        public const string InstanceMutexName = @"Local\TaskPlanner.Instance";
        public const string ShowEventName = @"Local\TaskPlanner.Show";
        public const string ExitEventName = @"Local\TaskPlanner.Exit";
        public const string ShortcutName = "Task Planner.lnk";

        /// <summary>e.g. "0.1.0".</summary>
        public static string Version
        {
            get
            {
                var v = typeof(AppInfo).Assembly.GetName().Version;
                return v == null ? "0.0.0" : v.Major + "." + v.Minor + "." + v.Build;
            }
        }

        /// <summary>e.g. "0.1.0+a1b2c3d" (the git commit the exe was built from).</summary>
        public static string FullVersion =>
            typeof(AppInfo).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? Version;

        public static string LocalAppData => Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);

        /// <summary>%LOCALAPPDATA%\Programs\TaskPlanner (SPEC section 14).</summary>
        public static string InstallDirectory => Path.Combine(LocalAppData, "Programs", "TaskPlanner");

        public static string InstalledExe => Path.Combine(InstallDirectory, ExeName);

        /// <summary>%LOCALAPPDATA%\TaskPlanner: data, logs (SPEC section 4).</summary>
        public static string DataRoot => Path.Combine(LocalAppData, "TaskPlanner");

        public static string ShortcutPath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), ShortcutName);

        public static string SelfPath => typeof(AppInfo).Assembly.Location;

        public static bool RunningFromInstallDirectory => SamePath(Path.GetDirectoryName(SelfPath), InstallDirectory);

        public static bool SamePath(string? a, string? b)
        {
            if (string.IsNullOrEmpty(a) || string.IsNullOrEmpty(b))
            {
                return false;
            }

            return string.Equals(
                Path.GetFullPath(a).TrimEnd(Path.DirectorySeparatorChar),
                Path.GetFullPath(b).TrimEnd(Path.DirectorySeparatorChar),
                StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>Path for display and logs without the Windows user name: %LOCALAPPDATA%\...</summary>
        public static string FriendlyPath(string path)
        {
            var root = LocalAppData.TrimEnd(Path.DirectorySeparatorChar);
            return path.StartsWith(root, StringComparison.OrdinalIgnoreCase) ? "%LOCALAPPDATA%" + path.Substring(root.Length) : path;
        }
    }
}
