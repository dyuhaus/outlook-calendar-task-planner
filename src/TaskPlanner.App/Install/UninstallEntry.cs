namespace TaskPlanner.App.Install
{
    /// <summary>"TaskPlanner.exe --uninstall", the uninstall entry's command. Framework types only.</summary>
    internal static class UninstallEntry
    {
        public static int Run()
        {
            var app = new System.Windows.Application { ShutdownMode = System.Windows.ShutdownMode.OnMainWindowClose };
            var window = new UninstallWindow();
            app.Run(window);
            return window.ExitCode;
        }
    }
}
