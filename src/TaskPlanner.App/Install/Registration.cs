using System;
using System.Globalization;
using System.IO;
using System.Linq;
using Microsoft.Win32;

namespace TaskPlanner.App.Install
{
    /// <summary>
    /// The per-user entries listed in SPEC section 14: uninstall entry, Start menu shortcut and the optional startup
    /// entry, all under HKCU or the user's own Start menu. Nothing machine-wide.
    /// </summary>
    internal static class Registration
    {
        public static void WriteUninstallEntry()
        {
            using (var key = Registry.CurrentUser.CreateSubKey(AppInfo.UninstallKeyPath))
            {
                key.SetValue("DisplayName", AppInfo.ProductName);
                key.SetValue("DisplayVersion", AppInfo.Version);
                key.SetValue("Publisher", "Task Planner (internal tool)");
                key.SetValue("InstallLocation", AppInfo.InstallDirectory);
                key.SetValue("DisplayIcon", AppInfo.InstalledExe + ",0");
                key.SetValue("UninstallString", "\"" + AppInfo.InstalledExe + "\" --uninstall");
                key.SetValue("InstallDate", DateTime.Now.ToString("yyyyMMdd", CultureInfo.InvariantCulture));
                key.SetValue("NoModify", 1, RegistryValueKind.DWord);
                key.SetValue("NoRepair", 1, RegistryValueKind.DWord);
                key.SetValue("EstimatedSize", EstimatedSizeKb(), RegistryValueKind.DWord);
            }
        }

        public static void RemoveUninstallEntry() => Registry.CurrentUser.DeleteSubKeyTree(AppInfo.UninstallKeyPath, false);

        public static void WriteShortcut()
        {
            Directory.CreateDirectory(Path.GetDirectoryName(AppInfo.ShortcutPath)!);
            ShellLink.Create(AppInfo.ShortcutPath, AppInfo.InstalledExe, string.Empty, AppInfo.InstallDirectory, "Books task time in your Outlook calendar");
        }

        public static void RemoveShortcut()
        {
            if (File.Exists(AppInfo.ShortcutPath))
            {
                File.Delete(AppInfo.ShortcutPath);
            }
        }

        /// <summary>Adds or removes the HKCU Run value so it always matches the setting (and the current exe path).</summary>
        public static void SetStartAtSignIn(bool enabled)
        {
            using (var key = Registry.CurrentUser.CreateSubKey(AppInfo.RunKeyPath))
            {
                if (enabled)
                {
                    key.SetValue(AppInfo.RunValueName, "\"" + AppInfo.InstalledExe + "\" --background");
                }
                else if (key.GetValue(AppInfo.RunValueName) != null)
                {
                    key.DeleteValue(AppInfo.RunValueName, false);
                }
            }
        }

        private static int EstimatedSizeKb()
        {
            try
            {
                return (int)(new DirectoryInfo(AppInfo.InstallDirectory).GetFiles("*", SearchOption.AllDirectories).Sum(f => f.Length) / 1024);
            }
            catch (Exception)
            {
                return 0;
            }
        }
    }
}
