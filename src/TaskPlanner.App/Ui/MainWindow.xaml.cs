using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using TaskPlanner.Core.Calendar;
using TaskPlanner.Core.Planning;
using TaskPlanner.Core.Views;

namespace TaskPlanner.App.Ui
{
    /// <summary>Main window. Thin: actions go to <see cref="AppHost"/> and its controller; the editor and Settings forms are read here.</summary>
    public partial class MainWindow : Window
    {
        private readonly AppHost _host;
        private bool _hideHintShown;
        private bool _switchingNav;
        private TaskItem? _editing;
        private bool _editingIsNew;
        private List<string> _editWaits = new List<string>();

        internal MainWindow(AppHost host, MainViewModel viewModel)
        {
            _host = host;
            InitializeComponent();
            DataContext = viewModel;
            SourceInitialized += (s, e) => WindowChrome.Apply(this, _host.IsDarkTheme);
            FillStaticChoices();
        }

        internal bool AllowClose { get; set; }

        private AppController Controller => _host.Controller;

        private CultureInfo Culture => CultureInfo.CurrentCulture;

        internal void ShowPage(string page)
        {
            (page == "about" ? NavAbout : page == "settings" ? NavSettings : page == "tasks" ? NavTasks : page == "week" ? NavWeek : NavToday).IsChecked = true;
        }

        internal void RenderWeek(WeekModel model, PlannerSnapshot snapshot) => WeekHost.Content = WeekGrid.Build(model, snapshot, OpenTask);

        /// <summary>Opens the editor on a copy of the task: nothing changes until Save.</summary>
        internal void OpenEditor(TaskItem task, bool isNew)
        {
            _editing = task;
            _editingIsNew = isNew;
            _editWaits = (task.WaitsFor ?? new List<string>()).ToList();
            EditorHeading.Text = isNew ? "Add task" : "Edit task";
            EdTitle.Text = task.Title;
            EdNotes.Text = task.Notes;
            EdHours.SelectedIndex = Math.Min(8, task.EstimateMinutes / 60);
            EdMinutes.SelectedIndex = task.EstimateMinutes % 60 / 15;
            (task.Priority == Priority.High ? EdPriHigh : task.Priority == Priority.Low ? EdPriLow : EdPriNormal).IsChecked = true;
            (task.DeadlineKind == DeadlineKind.EndOfDay ? EdDlEod : task.DeadlineKind == DeadlineKind.At ? EdDlAt : EdDlNone).IsChecked = true;
            var today = CalendarWindow.LocalToday(DateTime.UtcNow, Controller.Zone);
            EdDate.SelectedDate = task.DeadlineLocal?.Date ?? today;
            var time = task.DeadlineKind == DeadlineKind.At && task.DeadlineLocal != null
                ? (int)task.DeadlineLocal.Value.TimeOfDay.TotalMinutes
                : Math.Min(23 * 60 + 45, Controller.Rules.DayEndMinutes);
            SelectMinutes(EdTime, time - time % 15);
            LoadRepeat(task, today);
            EdErrors.Visibility = Visibility.Collapsed;
            EdDelete.Visibility = isNew ? Visibility.Collapsed : Visibility.Visible;
            RefreshWaits();
            UpdateEditorState();
            if (NavTasks.IsChecked != true)
            {
                _switchingNav = true;
                NavTasks.IsChecked = true;
                _switchingNav = false;
            }

            Show(EditorPage);
            EditorPage.ScrollToTop();
            EdTitle.Focus();
        }

        /// <summary>The size to keep for the next start: the normal (restored) size, and whether it is maximized. Null before the window was first shown.</summary>
        internal (double Width, double Height, double Left, double Top, bool? Maximized)? SizeToKeep()
        {
            if (!IsLoaded)
            {
                return null;
            }

            var bounds = WindowState == WindowState.Normal ? new Rect(Left, Top, ActualWidth, ActualHeight) : RestoreBounds;
            if (bounds.IsEmpty || bounds.Width <= 0 || bounds.Height <= 0)
            {
                return null;
            }

            // Minimized: keep whatever maximized state was saved before.
            // Snapped beside Outlook, the window is Normal and its bounds are the snapped place (v0.3.2, Gate 3 check W2).
            return (bounds.Width, bounds.Height, bounds.Left, bounds.Top, WindowState == WindowState.Minimized ? (bool?)null : WindowState == WindowState.Maximized);
        }

        // Window widths (device-independent pixels) at which the layout changes.
        private const double CompactNavBelow = 900;  // the left navigation shows icons only
        private const double StackTodayBelow = 1040; // Today's side cards move below the day

