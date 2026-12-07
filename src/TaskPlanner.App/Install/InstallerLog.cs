using System;
using System.Globalization;
using System.IO;
using System.Text;

namespace TaskPlanner.App.Install
{
    /// <summary>
    /// Minimal log writer for the install and uninstall steps, which run without the app's DLLs. Same file and line
    /// format as the app's log. Callers pass only fixed words and numbers (no paths with user names, no account data).
    /// </summary>
    internal static class InstallerLog
    {
        public static void Info(string evt, string fields = "")
        {
            try
            {
                var now = DateTime.UtcNow;
                var dir = Path.Combine(AppInfo.DataRoot, "logs");
                Directory.CreateDirectory(dir);
                var line = now.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture) + " INFO  Installer v" + AppInfo.Version + " " + evt
                    + (fields.Length > 0 ? " " + fields.Replace('\r', ' ').Replace('\n', ' ') : string.Empty) + "\n";
                var path = Path.Combine(dir, "taskplanner-" + now.ToString("yyyyMMdd", CultureInfo.InvariantCulture) + ".log");
                using (var fs = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete))
                {
                    var bytes = new UTF8Encoding(false).GetBytes(line);
                    fs.Write(bytes, 0, bytes.Length);
                }
            }
            catch (Exception)
            {
                // Logging never blocks install or uninstall.
            }
        }
    }
}
