using System;
using System.Security.Principal;
using Microsoft.Win32;

namespace TaskPlanner.App.Ui
{
    /// <summary>Read-only facts for the About screen and the log. Reads HKLM values that standard users may read.</summary>
    internal static class SystemInfo
    {
        public static string Windows
        {
            get
            {
                try
                {
                    using (var key = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion"))
                    {
                        var build = key?.GetValue("CurrentBuild") as string ?? "?";
                        var ubr = key?.GetValue("UBR") is int u ? "." + u : string.Empty;
                        var display = key?.GetValue("DisplayVersion") as string;
                        var name = int.TryParse(build, out var b) && b >= 22000 ? "Windows 11" : "Windows";
                        return name + " build " + build + ubr + (string.IsNullOrEmpty(display) ? string.Empty : " (" + display + ")");
                    }
                }
                catch (Exception)
                {
                    return Environment.OSVersion.VersionString;
                }
            }
        }

        public static string NetFramework
        {
            get
            {
                try
                {
                    using (var key = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\NET Framework Setup\NDP\v4\Full"))
                    {
                        if (key?.GetValue("Release") is int release)
                        {
                            var name = release >= 533320 ? "4.8.1" : release >= 528040 ? "4.8" : "older than 4.8";
                            return name + " (release " + release + ", CLR " + Environment.Version + ")";
                        }
                    }
                }
                catch (Exception)
                {
                }

                return "CLR " + Environment.Version;
            }
        }

        public static bool IsElevated
        {
            get
            {
                try
                {
                    using (var identity = WindowsIdentity.GetCurrent())
                    {
                        return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
                    }
                }
                catch (Exception)
                {
                    return false;
                }
            }
        }
    }
}