        private void Window_SizeChanged(object sender, SizeChangedEventArgs e)
        {
            if (!e.WidthChanged)
            {
                return;
            }

            var compact = ActualWidth < CompactNavBelow;
            NavColumn.Width = new GridLength(compact ? 64 : 200);
            NavPanel.Margin = compact ? new Thickness(8, 16, 8, 16) : new Thickness(12, 16, 12, 16);
            foreach (var label in new[] { NavLabelToday, NavLabelTasks, NavLabelWeek, NavLabelSettings, NavLabelAbout })
            {
                label.Visibility = compact ? Visibility.Collapsed : Visibility.Visible;
            }

            var stack = ActualWidth < StackTodayBelow;
            TodaySideColumn.Width = new GridLength(stack ? 0 : 300);
            TodayMain.Margin = stack ? new Thickness(0) : new Thickness(0, 0, 32, 0);
            Grid.SetColumn(TodaySide, stack ? 0 : 1);
            Grid.SetRow(TodaySide, stack ? 1 : 0);
            TodaySide.Margin = stack ? new Thickness(0, 24, 0, 0) : new Thickness(0);
        }

        protected override void OnClosing(CancelEventArgs e)
        {
            if (!AllowClose)
            {
                // Closing the window leaves Task Planner in the tray (SPEC section 3).
                e.Cancel = true;
                _host.KeepWindowSize();
                Hide();
                if (!_hideHintShown)
                {
                    _hideHintShown = true;
                    _host.Notify("Task Planner is still running", "It stays in the system tray. Right-click the tray icon and choose Exit to close it.");
                }
            }

            base.OnClosing(e);
        }

        private void Show(FrameworkElement page)
        {
            foreach (var p in new FrameworkElement[] { TodayPage, TasksPage, EditorPage, WeekPage, SettingsPage, AboutPage })
            {
                p.Visibility = p == page ? Visibility.Visible : Visibility.Collapsed;
            }
        }

        private void Nav_Checked(object sender, RoutedEventArgs e)
        {
            if (AboutPage == null || _switchingNav)
            {
                return; // during InitializeComponent, or while the editor selects Tasks
            }

            if (NavSettings.IsChecked == true)
            {
                LoadSettingsFields();
                RefreshBackupList();
                RefreshThemeChoices();
            }

            Show(NavToday.IsChecked == true ? TodayPage
                : NavTasks.IsChecked == true ? TasksPage
                : NavWeek.IsChecked == true ? (FrameworkElement)WeekPage
                : NavSettings.IsChecked == true ? SettingsPage
                : AboutPage);
        }

        private void OpenTask(string id)
        {
            var task = Controller.FindTask(id);
            if (Lunch.Is(task))
            {
                if (MessageBox.Show(this, "Remove this lunch from your calendar?", "Lunch", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) == MessageBoxResult.Yes)
                {
                    Controller.DeleteTask(id);
                }

                return;
            }

            if (task?.SeriesId != null)
            {
                task = Controller.FindTask(task.SeriesId) ?? task; // an occurrence is edited through its series
            }

            if (task != null)
            {
                OpenEditor(AppController.CopyOf(task), false);
            }
        }

        private static string? IdOf(object sender) => (sender as FrameworkElement)?.Tag as string;

        // Header and Today

        private void SyncNow_Click(object sender, RoutedEventArgs e) => _host.SyncNow();

        private void AddTask_Click(object sender, RoutedEventArgs e) => _host.AddTask();

        private void AddLunch_Click(object sender, RoutedEventArgs e)
        {
            var problem = Controller.AddLunch(SelectedMinutes(LunchTime) ?? 12 * 60, SelectedMinutes(LunchLength) ?? Lunch.DefaultMinutes);
            LunchError.Text = problem ?? string.Empty;
            LunchError.Visibility = problem == null ? Visibility.Collapsed : Visibility.Visible;
        }

        private void EditTask_Click(object sender, RoutedEventArgs e)
        {
            var id = IdOf(sender);
            if (id != null)
            {
                OpenTask(id);
            }
        }

        private void ReviewDone_Click(object sender, RoutedEventArgs e)
        {
            var id = IdOf(sender);
            if (id != null)
            {
                Controller.SetDone(id, true);
            }
        }

        private void ReviewNotDone_Click(object sender, RoutedEventArgs e)
        {
            var id = IdOf(sender);
            if (id != null)
            {
                Controller.MarkNotDone(id);
            }
        }

        // Tasks

        private void Done_Click(object sender, RoutedEventArgs e)
        {
            var id = IdOf(sender);
            if (id != null && sender is CheckBox box)
            {
                Controller.SetDone(id, box.IsChecked == true);
            }
        }

        private void TaskFilter_Changed(object sender, RoutedEventArgs e)
        {
            if (TaskSearch == null || FilterDone == null)
            {
                return;
            }

            Controller.SetTaskFilter(FilterDone.IsChecked == true, TaskSearch.Text);
        }

        // Editor

