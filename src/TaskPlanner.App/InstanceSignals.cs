using System;
using System.Threading;

namespace TaskPlanner.App
{
    /// <summary>
    /// Named events another Task Planner process uses to reach this one: "exit" (installer, uninstaller) and "show"
    /// (a second launch). Created as soon as this process owns the instance mutex, so even a copy stuck in startup or
    /// showing an error box can be asked to exit; until the UI attaches, "exit" ends the process directly.
    /// </summary>
    internal sealed class InstanceSignals : IDisposable
    {
        private readonly EventWaitHandle _exit;
        private readonly EventWaitHandle _show;
        private readonly RegisteredWaitHandle _exitWait;
        private readonly RegisteredWaitHandle _showWait;
        private volatile Action _onExit;
        private volatile Action _onShow = () => { };

        public InstanceSignals(Action beforeHardExit)
        {
            _onExit = () =>
            {
                beforeHardExit();
                Environment.Exit(0);
            };
            _exit = new EventWaitHandle(false, EventResetMode.AutoReset, AppInfo.ExitEventName);
            _show = new EventWaitHandle(false, EventResetMode.AutoReset, AppInfo.ShowEventName);
            _exitWait = ThreadPool.RegisterWaitForSingleObject(_exit, (s, t) => _onExit(), null, Timeout.Infinite, true);
            _showWait = ThreadPool.RegisterWaitForSingleObject(_show, (s, t) => _onShow(), null, Timeout.Infinite, false);
        }

        /// <summary>Called by the UI once it is running. The callbacks arrive on a thread-pool thread.</summary>
        public void Attach(Action onExit, Action onShow)
        {
            _onExit = onExit;
            _onShow = onShow;
        }

        public void Dispose()
        {
            _exitWait.Unregister(null);
            _showWait.Unregister(null);
            _exit.Dispose();
            _show.Dispose();
        }
    }
}
