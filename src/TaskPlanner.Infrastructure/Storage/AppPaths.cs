using System;
using System.IO;

namespace TaskPlanner.Infrastructure.Storage
{
    /// <summary>Folders under %LOCALAPPDATA%\TaskPlanner (SPEC section 4). The root is passed in so tests use a temp folder.</summary>
    public sealed class AppPaths
    {
        public AppPaths(string root)
        {
            Root = root ?? throw new ArgumentNullException(nameof(root));
            DataDirectory = Path.Combine(root, "data");
            BackupsDirectory = Path.Combine(DataDirectory, "backups");
            LogsDirectory = Path.Combine(root, "logs");
            SettingsFile = Path.Combine(DataDirectory, "settings.json");
            TasksFile = Path.Combine(DataDirectory, "tasks.json");
        }

        public string Root { get; }
        public string DataDirectory { get; }
        public string BackupsDirectory { get; }
        public string LogsDirectory { get; }
        public string SettingsFile { get; }
        public string TasksFile { get; }

        public void EnsureCreated()
        {
            Directory.CreateDirectory(DataDirectory);
            Directory.CreateDirectory(LogsDirectory);
        }
    }
}