        private void FillStaticChoices()
        {
            EdHours.ItemsSource = Enumerable.Range(0, 9).Select(h => h.ToString(Culture)).ToList();
            EdMinutes.ItemsSource = new[] { "00", "15", "30", "45" };
            EdTime.ItemsSource = Enumerable.Range(0, 96).Select(i => new Choice<int>(i * 15, TimeLabel(i * 15))).ToList();
            LunchTime.ItemsSource = Enumerable.Range(0, 96).Select(i => new Choice<int>(i * 15, TimeLabel(i * 15))).ToList();
            SelectMinutes(LunchTime, 12 * 60);
            LunchLength.ItemsSource = new[] { 30, 45, 60, 75, 90, 120 }.Select(m => new Choice<int>(m, DurationText.Format(m))).ToList();
            SelectMinutes(LunchLength, Lunch.DefaultMinutes);
            EdRpTime.ItemsSource = Enumerable.Range(0, 96).Select(i => new Choice<int>(i * 15, TimeLabel(i * 15))).ToList();
            EdRpDayOfMonth.ItemsSource = Enumerable.Range(1, 31).Select(d => d.ToString(Culture)).ToList();
            EdRpWeek.ItemsSource = new[] { "first", "second", "third", "fourth", "last" };
            EdRpPatternDay.ItemsSource = WeekOrder.Select(d => Culture.DateTimeFormat.GetDayName(d)).ToList();
        }

        private static readonly DayOfWeek[] WeekOrder = { DayOfWeek.Monday, DayOfWeek.Tuesday, DayOfWeek.Wednesday, DayOfWeek.Thursday, DayOfWeek.Friday, DayOfWeek.Saturday, DayOfWeek.Sunday };

        private CheckBox[] RepeatDayBoxes => new[] { EdRpMon, EdRpTue, EdRpWed, EdRpThu, EdRpFri, EdRpSat, EdRpSun };

        private void LoadRepeat(TaskItem task, DateTime today)
        {
            var r = task.Recurrence;
            (r == null ? EdRpNone
                : r.Kind == RecurrenceKind.Daily ? EdRpDaily
                : r.Kind == RecurrenceKind.Weekly ? EdRpWeekly
                : r.Kind == RecurrenceKind.MonthlyByDate ? EdRpMonthDate
                : r.Kind == RecurrenceKind.MonthlyByPattern ? EdRpMonthPattern
                : EdRpMonthLast).IsChecked = true;
            var days = r?.Days ?? new List<DayOfWeek> { today.DayOfWeek };
            for (var i = 0; i < 7; i++)
            {
                RepeatDayBoxes[i].IsChecked = days.Contains(WeekOrder[i]);
            }

            EdRpDayOfMonth.SelectedIndex = Math.Max(1, Math.Min(31, r?.DayOfMonth ?? today.Day)) - 1;
            EdRpWeek.SelectedIndex = Math.Max(1, Math.Min(Recurrence.LastWeek, r?.WeekOfMonth ?? ((today.Day - 1) / 7 + 1))) - 1;
            EdRpPatternDay.SelectedIndex = Array.IndexOf(WeekOrder, r?.PatternDay ?? today.DayOfWeek);
            EdRpPreferred.IsChecked = r?.PreferredStartMinutes != null;
            SelectMinutes(EdRpTime, r?.PreferredStartMinutes ?? Controller.Rules.DayStartMinutes);
            EdRpStart.SelectedDate = r?.StartDate.Date ?? today;
            EdRpHasEnd.IsChecked = r?.EndDate != null;
            EdRpEnd.SelectedDate = r?.EndDate?.Date ?? today.AddMonths(3);
        }

        /// <summary>The rule the editor shows, or null for "Does not repeat".</summary>
        private RecurrenceRule? RepeatFromEditor()
        {
            if (EdRpNone.IsChecked == true)
            {
                return null;
            }

            var today = CalendarWindow.LocalToday(DateTime.UtcNow, Controller.Zone);
            return new RecurrenceRule
            {
                Kind = EdRpDaily.IsChecked == true ? RecurrenceKind.Daily
                    : EdRpWeekly.IsChecked == true ? RecurrenceKind.Weekly
                    : EdRpMonthDate.IsChecked == true ? RecurrenceKind.MonthlyByDate
                    : EdRpMonthPattern.IsChecked == true ? RecurrenceKind.MonthlyByPattern
                    : RecurrenceKind.MonthlyLastDay,
                Days = WeekOrder.Where((d, i) => RepeatDayBoxes[i].IsChecked == true).ToList(),
                DayOfMonth = Math.Max(0, EdRpDayOfMonth.SelectedIndex) + 1,
                WeekOfMonth = Math.Max(0, EdRpWeek.SelectedIndex) + 1,
                PatternDay = WeekOrder[Math.Max(0, EdRpPatternDay.SelectedIndex)],
                PreferredStartMinutes = EdRpPreferred.IsChecked == true ? SelectedMinutes(EdRpTime) : null,
                StartDate = EdRpStart.SelectedDate?.Date ?? today,
                EndDate = EdRpHasEnd.IsChecked == true ? EdRpEnd.SelectedDate?.Date : null,
            };
        }

