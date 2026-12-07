namespace TaskPlanner.App.Install
{
    /// <summary>Runs the install window from the downloaded exe. Framework types only.</summary>
    internal static class BootstrapInstaller
    {
        public static int Run()
        {
            var app = new System.Windows.Application { ShutdownMode = System.Windows.ShutdownMode.OnMainWindowClose };
            var window = new InstallWindow();
            app.Run(window);
            return window.ExitCode;
        }
    }
}
