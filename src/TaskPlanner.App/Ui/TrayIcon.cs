using System;
using System.Drawing;
using System.Windows.Forms;

namespace TaskPlanner.App.Ui
{
    /// <summary>System-tray icon (WinForms NotifyIcon). Tray notifications are the only notifications (SPEC section 9).</summary>
    internal sealed class TrayIcon : IDisposable
    {
        private readonly NotifyIcon _icon;
        private readonly ContextMenuStrip _menu;

        public TrayIcon(Action open, Action syncNow, Action exportLogs, Action about, Action exit)
        {
            _menu = new ContextMenuStrip();
            _menu.Items.Add("Open Task Planner", null, (s, e) => open());
            _menu.Items.Add("Sync now", null, (s, e) => syncNow());
            _menu.Items.Add("Export logs...", null, (s, e) => exportLogs());
            _menu.Items.Add("About", null, (s, e) => about());
            _menu.Items.Add(new ToolStripSeparator());
            _menu.Items.Add("Exit", null, (s, e) => exit());

            _icon = new NotifyIcon
            {
                Icon = LoadIcon(),
                Text = "Task Planner",
                ContextMenuStrip = _menu,
                Visible = true,
            };
            _icon.DoubleClick += (s, e) => open();
        }

        public void Notify(string title, string text) => _icon.ShowBalloonTip(5000, title, text, ToolTipIcon.Info);

        public void Dispose()
        {
            _icon.Visible = false;
            _icon.Dispose();
            _menu.Dispose();
        }

        private static Icon LoadIcon()
        {
            var info = System.Windows.Application.GetResourceStream(new Uri("pack://application:,,,/TaskPlanner;component/Assets/TaskPlanner.ico"));
            if (info == null)
            {
                return SystemIcons.Application;
            }

            using (var stream = info.Stream)
            {
                return new Icon(stream, SystemInformation.SmallIconSize);
            }
        }
    }
}