        private string TimeLabel(int minutes)
        {
            if (minutes >= 24 * 60)
            {
                return "Midnight";
            }

            var t = new DateTime(2000, 1, 1).AddMinutes(minutes);
            return AgendaBuilder.FormatTimeRange(t, t, Culture);
        }

        private static void SelectMinutes(ComboBox box, int minutes)
        {
            var items = box.ItemsSource as IList<Choice<int>>;
            box.SelectedItem = items?.FirstOrDefault(c => c.Value == minutes);
        }

        private static int? SelectedMinutes(ComboBox box) => (box.SelectedItem as Choice<int>)?.Value;

        private void EditorField_Changed(object sender, RoutedEventArgs e) => UpdateEditorState();

        private void UpdateEditorState()
        {
            if (EdDuePanel == null || EdTime == null || EdHours == null || EdMinutes == null || EdEstimateNote == null)
            {
                return;
            }

            if (EdRpDetails != null && EdRpNone != null)
            {
                var repeats = EdRpNone.IsChecked != true;
                EdRpDetails.Visibility = repeats ? Visibility.Visible : Visibility.Collapsed;
                EdDeadlineSection.Visibility = repeats ? Visibility.Collapsed : Visibility.Visible;
                EdWaitsSection.Visibility = repeats ? Visibility.Collapsed : Visibility.Visible;
                EdRpWeekDays.Visibility = EdRpWeekly.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
                EdRpDayPanel.Visibility = EdRpMonthDate.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
                EdRpPatternPanel.Visibility = EdRpMonthPattern.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
                EdRpTime.IsEnabled = EdRpPreferred.IsChecked == true;
                EdRpEnd.IsEnabled = EdRpHasEnd.IsChecked == true;
                var rule = repeats ? RepeatFromEditor() : null;
                if (rule != null)
                {
                    var problem = Recurrence.Validate(rule, Controller.Rules.WorkDays);
                    EdRpSentence.Text = problem ?? Recurrence.Describe(rule);
                    var today = CalendarWindow.LocalToday(DateTime.UtcNow, Controller.Zone);
                    var next = problem == null ? Recurrence.Next(rule, today > rule.StartDate ? today : rule.StartDate, 5, Controller.Rules.WorkDays) : new List<DateTime>();
                    EdRpPreview.Text = next.Count == 0 ? (problem == null ? "No dates." : string.Empty)
                        : "Next: " + string.Join(", ", next.Select(d => d.ToString("ddd, MMM d", Culture)));
                }
            }

            EdDuePanel.Visibility = EdDlNone.IsChecked == true ? Visibility.Collapsed : Visibility.Visible;
            var at = EdDlAt.IsChecked == true;
            EdAtLabel.Visibility = at ? Visibility.Visible : Visibility.Collapsed;
            EdTime.Visibility = at ? Visibility.Visible : Visibility.Collapsed;
            EdEodText.Visibility = at ? Visibility.Collapsed : Visibility.Visible;
            EdEodText.Text = "by the end of the workday (" + TimeLabel(Controller.Rules.DayEndMinutes) + ")";

            var rules = Controller.Rules;
            var estimate = Math.Max(0, EdHours.SelectedIndex) * 60 + Math.Max(0, EdMinutes.SelectedIndex) * 15;
            EdEstimateNote.Text = estimate == 0 ? "Pick an estimate: 15 minutes to 8 h 45 m."
                : estimate < rules.MinBlockMinutes ? "Shorter than the shortest block: it still gets a " + rules.MinBlockMinutes + "-minute block."
                : estimate > rules.MaxBlockMinutes ? "Planned as blocks of " + rules.MinBlockMinutes + " to " + rules.MaxBlockMinutes + " minutes."
                : "Planned as one block.";
        }

        private void RefreshWaits()
        {
            var tasks = Controller.Tasks;
            var self = _editing?.Id;
            string Title(string id) => tasks.FirstOrDefault(t => t.Id == id)?.Title ?? "(deleted task)";
            EdWaits.ItemsSource = _editWaits.Select(id => new TaskChoice { Id = id, Title = Title(id) }).ToList();
            EdWaitsNone.Visibility = _editWaits.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            EdAddWait.ItemsSource = tasks.Where(t => !t.Done && t.Id != self && !_editWaits.Contains(t.Id))
                .OrderBy(t => t.Title, StringComparer.CurrentCultureIgnoreCase)
                .Select(t => new TaskChoice { Id = t.Id, Title = t.Title }).ToList();
            var waitedBy = tasks.Where(t => self != null && t.WaitsFor != null && t.WaitsFor.Contains(self)).Select(t => t.Title).ToList();
            EdWaitedBy.Text = waitedBy.Count == 0 ? string.Empty : string.Join(", ", waitedBy) + (waitedBy.Count == 1 ? " waits" : " wait") + " for this task.";
            EdWaitedBy.Visibility = waitedBy.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        }

