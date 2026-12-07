using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Windows;
using TaskPlanner.Infrastructure.Diagnostics;
using TaskPlanner.Infrastructure.Logging;

namespace TaskPlanner.App.Ui
{
    /// <summary>"Export logs" with a preview of every file before anything is saved (SPEC section 12).</summary>
    public partial class ExportWindow : Window
    {
        private readonly LogExport _export;
        private readonly ILog _log;

        internal ExportWindow(LogExport export, ILog log)
        {
            _export = export;
            _log = log;
            InitializeComponent();
            EntryList.ItemsSource = export.Entries;
            EntryList.SelectedIndex = 0;
            Status.Text = export.Entries.Count + " files, " + export.Entries.Sum(e => e.Text.Length).ToString("N0", CultureInfo.CurrentCulture) + " characters.";
        }

        private void EntryList_SelectionChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
        {
            EntryText.Text = (EntryList.SelectedItem as ExportEntry)?.Text ?? string.Empty;
        }

        private void Save_Click(object sender, RoutedEventArgs e)
        {
            var dialog = new Microsoft.Win32.SaveFileDialog
            {
                Title = "Save Task Planner logs",
                Filter = "ZIP file (*.zip)|*.zip",
                FileName = "TaskPlanner-logs-" + DateTime.Now.ToString("yyyyMMdd-HHmm", CultureInfo.InvariantCulture) + ".zip",
                AddExtension = true,
                OverwritePrompt = true,
            };
            if (dialog.ShowDialog(this) != true)
            {
                return;
            }

            try
            {
                var bytes = _export.ToZip();
                File.WriteAllBytes(dialog.FileName, bytes);
                _log.Info("Diagnostics", "export.saved", LogField.Of("files", _export.Entries.Count), LogField.Of("bytes", bytes.Length));
                Status.Text = "Saved " + Path.GetFileName(dialog.FileName) + ".";
            }
            catch (Exception ex)
            {
                _log.Exception(LogLevel.Warn, "Diagnostics", "export.failed", ex);
                Status.Text = "Could not save: " + ex.Message;
            }
        }
    }
}