        private void AddWait_Click(object sender, RoutedEventArgs e)
        {
            if (EdAddWait.SelectedItem is TaskChoice choice && !_editWaits.Contains(choice.Id))
            {
                _editWaits.Add(choice.Id);
                RefreshWaits();
            }
        }

        private void RemoveWait_Click(object sender, RoutedEventArgs e)
        {
            var id = IdOf(sender);
            if (id != null)
            {
                _editWaits.Remove(id);
                RefreshWaits();
            }
        }

        private void EditorSave_Click(object sender, RoutedEventArgs e)
        {
            if (_editing == null)
            {
                return;
            }

            var candidate = AppController.CopyOf(_editing);
            candidate.Title = EdTitle.Text;
            candidate.Notes = EdNotes.Text;
            candidate.EstimateMinutes = Math.Max(0, EdHours.SelectedIndex) * 60 + Math.Max(0, EdMinutes.SelectedIndex) * 15;
            candidate.Priority = EdPriHigh.IsChecked == true ? Priority.High : EdPriLow.IsChecked == true ? Priority.Low : Priority.Normal;
            candidate.DeadlineKind = EdDlEod.IsChecked == true ? DeadlineKind.EndOfDay : EdDlAt.IsChecked == true ? DeadlineKind.At : DeadlineKind.None;
            var date = EdDate.SelectedDate?.Date;
            candidate.DeadlineLocal = candidate.DeadlineKind == DeadlineKind.None || date == null ? (DateTime?)null
                : candidate.DeadlineKind == DeadlineKind.At ? date.Value.AddMinutes(SelectedMinutes(EdTime) ?? Controller.Rules.DayEndMinutes)
                : date.Value;
            candidate.WaitsFor = _editWaits.ToList();
            candidate.Recurrence = RepeatFromEditor();
            if (candidate.Recurrence != null)
            {
                candidate.DeadlineKind = DeadlineKind.None; // each occurrence is due by the end of its day
                candidate.DeadlineLocal = null;
                candidate.WaitsFor = new List<string>();
            }

            var errors = Controller.SaveTask(candidate);
            if (errors.Count > 0)
            {
                EdErrors.Text = string.Join(" ", errors);
                EdErrors.Visibility = Visibility.Visible;
                return;
            }

            CloseEditor();
        }

        private void EditorCancel_Click(object sender, RoutedEventArgs e) => CloseEditor();

        private void EditorDelete_Click(object sender, RoutedEventArgs e)
        {
            if (_editing == null || _editingIsNew)
            {
                return;
            }

            var waiters = Controller.WaitersOf(_editing.Id);
            var answer = MessageBox.Show(this,
                "Delete this task and its planned time?" + (waiters == 0 ? string.Empty : "\n\n" + waiters + (waiters == 1 ? " task waits" : " tasks wait") + " for it and will no longer wait.")
                + "\n\nThis cannot be undone.",
                "Delete task", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No);
            if (answer == MessageBoxResult.Yes)
            {
                Controller.DeleteTask(_editing.Id);
                CloseEditor();
            }
        }

        private void CloseEditor()
        {
            _editing = null;
            _editWaits = new List<string>();
            EdTitle.Text = string.Empty;
            EdNotes.Text = string.Empty;
            Show(NavTasks.IsChecked == true ? TasksPage : TodayPage);
        }

        // Week

        private void WeekPrev_Click(object sender, RoutedEventArgs e) => Controller.MoveWeek(-1);

        private void DayPrev_Click(object sender, RoutedEventArgs e) => Controller.MoveDay(-1);

        private void DayNext_Click(object sender, RoutedEventArgs e) => Controller.MoveDay(1);

        private void DayToday_Click(object sender, RoutedEventArgs e) => Controller.MoveDay(0);

        private void WeekThis_Click(object sender, RoutedEventArgs e) => Controller.MoveWeek(0);

        private void WeekNext_Click(object sender, RoutedEventArgs e) => Controller.MoveWeek(1);

        // Settings

        private CheckBox[] WorkDayBoxes => new[] { WdSun, WdMon, WdTue, WdWed, WdThu, WdFri, WdSat }; // indexed by DayOfWeek

        private void LoadSettingsFields(PlanningRules? rules = null)
        {
            var r = rules ?? Controller.Rules;
            for (var d = 0; d < 7; d++)
            {
                WorkDayBoxes[d].IsChecked = r.WorkDays.Contains((DayOfWeek)d);
            }

            var starts = Enumerable.Range(0, 48).Select(i => i * 30).ToList();
            var ends = Enumerable.Range(1, 48).Select(i => i * 30).ToList();
            if (!starts.Contains(r.DayStartMinutes))
            {
                starts.Add(r.DayStartMinutes);
            }

            if (!ends.Contains(r.DayEndMinutes))
            {
                ends.Add(r.DayEndMinutes);
            }

            SetDayStart.ItemsSource = starts.OrderBy(m => m).Select(m => new Choice<int>(m, TimeLabel(m))).ToList();
            SetDayEnd.ItemsSource = ends.OrderBy(m => m).Select(m => new Choice<int>(m, TimeLabel(m))).ToList();
            SelectMinutes(SetDayStart, r.DayStartMinutes);
            SelectMinutes(SetDayEnd, r.DayEndMinutes);

            var zones = TimeZoneInfo.GetSystemTimeZones().Select(z => new Choice<string>(z.Id, z.DisplayName)).ToList();
            SetZone.ItemsSource = zones;
            SetZone.SelectedItem = zones.FirstOrDefault(z => z.Value == Controller.Zone.Id);

            SetMin.Text = r.MinBlockMinutes.ToString(Culture);
            SetMax.Text = r.MaxBlockMinutes.ToString(Culture);
            SetGap.Text = r.GapMinutes.ToString(Culture);
            SetBuffer.Text = r.MeetingBufferMinutes.ToString(Culture);
            SetKeepFree.Text = r.KeepFreePercent.ToString(Culture);
            SetProtect.Text = r.ProtectMinutes.ToString(Culture);
            SetErrors.Visibility = Visibility.Collapsed;
            SetSaved.Visibility = Visibility.Collapsed;
            ShowBookingMode();
        }

        private void SaveRules_Click(object sender, RoutedEventArgs e)
        {
            SetSaved.Visibility = Visibility.Collapsed;
            var numbers = new[] { SetMin, SetMax, SetGap, SetBuffer, SetKeepFree, SetProtect }
                .Select(box => int.TryParse(box.Text.Trim(), NumberStyles.Integer, Culture, out var v) ? v : (int?)null).ToList();
            if (numbers.Any(n => n == null) || SetDayStart.SelectedItem == null || SetDayEnd.SelectedItem == null)
            {
                ShowSettingsErrors(new[] { "Enter whole numbers, and pick when the day starts and ends." });
                return;
            }

            var rules = new PlanningRules
            {
                WorkDays = Enumerable.Range(0, 7).Where(d => WorkDayBoxes[d].IsChecked == true).Select(d => (DayOfWeek)d).ToList(),
                DayStartMinutes = SelectedMinutes(SetDayStart)!.Value,
                DayEndMinutes = SelectedMinutes(SetDayEnd)!.Value,
                MinBlockMinutes = numbers[0]!.Value,
                MaxBlockMinutes = numbers[1]!.Value,
                GapMinutes = numbers[2]!.Value,
                MeetingBufferMinutes = numbers[3]!.Value,
                KeepFreePercent = numbers[4]!.Value,
                ProtectMinutes = numbers[5]!.Value,
            };
            var errors = Controller.SaveSchedule(rules, (SetZone.SelectedItem as Choice<string>)?.Value ?? string.Empty);
            if (errors.Count > 0)
            {
                ShowSettingsErrors(errors);
                return;
            }

            SetErrors.Visibility = Visibility.Collapsed;
            SetSaved.Visibility = Visibility.Visible;
        }

        private void DefaultRules_Click(object sender, RoutedEventArgs e)
        {
            var zone = SetZone.SelectedItem;
            LoadSettingsFields(new PlanningRules());
            SetZone.SelectedItem = zone;
            SetSaved.Visibility = Visibility.Collapsed;
        }

        private void ShowSettingsErrors(IEnumerable<string> errors)
        {
            SetErrors.Text = string.Join(" ", errors);
            SetErrors.Visibility = Visibility.Visible;
        }

        // Changes to Outlook (M2): pause, booking switch, write test, removal

        private MainViewModel Vm => (MainViewModel)DataContext;

        private void Pause_Click(object sender, RoutedEventArgs e) => Controller.SetPaused(!Controller.IsPaused);

        private void ShowBookingMode()
        {
            ModePreview.IsChecked = !Controller.IsBooking;
            ModeBook.IsChecked = Controller.IsBooking;
        }

        private void ModeBook_Click(object sender, RoutedEventArgs e)
        {
            if (Controller.IsBooking)
            {
                return;
            }

            var answer = MessageBox.Show(this,
                "Book task time in Outlook?\n\nTask Planner will create, move and delete its own appointments in your primary calendar: Private, Busy, category \"Task Planner\", no attendees, no reminder. "
                + "It never changes anything it did not create. You can pause it at any time, or switch back to Preview only.",
                "Book task time in Outlook", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No);
            if (answer == MessageBoxResult.Yes)
            {
                var refusal = Controller.SetBooking(true);
                if (refusal != null)
                {
                    MessageBox.Show(this, refusal, "Book task time in Outlook", MessageBoxButton.OK, MessageBoxImage.Information);
                }
            }

            ShowBookingMode();
        }

        private void ModePreview_Click(object sender, RoutedEventArgs e)
        {
            if (!Controller.IsBooking)
            {
                return;
            }

            var answer = MessageBox.Show(this,
                "Stop booking and go back to Preview only?\n\nAppointments already booked stay in Outlook. To take them out, use Remove future Task Planner events.",
                "Preview only", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No);
            if (answer == MessageBoxResult.Yes)
            {
                Controller.SetBooking(false);
            }

            ShowBookingMode();
        }

        private async void RunStep(string step)
        {
            Vm.WriteTestOk = false;
            Vm.WriteTestMessage = "Working...";
            Vm.CanCreateTest = Vm.CanMoveTest = Vm.CanDeleteTest = Vm.CanResetTest = false;
            try
            {
                var result = await Controller.RunWriteTestStepAsync(step);
                Vm.WriteTestOk = result.Ok;
                Vm.WriteTestMessage = result.Message;
            }
            catch (Exception ex)
            {
                Vm.WriteTestOk = false;
                Vm.WriteTestMessage = "The step did not finish (" + ex.GetType().Name + "). Details are in the log.";
                _host.LogFailure("write-test", ex);
                Controller.UpdateModeView();
            }

            ShowBookingMode();
        }

        private void WriteTestCreate_Click(object sender, RoutedEventArgs e) => RunStep("create");

        private void WriteTestMove_Click(object sender, RoutedEventArgs e) => RunStep("move");

        private void WriteTestDelete_Click(object sender, RoutedEventArgs e) => RunStep("delete");

        private void WriteTestReset_Click(object sender, RoutedEventArgs e)
        {
            Vm.WriteTestOk = true;
            Vm.WriteTestMessage = Controller.ResetWriteTest();
            ShowBookingMode();
        }

        private async void RemoveEvents_Click(object sender, RoutedEventArgs e)
        {
            var events = Controller.FutureBookedEvents();
            if (events.Count == 0)
            {
                Vm.RemovalMessage = "There are no future Task Planner events to remove.";
                return;
            }

            var lines = events.Take(15).Select(ev => ev.StartLocal.ToString("ddd, MMM d", Culture) + ", " + AgendaBuilder.FormatTimeRange(ev.StartLocal, ev.EndLocal, Culture) + "  " + ev.Title).ToList();
            if (events.Count > 15)
            {
                lines.Add("and " + (events.Count - 15) + " more");
            }

            var answer = MessageBox.Show(this,
                "Delete these " + events.Count + " future Task Planner " + (events.Count == 1 ? "event" : "events") + " from Outlook?\n\n" + string.Join("\n", lines)
                + "\n\nBooking will be switched off (Preview only), so they are not booked again. Nothing else is touched.",
                "Remove future Task Planner events", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No);
            if (answer != MessageBoxResult.Yes)
            {
                return;
            }

            Vm.RemovalMessage = "Removing...";
            try
            {
                Vm.RemovalMessage = await Controller.RemoveFutureEventsAsync(events.Select(ev => ev.BlockId).ToList());
            }
            catch (Exception ex)
            {
                Vm.RemovalMessage = "Removal did not finish (" + ex.GetType().Name + "). Details are in the log.";
                _host.LogFailure("remove-events", ex);
            }

            ShowBookingMode();
        }

        // Account, startup, troubleshooting (unchanged from v0.1)

        private void SignIn_Click(object sender, RoutedEventArgs e) => _host.Reconnect();

        private void UseBrowser_Click(object sender, RoutedEventArgs e) => _host.UseBrowserSignIn();

        private void SignOut_Click(object sender, RoutedEventArgs e) => _host.SignOut();

        private void Rebind_Click(object sender, RoutedEventArgs e) => _host.Rebind();

        private void Setup_Click(object sender, RoutedEventArgs e) => _host.ShowSetup();

        private void StartAtSignIn_Click(object sender, RoutedEventArgs e) => _host.SetStartAtSignIn(((CheckBox)sender).IsChecked == true);

        private void ExportLogs_Click(object sender, RoutedEventArgs e) => _host.ExportLogs();

        // Settings › Appearance (SPEC section 9)

        private void RefreshThemeChoices()
        {
            ThemeChoices.Children.Clear();
            var current = Controller.ThemePreference;
            foreach (var choice in Infrastructure.Themes.ThemeCatalog.Choices)
            {
                var button = new RadioButton { Content = choice.Value, GroupName = "Theme", Tag = choice.Key, IsChecked = choice.Key == current };
                button.SetResourceReference(StyleProperty, "TP.Segment");
                button.Checked += (s, e) => _host.SetTheme((string)((FrameworkElement)s).Tag);
                ThemeChoices.Children.Add(button);
            }
        }

        // Settings › Backup and restore (SPEC section 13)

        internal void RefreshBackupList()
        {
            BackupList.ItemsSource = Controller.Backups().Select(b => new Choice<string>(b.Folder, BackupLabel(b))).ToList();
            BackupList.SelectedIndex = BackupList.Items.Count > 0 ? 0 : -1;
        }

        private string BackupLabel(Infrastructure.Storage.BackupEntry b)
        {
            var when = TimeZoneInfo.ConvertTimeFromUtc(b.SavedUtc, Controller.Zone).ToString("ddd, MMM d, h:mm tt", Culture);
            var kind = b.Name.StartsWith(Infrastructure.Storage.BackupService.PreUpgradePrefix, StringComparison.Ordinal) ? "before an update"
                : b.Name.StartsWith(Infrastructure.Storage.BackupService.PreRestorePrefix, StringComparison.Ordinal) ? "before a restore"
                : "daily";
            return when + " (" + kind + ")";
        }

        private void ShowBackupResult(string text)
        {
            BackupResult.Text = text;
            BackupResult.Visibility = Visibility.Visible;
        }

        private void ExportWeek_Click(object sender, RoutedEventArgs e)
            => ExportWeek(ExportWeekDate.SelectedDate ?? DateTime.Today, text => { ExportWeekResult.Text = text; ExportWeekResult.Visibility = Visibility.Visible; });

        private void ExportShownWeek_Click(object sender, RoutedEventArgs e)
            => ExportWeek(Controller.ShownWeekStart, text => { if (!text.EndsWith("...", StringComparison.Ordinal)) MessageBox.Show(this, text, "Export a week", MessageBoxButton.OK, MessageBoxImage.Information); });

        /// <summary>Weekly export (v1.1): the app's own events for the week holding <paramref name="anyDay"/>, saved where the owner chooses.</summary>
        private async void ExportWeek(DateTime anyDay, Action<string> show)
        {
            var weekStart = WeekView.StartOfWeek(anyDay.Date);
            string path;
            using (var dialog = new System.Windows.Forms.SaveFileDialog
            {
                Title = "Export the week of " + weekStart.ToString("MMMM d, yyyy", System.Globalization.CultureInfo.CurrentCulture),
                FileName = WeekExport.FileName(weekStart),
                Filter = "CSV file (*.csv)|*.csv",
                DefaultExt = "csv",
                OverwritePrompt = true,
            })
            {
                if (dialog.ShowDialog() != System.Windows.Forms.DialogResult.OK)
                {
                    return;
                }

                path = dialog.FileName;
            }

            try
            {
                show("Reading the week from your calendar...");
                show(await Controller.ExportWeekAsync(weekStart, path));
            }
            catch (Exception ex) when (ex is System.IO.IOException || ex is UnauthorizedAccessException)
            {
                show("Could not save the export: " + ex.Message);
            }
            catch (Exception ex)
            {
                show("Could not export the week (" + ex.GetType().Name + ").");
            }
        }

        private void SaveBackup_Click(object sender, RoutedEventArgs e)
        {
            using (var dialog = new System.Windows.Forms.FolderBrowserDialog { Description = "Choose a folder for the Task Planner backup, such as OneDrive for Business." })
            {
                if (dialog.ShowDialog() != System.Windows.Forms.DialogResult.OK)
                {
                    return;
                }

                try
                {
                    ShowBackupResult("Saved to " + Controller.SaveBackupTo(dialog.SelectedPath) + ".");
                }
                catch (Exception ex) when (ex is System.IO.IOException || ex is UnauthorizedAccessException)
                {
                    ShowBackupResult("Could not save the copy: " + ex.Message);
                }
            }
        }

        private void RestoreBackup_Click(object sender, RoutedEventArgs e)
        {
            if (BackupList.SelectedItem is Choice<string> choice)
            {
                Restore(choice.Value, choice.ToString());
            }
        }

        private void RestoreFromFolder_Click(object sender, RoutedEventArgs e)
        {
            using (var dialog = new System.Windows.Forms.FolderBrowserDialog { Description = "Choose a Task Planner backup folder (it holds tasks.json)." })
            {
                if (dialog.ShowDialog() == System.Windows.Forms.DialogResult.OK)
                {
                    Restore(dialog.SelectedPath, dialog.SelectedPath);
                }
            }
        }

        private void Restore(string folder, string label)
        {
            var answer = MessageBox.Show(this,
                "Restore the backup from " + label + "?\n\nBooking is paused first, and a copy of your current tasks is kept. Nothing in Outlook is deleted automatically.",
                "Restore backup", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No);
            if (answer != MessageBoxResult.Yes)
            {
                return;
            }

            try
            {
                ShowBackupResult(Controller.RestoreBackup(folder));
            }
            catch (Exception ex) when (ex is System.IO.IOException || ex is UnauthorizedAccessException
                || ex is Infrastructure.Storage.DataFileCorruptException || ex is Infrastructure.Storage.NewerDataFormatException)
            {
                ShowBackupResult("Not restored: " + ex.Message);
            }

            RefreshBackupList();
        }

        private void OpenLogs_Click(object sender, RoutedEventArgs e) => _host.OpenLogsFolder();

        private void CopyDiagnostics_Click(object sender, RoutedEventArgs e) => _host.CopyDiagnostics();
    }
}
