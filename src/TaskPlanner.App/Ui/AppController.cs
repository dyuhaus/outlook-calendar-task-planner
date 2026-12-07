using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Threading;
using Microsoft.Win32;
using TaskPlanner.App.Auth;
using TaskPlanner.Core.Calendar;
using TaskPlanner.Core.Identity;
using TaskPlanner.Core.Planning;
using TaskPlanner.Core.Safety;
using TaskPlanner.Core.Views;
using TaskPlanner.Infrastructure.Diagnostics;
using TaskPlanner.Infrastructure.Graph;
using TaskPlanner.Infrastructure.Logging;
using TaskPlanner.Infrastructure.Storage;
using TaskPlanner.Infrastructure.Sync;

namespace TaskPlanner.App.Ui
{
    /// <summary>
    /// The M1 cycle (SPEC section 9, "Sync"): sign in, identify the primary calendar, check the account binding (C8), then
    /// the dry-run sync: read the planning window (calendarView, every page), plan, keep the plan, and pass every intended
    /// write through the safety gate, which refuses them all (C10). Nothing is written: there is no write path, and the
    /// HTTP pipeline refuses every method but GET. Runs on the UI thread; one cycle at a time.
    /// </summary>
    internal sealed partial class AppController : IDisposable
    {
        private readonly AppPaths _paths;
        private readonly AppSettings _settings;
        private readonly ILog _log;
        private readonly SensitiveValues _sensitive;
        private readonly MainViewModel _vm;
        private readonly Func<IntPtr> _parentWindow;
        private readonly Action<string, string> _notify;
        private readonly Func<string> _themeName;
        private readonly SemaphoreSlim _gate = new SemaphoreSlim(1, 1);
        private readonly DispatcherTimer _timer;
        private readonly DispatcherTimer _clock;
        private readonly DispatcherTimer _afterResume;
        private readonly Dispatcher _dispatcher;
        private readonly TasksFile _tasks;
        private SignInService? _signIn;
        private GraphReader? _reader;
        private GraphWriter? _writer;
        private IReadOnlyDictionary<string, string> _writeTitles = new Dictionary<string, string>();
        private bool _authStopped;
        private volatile bool _pausedFlag;
        private volatile bool _bookingFlag;
        private bool _reconnectRequested;
        private int _sessionCreated;
        private int _sessionMoved;
        private int _sessionDeleted;
        private int _sessionRenamed;
        private ObservedAccount? _observed;
        private BindingCheckResult? _binding;
        private SyncOutcome? _lastOutcome;
        private IReadOnlyDictionary<string, string> _titles = new Dictionary<string, string>();
        private DateTime? _lastReadUtc;
        private bool _signInNotified;
        private bool _signedOut;
        private bool _replanRequested;
        private int _taskVersion;
        private HashSet<string> _notifiedAtRisk = new HashSet<string>(StringComparer.Ordinal);
        private TimeZoneInfo _zone;
        private DateTime _weekStart;
        private bool _showDone;
        private string _search = string.Empty;
        private bool _tasksSaveFailed;

        public AppController(AppPaths paths, AppSettings settings, TasksFile tasks, ILog log, SensitiveValues sensitive, MainViewModel vm, Func<IntPtr> parentWindow,
            Action<string, string> notify, Func<string> themeName)
        {
            _paths = paths;
            _settings = settings;
            _tasks = tasks;
            _log = log;
            _sensitive = sensitive;
            _vm = vm;
            _parentWindow = parentWindow;
            _notify = notify;
            _themeName = themeName;
            _zone = ResolveZone(settings.TimeZoneId);
            _authStopped = settings.WritesStoppedByAuth;
            _pausedFlag = settings.Paused;
            _bookingFlag = settings.BookingEnabled;
            _vm.StartAtSignIn = settings.StartAtSignIn;
            _timer = new DispatcherTimer { Interval = TimeSpan.FromMinutes(5) };
            _timer.Tick += async (s, e) => await RefreshAsync(false);

            // Keeps "now", past and "won't be moved" current between syncs. Redraws only; reads nothing.
            _clock = new DispatcherTimer { Interval = TimeSpan.FromMinutes(1) };
            _clock.Tick += (s, e) => RedrawOnTick();
            _weekStart = WeekView.StartOfWeek(CalendarWindow.LocalToday(DateTime.UtcNow, _zone));

            // SPEC section 9, "Sync": also on resume from sleep, once the network has had a moment to come back.
            _dispatcher = Dispatcher.CurrentDispatcher;
            _afterResume = new DispatcherTimer { Interval = TimeSpan.FromSeconds(30) };
            _afterResume.Tick += async (s, e) =>
            {
                _afterResume.Stop();
                RedrawOnTick();
                await RefreshAsync(false);
            };
            SystemEvents.PowerModeChanged += OnPowerModeChanged;
        }

        /// <summary>Raised with the week to draw whenever the plan, the clock or the selected week changes.</summary>
        public event Action<WeekModel, PlannerSnapshot>? WeekReady;

        public IReadOnlyList<TaskItem> Tasks => _tasks.Tasks;

        public PlanningRules Rules => _settings.Rules;

        public TimeZoneInfo Zone => _zone;

        public bool IsConfigured => !string.IsNullOrEmpty(_settings.TenantId) && !string.IsNullOrEmpty(_settings.ClientId);

        public string? TenantId => _settings.TenantId;

        public string? ClientId => _settings.ClientId;

        public bool CanRebind => _binding != null && _observed != null && BindingCheck.CanRebind(_binding, _observed, _settings.TenantId ?? string.Empty);

        public void Start()
        {
            _timer.Start();
            _clock.Start();
            UpdateModeView();
            Present();
            if (!IsConfigured)
            {
                SetBanner("Task Planner needs the tenant ID and client ID of its app registration.", BannerAction.Setup);
                SetStatus("Setup needed", "warn");
            }

            UpdateAbout();
        }

        /// <summary>Saves the IDs from the first-run screen. A different tenant later shows as an account mismatch (C8). Waits for a running sync first.</summary>
        public async Task ConfigureAsync(string tenantId, string clientId)
        {
            await _gate.WaitAsync();
            try
            {
                var changed = !string.Equals(_settings.TenantId, tenantId, StringComparison.OrdinalIgnoreCase) || !string.Equals(_settings.ClientId, clientId, StringComparison.OrdinalIgnoreCase);
                _settings.TenantId = tenantId;
                _settings.ClientId = clientId;
                Save();
                _log.Info("Setup", "setup.saved", LogField.Of("changed", changed));
                if (changed)
                {
                    _reader?.Dispose();
                    _reader = null;
                    _writer?.Dispose();
                    _writer = null;
                    _signIn = null;
                }
            }
            finally
            {
                _gate.Release();
            }

            ClearBanner();
            UpdateAbout();
        }

        /// <summary>One cycle. <paramref name="interactive"/> is true only for a user action, which may show a sign-in prompt.</summary>
        public async Task RefreshAsync(bool interactive)
        {
            if (!IsConfigured || (_signedOut && !interactive))
            {
                return;
            }

            // A user action waits for a running cycle; a timer tick skips if one is running.
            if (interactive)
            {
                await _gate.WaitAsync();
            }
            else if (!await _gate.WaitAsync(0))
            {
                return;
            }

            _vm.IsWorking = true;
            _replanRequested = false;
            try
            {
                _signedOut = false;
                await CycleAsync(interactive);
            }
            catch (Exception ex)
            {
                _log.Exception(LogLevel.Error, "Sync", "refresh.failed", ex);
                SetStatus("Something went wrong", "warn");
                SetBanner("Something went wrong. Details are in the log (Settings › Export logs).", BannerAction.SignIn);
            }
            finally
            {
                _vm.IsWorking = false;
                _gate.Release();
                UpdateAbout();
            }

            if (_replanRequested && !_signedOut)
            {
                await RefreshAsync(false); // a task or rule changed while this cycle ran
            }
        }

        /// <summary>A task or rule changed: sync again (SPEC section 9: "at ... any edit"). If a cycle is running, it runs once more after.</summary>
        public void RequestReplan()
        {
            if (!IsConfigured || _signedOut)
            {
                return;
            }

            _replanRequested = true;
            _ = RefreshAsync(false);
        }

        public TaskItem NewTask() => new TaskItem
        {
            Id = Guid.NewGuid().ToString("N"),
            CreatedUtc = DateTime.UtcNow,
            EstimateMinutes = 60,
            Priority = Priority.Normal,
        };

        public TaskItem? FindTask(string id) => _tasks.Tasks.FirstOrDefault(t => t.Id == id);

        /// <summary>Adds or replaces a task. Returns the reasons it was refused, or nothing when saved.</summary>
        public IReadOnlyList<string> SaveTask(TaskItem candidate)
        {
            candidate.Title = (candidate.Title ?? string.Empty).Trim();
            candidate.Notes = (candidate.Notes ?? string.Empty).Trim();
            candidate.WaitsFor = (candidate.WaitsFor ?? new List<string>()).Distinct(StringComparer.Ordinal).ToList();
            var errors = TaskValidation.Validate(candidate, _tasks.Tasks);
            if (errors.Count > 0)
            {
                return errors;
            }

            _sensitive.Add(candidate.Title); // before anything could log: titles and notes never reach a log
            _sensitive.Add(candidate.Notes);
            var index = _tasks.Tasks.FindIndex(t => t.Id == candidate.Id);
            if (index < 0)
            {
                _tasks.Tasks.Add(candidate);
            }
            else
            {
                _tasks.Tasks[index] = candidate;
            }

            if (candidate.Recurrence != null || index >= 0)
            {
                RefreshSeries(); // a series' occurrences follow its edit at once, from today on
            }

            TasksChanged(index < 0 ? "task.created" : "task.changed", candidate.Id);
            return errors;
        }

        /// <summary>
        /// "Add lunch" (SPEC section 9, Lunch): today, at a fixed time, as an Out of Office appointment. Refused over a
        /// meeting from the latest complete read. Returns why it was refused, or null.
        /// </summary>
        public string? AddLunch(int startMinutes, int lengthMinutes, DateTime? date = null)
        {
            var read = _lastOutcome?.Read;
            if (read == null || _lastOutcome!.ReadOutcome != ReadOutcome.Complete)
            {
                return "Read the calendar first (Sync now), so lunch is not booked over a meeting.";
            }

            var day = date?.Date ?? CalendarWindow.LocalToday(DateTime.UtcNow, _zone);
            var start = TimeZoneInfo.ConvertTimeToUtc(DateTime.SpecifyKind(day.AddMinutes(startMinutes), DateTimeKind.Unspecified), _zone);
            var end = start.AddMinutes(lengthMinutes);
            var busy = EventMap.Meetings(read.Events, _tasks.Booked)
                .Where(e => !e.IsCancelled && e.Kind != EventKind.SeriesMaster && FreeBusy.BlocksTime(e.ShowAs))
                .Select(e => (S: e.StartUtc, E: e.EndUtc));
            var problem = Lunch.Check(start, end, DateTime.UtcNow, busy, _tasks.Tasks);
            if (problem != null)
            {
                return problem;
            }

            var lunch = Lunch.Create(Guid.NewGuid().ToString("N"), start, end, DateTime.UtcNow);
            _tasks.Tasks.Add(lunch);
            TasksChanged("lunch.added", lunch.Id);
            return null;
        }

        /// <summary>Deletes a task and its planned blocks. Tasks that waited for it stop waiting.</summary>
        public void DeleteTask(string id)
        {
            if (_tasks.Tasks.RemoveAll(t => t.Id == id) == 0)
            {
                return;
            }

            foreach (var other in _tasks.Tasks)
            {
                other.WaitsFor?.RemoveAll(w => w == id);
            }

            _tasks.Blocks.RemoveAll(b => b.TaskId == id);
            TasksChanged("task.deleted", id);
        }

        /// <summary>Done or reopened (SPEC section 9, "Completion"). Done drops the task's future blocks at the next plan.</summary>
        public void SetDone(string id, bool done)
        {
            var task = FindTask(id);
            if (task == null || task.Done == done)
            {
                return;
            }

            task.Done = done;
            task.DoneUtc = done ? DateTime.UtcNow : (DateTime?)null;
            TasksChanged(done ? "task.done" : "task.reopened", id);
        }

        /// <summary>"Not done": the blocks so far no longer count, so the full estimate goes back in the queue.</summary>
        public void MarkNotDone(string id)
        {
            var task = FindTask(id);
            if (task == null)
            {
                return;
            }

            task.WorkResetUtc = DateTime.UtcNow;
            TasksChanged("task.not-done", id);
        }

        public int WaitersOf(string id) => _tasks.Tasks.Count(t => t.WaitsFor != null && t.WaitsFor.Contains(id));

        /// <summary>Settings › Work schedule and Planning rules. Returns the reasons they were refused, or nothing when saved.</summary>
        public IReadOnlyList<string> SaveSchedule(PlanningRules rules, string timeZoneId)
        {
            var errors = RulesValidation.Validate(rules).ToList();
            TimeZoneInfo? zone = null;
            try
            {
                zone = TimeZoneInfo.FindSystemTimeZoneById(timeZoneId);
            }
            catch (Exception)
            {
                errors.Add("Pick a time zone from the list.");
            }

            if (errors.Count > 0 || zone == null)
            {
                return errors;
            }

            var previousRules = _settings.Rules;
            var previousZone = _settings.TimeZoneId;
            _settings.Rules = rules; // replaced, never changed in place: a running sync keeps the object it started with
            _settings.TimeZoneId = zone.Id;
            try
            {
                Save();
            }
            catch (Exception)
            {
                _settings.Rules = previousRules;
                _settings.TimeZoneId = previousZone;
                return new[] { "The settings could not be saved. Details are in the log." };
            }

            _zone = zone;
            _log.Info("Settings", "rules.saved",
                LogField.Of("workDays", string.Join(",", rules.WorkDays.Select(d => d.ToString().Substring(0, 3)))),
                LogField.Of("day", rules.DayStartMinutes + "-" + rules.DayEndMinutes),
                LogField.Of("blocks", rules.MinBlockMinutes + "-" + rules.MaxBlockMinutes),
                LogField.Of("gap", rules.GapMinutes),
                LogField.Of("buffer", rules.MeetingBufferMinutes),
                LogField.Of("keepFree", rules.KeepFreePercent),
                LogField.Of("protect", rules.ProtectMinutes),
                LogField.Of("zone", zone.Id));
            Present();
            UpdateAbout();
            RequestReplan();
            return errors;
        }

        /// <summary>The main window's size (v0.3.1) and place (v0.3.2) kept from last time. Null until kept.</summary>
        public (double? Width, double? Height, double? Left, double? Top, bool Maximized) SavedWindowSize =>
            (_settings.WindowWidth, _settings.WindowHeight, _settings.WindowLeft, _settings.WindowTop, _settings.WindowMaximized);

        /// <summary>On the UI thread, when the window is hidden or the app exits: keeps the window's size and place in settings.json. Maximized null = unchanged.</summary>
        public void KeepWindowSize(double width, double height, double left, double top, bool? maximized)
        {
            var w = Math.Round(width);
            var h = Math.Round(height);
            var l = Math.Round(left);
            var t = Math.Round(top);
            var max = maximized ?? _settings.WindowMaximized;
            if (_settings.WindowWidth == w && _settings.WindowHeight == h && _settings.WindowLeft == l && _settings.WindowTop == t && _settings.WindowMaximized == max)
            {
                return;
            }

            _settings.WindowWidth = w;
            _settings.WindowHeight = h;
            _settings.WindowLeft = l;
            _settings.WindowTop = t;
            _settings.WindowMaximized = max;
            TrySave();
        }

        /// <summary>Booking really runs only after the write test passed on this PC (owner decision 2026-11-19).</summary>
        public bool IsBooking => _settings.BookingEnabled && WriteTestPassed;

        public bool IsPaused => _settings.Paused;

        public bool WriteTestPassed => _settings.WriteTest?.Step == WriteTestStep.Passed;

        public WriteTestStep WriteTestStepNow => _settings.WriteTest?.Step ?? WriteTestStep.NotStarted;

        /// <summary>Pause or resume every write (C10). Logged; survives a restart.</summary>
        public void SetPaused(bool paused)
        {
            if (_settings.Paused == paused)
            {
                return;
            }

            _settings.Paused = paused;
            _pausedFlag = paused; // a running sync stops before its next write (C10)
            TrySave();
            _log.Info("Safety", paused ? "safety.paused" : "safety.resumed", LogField.Of("rule", "C10"), LogField.Of("by", "user"));
            if (!paused)
            {
                ClearBanner();
            }

            UpdateModeView();
            UpdateAbout();
            RequestReplan();
        }

        public string ThemePreference => string.IsNullOrEmpty(_settings.Theme) ? Infrastructure.Themes.ThemeCatalog.MatchWindows : _settings.Theme;

        public void SaveThemePreference(string preference)
        {
            if (Infrastructure.Themes.ThemeCatalog.Choices.All(c => c.Key != preference) || _settings.Theme == preference)
            {
                return;
            }

            _settings.Theme = preference;
            TrySave();
            _log.Info("App", "theme.changed", LogField.Of("theme", preference));
            UpdateAbout();
        }

        /// <summary>Settings › Backup: the app's own copies, newest first.</summary>
        public IReadOnlyList<BackupEntry> Backups() => BackupService.List(_paths);

        /// <summary>The Monday of the week the Week screen shows.</summary>
        public DateTime ShownWeekStart => _weekStart;

        /// <summary>
        /// Weekly export (v1.1): reads the week from the calendar (call 2, read-only), then writes the CSV with the app's events
        /// and the other meetings with their titles (owner decision of 2026-12-07, C6 as revised in SPEC 0.22). Nothing is
        /// written when the read is not complete. Logs counts only, never titles. Returns a line for the screen.
        /// </summary>
        public async Task<string> ExportWeekAsync(DateTime weekStart, string path)
        {
            weekStart = WeekView.StartOfWeek(weekStart.Date);
            var fromUtc = TimeZoneInfo.ConvertTimeToUtc(DateTime.SpecifyKind(weekStart, DateTimeKind.Unspecified), _zone);
            var toUtc = TimeZoneInfo.ConvertTimeToUtc(DateTime.SpecifyKind(weekStart.AddDays(7), DateTimeKind.Unspecified), _zone);
            var read = await WithGraphAsync<CalendarReadResult?>((reader, writer) => reader.ReadCalendarViewAsync(fromUtc, toUtc, CancellationToken.None)!, null);
            if (read == null || read.Outcome != ReadOutcome.Complete)
            {
                _log.Warn("Data", "export.week-not-saved", LogField.Of("reason", read == null ? "signed-out" : "read-incomplete"));
                return read == null ? "Sign in first: the export reads the week from your calendar." : "Could not read that week from your calendar, so nothing was saved. Try again.";
            }

            foreach (var title in read.Titles.Values)
            {
                if (title.Trim().Length >= 4)
                {
                    _sensitive.Add(title); // titles never reach the logger
                }
            }

            var model = WeekExport.Build(weekStart, _zone, DateTime.UtcNow, _tasks.Tasks, _tasks.Booked, _tasks.Blocks, read.Events, read.Titles, _settings.WriteTest?.EventId);
            var temp = path + ".tmp";
            System.IO.File.WriteAllText(temp, WeekExport.ToCsv(model), new System.Text.UTF8Encoding(false)); // ToCsv starts with the byte order mark
            if (System.IO.File.Exists(path))
            {
                System.IO.File.Delete(path);
            }

            System.IO.File.Move(temp, path);
            var meetings = model.Rows.Count(r => r.IsMeeting);
            _log.Info("Data", "export.week", LogField.Of("week", model.WeekStart.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)), LogField.Of("appEvents", model.Rows.Count - meetings),
                LogField.Of("meetings", meetings), LogField.Of("minutes", model.TotalMinutes));
            LastExportRows = model.Rows.Count;
            LastExportMeetings = meetings;
            return "Saved " + model.Rows.Count + (model.Rows.Count == 1 ? " event" : " events") + " (" + meetings + " meetings) for the week of "
                + weekStart.ToString("MMMM d", CultureInfo.CurrentCulture) + " to " + path + ". It holds meeting titles: keep it private.";
        }

        internal int LastExportRows { get; private set; } = -1;

        internal int LastExportMeetings { get; private set; } = -1;

        /// <summary>Settings › Backup › "Save a copy to a folder". Returns the folder made.</summary>
        public string SaveBackupTo(string targetDirectory)
        {
            SaveTasks();
            TrySave();
            var folder = BackupService.SaveCopyTo(_paths, targetDirectory, TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow, _zone));
            _log.Info("Data", "backup.copy-saved");
            return folder;
        }

        /// <summary>
        /// Restore (SPEC section 13): pauses every write, keeps a copy of the current files, loads the chosen backup and
        /// keeps this PC's sign-in and account binding. Appointments booked after the backup are not in its event map: they
        /// are kept as released, so they are never changed or deleted automatically and their time stays busy. Returns a
        /// line for the screen.
        /// </summary>
        public string RestoreBackup(string folder)
        {
            var (restored, restoredSettings) = BackupService.Load(folder); // refuses a newer or damaged file before anything changes
            SetPaused(true);
            SaveTasks();
            TrySave();
            BackupService.CreatePreRestoreBackup(_paths, DateTime.UtcNow);

            var restoredIds = new HashSet<string>(restored.Booked.Select(b => b.BlockId), StringComparer.Ordinal);
            var kept = _tasks.Booked.Where(b => !b.Removed && !restoredIds.Contains(b.BlockId) && b.EndUtc > DateTime.UtcNow).ToList();
            foreach (var b in kept)
            {
                b.Released = true; // for review in Outlook: never written again, still busy time
            }

            _tasks.Tasks = restored.Tasks;
            _tasks.Blocks = restored.Blocks;
            _tasks.Booked = restored.Booked.Concat(kept).ToList();
            TasksFile.RegisterSensitive(_tasks, _sensitive);
            if (restoredSettings != null)
            {
                _settings.Rules = restoredSettings.Rules ?? new PlanningRules(); // the work schedule and rules; sign-in, binding and write test stay this PC's
            }

            TrySave();
            _log.Info("Data", "backup.restored", LogField.Of("tasks", _tasks.Tasks.Count), LogField.Of("keptForReview", kept.Count));
            TasksChanged("task.restored", "-");
            return "Restored. Booking is paused: check Today and Week, then Resume."
                + (kept.Count == 0 ? string.Empty : " " + kept.Count + (kept.Count == 1 ? " appointment" : " appointments")
                    + " booked after this backup " + (kept.Count == 1 ? "was" : "were") + " left as they are: Task Planner will not change them. Delete them in Outlook if you do not need them.");
        }

        /// <summary>Settings › Changes to Outlook. Returns a reason when it cannot be switched on.</summary>
        public string? SetBooking(bool on)
        {
            if (on && !WriteTestPassed)
            {
                return "Run the write test first. Booking can be turned on once it has passed on this PC.";
            }

            if (_settings.BookingEnabled == on)
            {
                return null;
            }

            _settings.BookingEnabled = on;
            _bookingFlag = on; // switching to Preview stops a running sync before its next write (C10)
            TrySave();
            _log.Info("Settings", "booking.changed", LogField.Of("booking", on));
            UpdateModeView();
            Present();
            UpdateAbout();
            RequestReplan();
            return null;
        }

        /// <summary>One write-test step: "create", "move" or "delete" (SPEC section 8). Waits for a running sync.</summary>
        public async Task<WriteTestResult> RunWriteTestStepAsync(string step)
        {
            if (!IsConfigured)
            {
                return new WriteTestResult { Message = "Set up Task Planner first." };
            }

            await _gate.WaitAsync();
            try
            {
                var signIn = await SignIn.SignInAsync(false, CancellationToken.None);
                if (signIn.Status != SignInStatus.SignedIn)
                {
                    ShowSignInProblem(signIn);
                    return new WriteTestResult { Message = "Sign in first, then run the step again. Nothing was written." };
                }

                var reader = Reader();
                var calendar = await reader.GetPrimaryCalendarAsync(CancellationToken.None);
                if (calendar.Outcome != ReadOutcome.Complete)
                {
                    return new WriteTestResult { Message = WriteTestRunner.Describe("C4"), Rule = "C4" };
                }

                CheckBinding(calendar.CalendarId);
                var options = WriteOptions();
                var state = CopyOf(_settings.WriteTest ?? new WriteTestState()); // worked on off the UI thread, then kept
                var now = DateTime.UtcNow;
                WriteTestResult result;
                switch (step)
                {
                    case "create":
                        result = await WriteTestRunner.CreateAsync(reader, Writer(), state, options, now, _log, CancellationToken.None,
                            s => _dispatcher.Invoke(() => SaveWriteTestState(s))); // C5: the block ID is saved before the POST
                        break;
                    case "move":
                        result = await WriteTestRunner.MoveAsync(reader, Writer(), state, options, now, _log, CancellationToken.None);
                        break;
                    default:
                        result = await WriteTestRunner.DeleteAsync(reader, Writer(), state, options, now, _log, CancellationToken.None);
                        break;
                }

                _settings.WriteTest = state;
                TrySave();
                if (result.Rule == "C11")
                {
                    SetAuthStopped(true);
                }

                return result;
            }
            finally
            {
                _gate.Release();
                UpdateModeView();
                UpdateAbout();
            }
        }

        /// <summary>Start the write test over. A test event still in Outlook stays there: the message says so.</summary>
        public string ResetWriteTest()
        {
            var had = _settings.WriteTest?.Step == WriteTestStep.Created || _settings.WriteTest?.Step == WriteTestStep.Moved;
            _settings.WriteTest = new WriteTestState();
            if (_settings.BookingEnabled)
            {
                _settings.BookingEnabled = false; // booking needs a passed test
                _bookingFlag = false;
            }

            TrySave();
            _log.Info("WriteTest", "write-test.reset", LogField.Of("hadEvent", had));
            UpdateModeView();
            UpdateAbout();
            return had ? "Started over. If \"" + WriteTest.Subject + "\" is still in your calendar, delete it by hand." : "Started over.";
        }

        /// <summary>What "Remove future Task Planner events" would delete: local start, end and task title, for the confirmation.</summary>
        public IReadOnlyList<(string BlockId, DateTime StartLocal, DateTime EndLocal, string Title)> FutureBookedEvents() =>
            FutureEventRemover.List(_tasks, DateTime.UtcNow)
                .Select(b => (b.BlockId, TimeZoneInfo.ConvertTimeFromUtc(b.StartUtc, _zone), TimeZoneInfo.ConvertTimeFromUtc(b.EndUtc, _zone), FindTask(b.TaskId)?.Title ?? "(deleted task)"))
                .ToList();

        /// <summary>Settings › Remove future Task Planner events (SPEC section 13). Switches booking off first, so nothing is booked again.</summary>
        public async Task<string> RemoveFutureEventsAsync(IReadOnlyCollection<string> confirmedBlockIds)
        {
            if (!IsConfigured)
            {
                return "Set up Task Planner first.";
            }

            var wasBooking = _settings.BookingEnabled;
            if (wasBooking)
            {
                _settings.BookingEnabled = false;
                _bookingFlag = false;
                TrySave();
                _log.Info("Settings", "booking.changed", LogField.Of("booking", false), LogField.Of("by", "removal"));
            }

            await _gate.WaitAsync();
            try
            {
                var signIn = await SignIn.SignInAsync(false, CancellationToken.None);
                if (signIn.Status != SignInStatus.SignedIn)
                {
                    ShowSignInProblem(signIn);
                    return "Sign in first. Nothing was removed." + (wasBooking ? " Booking is now off." : string.Empty);
                }

                var reader = Reader();
                var calendar = await reader.GetPrimaryCalendarAsync(CancellationToken.None);
                if (calendar.Outcome != ReadOutcome.Complete)
                {
                    return WriteTestRunner.Describe("C4");
                }

                CheckBinding(calendar.CalendarId);
                var options = WriteOptions();
                var work = new TasksFile
                {
                    Tasks = _tasks.Tasks.Select(CopyOf).ToList(),
                    Blocks = _tasks.Blocks.ToList(),
                    Booked = _tasks.Booked.Select(b => b.Clone()).ToList(),
                };
                var result = await FutureEventRemover.RunAsync(reader, Writer(), work, confirmedBlockIds, options, DateTime.UtcNow, _log, CancellationToken.None);
                if (!result.ReadFailed)
                {
                    _tasks.Booked = work.Booked;
                    var gone = new HashSet<string>(result.RemovedBlockIds, StringComparer.Ordinal);
                    _tasks.Blocks.RemoveAll(b => gone.Contains(b.BlockId)); // planned again with fresh IDs, never a reused transactionId
                    _sessionDeleted += result.Removed;
                    SaveTasks();
                }

                var off = wasBooking ? " Booking is now off (Preview only)." : string.Empty;
                if (result.ReadFailed)
                {
                    return WriteTestRunner.Describe("C4") + off;
                }

                return result.Refused == 0
                    ? "Removed " + result.Removed + (result.Removed == 1 ? " event." : " events.") + off
                    : "Removed " + result.Removed + "; " + result.Refused + " refused by the safety gate: " + WriteTestRunner.Describe(result.FirstRefusalRule ?? "") + off;
            }
            finally
            {
                _gate.Release();
                UpdateModeView();
                Present();
                UpdateAbout();
            }
        }

        /// <summary>The header badge, Pause button, Settings switch and write-test panel follow the mode.</summary>
        public void UpdateModeView()
        {
            var step = WriteTestStepNow;
            _vm.PreviewText = _settings.Paused ? "Paused: nothing is written" : IsBooking ? "Booking in Outlook" : "Preview only: nothing is written to Outlook";
            _vm.PauseText = _settings.Paused ? "Resume" : "Pause";
            _vm.BookingOn = IsBooking;
            _vm.CanBook = WriteTestPassed;
            _vm.BookingHint = WriteTestPassed
                ? "Booked events are Private, Busy, in the category \"Task Planner\", with no reminder. Move or delete them in Outlook and the app follows you."
                : "Run the write test below first. Booking can be turned on once it has passed on this PC.";
            _vm.CanCreateTest = step == WriteTestStep.NotStarted && !_settings.Paused;
            _vm.CanMoveTest = step == WriteTestStep.Created && !_settings.Paused;
            _vm.CanDeleteTest = (step == WriteTestStep.Created || step == WriteTestStep.Moved) && !_settings.Paused;
            _vm.CanResetTest = step == WriteTestStep.Created || step == WriteTestStep.Moved;
            _vm.WriteTestStepText = WriteTestText();
            _vm.BlockLegendText = IsBooking ? "Task block (booked in Outlook)" : "Task block (planned, not in Outlook)";
            _vm.TodayFootnote = IsBooking
                ? "Task blocks are booked in Outlook as Private appointments. Meeting titles are shown here only; they are never logged or saved."
                : "Preview only: task blocks are planned here and nothing is written to Outlook. Meeting titles are shown here only; they are never logged or saved.";
        }

        private string WriteTestText()
        {
            var t = _settings.WriteTest ?? new WriteTestState();
            switch (t.Step)
            {
                case WriteTestStep.Created:
                    return "Step 1 of 3 done: test event created, " + ZoneTime(t.StartUtc, "g") + " (event ID ending " + Tail(t.EventId) + ")";
                case WriteTestStep.Moved:
                    return "Step 2 of 3 done: test event moved to " + ZoneTime(t.StartUtc, "g");
                case WriteTestStep.Passed:
                    return "Passed" + (t.PassedUtc == null ? string.Empty : " on " + ZoneTime(t.PassedUtc.Value, "g"));
                default:
                    return "Not run";
            }
        }

        private static string Tail(string? id) => string.IsNullOrEmpty(id) ? "-" : id!.Length <= 6 ? id : id.Substring(id.Length - 6);

        private static WriteTestState CopyOf(WriteTestState s) => new WriteTestState { Step = s.Step, BlockId = s.BlockId, EventId = s.EventId, StartUtc = s.StartUtc, EndUtc = s.EndUtc, PassedUtc = s.PassedUtc, PendingBlockId = s.PendingBlockId };

        public void SetTaskFilter(bool showDone, string search)
        {
            _showDone = showDone;
            _search = search ?? string.Empty;
            PlannerPresenter.FillTasks(_vm, Snapshot(), _showDone, _search);
        }

        private int _dayOffset;

        /// <summary>Today, day by day (M3): -1 the day before, +1 the day after, 0 back to today. From a week back to the end of the read.</summary>
        public void MoveDay(int step)
        {
            var maxDays = _lastOutcome?.WindowDays ?? 14;
            _dayOffset = step == 0 ? 0 : Math.Max(-7, Math.Min(maxDays - 1, _dayOffset + step));
            PresentTimeline();
        }

        /// <summary>Moves the Week screen: -1 earlier, +1 later, 0 back to this week. Only weeks the plan can cover.</summary>
        public void MoveWeek(int step)
        {
            var (thisWeek, _) = WeekBounds();
            _weekStart = step == 0 ? thisWeek : _weekStart.AddDays(7 * step);
            PresentTimeline();
        }

        /// <summary>Redraws every screen from the kept plan and the last complete read.</summary>
        public void Present()
        {
            var snapshot = Snapshot();
            PlannerPresenter.FillTasks(_vm, snapshot, _showDone, _search);
            PresentTimeline(snapshot);
        }

        public async Task UseBrowserSignInAsync()
        {
            await _gate.WaitAsync(); // never dispose the reader under a running sync
            try
            {
                SignIn.UseBrowser();
                _reader?.Dispose();
                _reader = null;
                _writer?.Dispose();
                _writer = null;
            }
            finally
            {
                _gate.Release();
            }

            await RefreshAsync(true);
        }

        public async Task SignOutAsync()
        {
            await _gate.WaitAsync();
            try
            {
                if (_signIn != null)
                {
                    await _signIn.SignOutAsync();
                }
            }
            finally
            {
                _gate.Release();
            }

            _reader?.Dispose();
            _reader = null;
            _writer?.Dispose();
            _writer = null;
            _signedOut = true;
            _vm.AccountText = "Signed out";
            SetStatus("Signed out", "warn");
            SetBanner("You are signed out. Task Planner will not read your calendar until you sign in.", BannerAction.SignIn);
            UpdateAbout();
        }

        /// <summary>Explicit re-bind to the account now signed in (SPEC section 6). Only offered for a mismatch within the configured tenant.</summary>
        public void RebindToCurrentAccount()
        {
            if (!CanRebind || _observed == null)
            {
                return;
            }

            _settings.Binding = BindingCheck.Create(_observed, DateTime.UtcNow);
            Save();
            _binding = BindingCheck.Evaluate(_settings.Binding, _observed, _settings.TenantId!);
            _log.Warn("Account", "binding.rebound", LogField.Of("by", "user"));
            _vm.BindingText = BindingText(_binding);
            ClearBanner();
            UpdateAbout();
        }

        public void SetStartAtSignIn(bool enabled)
        {
            if (_settings.StartAtSignIn == enabled)
            {
                return;
            }

            // Registry first: if it fails, nothing is saved and the screen reverts.
            Install.Registration.SetStartAtSignIn(enabled);
            _settings.StartAtSignIn = enabled;
            try
            {
                Save();
            }
            catch (Exception)
            {
                _settings.StartAtSignIn = !enabled;
                Install.Registration.SetStartAtSignIn(!enabled);
                throw;
            }

            _log.Info("Settings", "setting.start-at-sign-in", LogField.Of("enabled", enabled));
        }

        public LogExport BuildExport() => LogExporter.Build(_paths, _settings, Diagnostics(true), _sensitive, DateTime.UtcNow);

        public string DiagnosticsText() => string.Join(Environment.NewLine, Diagnostics(true).Select(kv => kv.Key + ": " + kv.Value));

        public void Dispose()
        {
            _timer.Stop();
            _clock.Stop();
            _afterResume.Stop();
            SystemEvents.PowerModeChanged -= OnPowerModeChanged;
            _reader?.Dispose();
            _writer?.Dispose();
        }

        private SignInService SignIn => _signIn ??= new SignInService(_settings.TenantId!, _settings.ClientId!, _settings.Binding?.UserObjectId, _log, _parentWindow);

        private async Task CycleAsync(bool interactive)
        {
            SetStatus("Signing in", "busy");
            var outcome = await SignIn.SignInAsync(interactive, CancellationToken.None);
            _vm.SignInMethodText = SignIn.MethodText;
            if (outcome.Status != SignInStatus.SignedIn)
            {
                ShowSignInProblem(outcome);
                return;
            }

            _signInNotified = false;

            _sensitive.Add(SignIn.Username);
            _vm.AccountText = SignIn.Username ?? "(account name not available)";

            SetStatus("Reading calendar", "busy");
            var reader = Reader();
            var calendar = await reader.GetPrimaryCalendarAsync(CancellationToken.None);
            if (calendar.Outcome == ReadOutcome.AuthRequired)
            {
                ShowSignInProblem(new SignInOutcome { Status = SignInStatus.NeedsInteraction, ErrorCode = "HTTP " + calendar.StatusCode });
                return;
            }

            if (calendar.Outcome != ReadOutcome.Complete)
            {
                ShowReadProblem("Could not identify your primary calendar (" + (calendar.FailureReason ?? "error") + ").");
                return;
            }

            _sensitive.Add(calendar.OwnerAddress);
            CheckBinding(calendar.CalendarId);
            if (_reconnectRequested)
            {
                _reconnectRequested = false;
                if (_authStopped)
                {
                    SetAuthStopped(false); // C11: the user signed in again by hand, and Graph answered
                    _log.Info("Safety", "safety.resumed", LogField.Of("rule", "C11"), LogField.Of("by", "user"));
                }
            }

            SetStatus("Planning", "busy");
            DailyBackup();
            RefreshSeries();
            var version = _taskVersion;
            var work = new TasksFile
            {
                Tasks = _tasks.Tasks.Select(CopyOf).ToList(),
                Blocks = _tasks.Blocks.Select(b => new PlannedBlock { BlockId = b.BlockId, TaskId = b.TaskId, StartUtc = b.StartUtc, EndUtc = b.EndUtc }).ToList(),
            };
            work.Booked = _tasks.Booked.Select(b => b.Clone()).ToList();
            var booking = IsBooking && !_tasksSaveFailed; // no writes while tasks.json cannot be saved (C5)
            _writeTitles = work.Tasks.GroupBy(t => t.Id).ToDictionary(g => g.Key, g => g.First().Title); // the writer reads titles from this copy, off the UI thread
            var options = new SyncOptions
            {
                StopRequested = () => _pausedFlag || !_bookingFlag,
                Clock = () => DateTime.UtcNow,
                Rules = _settings.Rules,
                Zone = _zone,
                Binding = _binding?.Status ?? BindingStatus.NotBound,
                Booking = booking,
                Paused = _settings.Paused,
                AuthStopped = _authStopped,
            };
            SetStatus(booking ? "Syncing" : "Planning", "busy");
            var sync = await SyncCycle.RunAsync(reader, booking ? Writer() : null, work, options, DateTime.UtcNow, _log, CancellationToken.None,
                planned => _dispatcher.Invoke(() => SavePlanBeforeWrites(planned))); // C5: the plan is saved before the first create
            var read = sync.Read;
            if (sync.ReadOutcome == ReadOutcome.AuthRequired)
            {
                ShowSignInProblem(new SignInOutcome { Status = SignInStatus.NeedsInteraction, ErrorCode = "HTTP " + read?.StatusCode });
                return;
            }

            if (sync.ReadOutcome != ReadOutcome.Complete || read == null)
            {
                ShowReadProblem("Could not read your calendar (" + (read?.FailureReason ?? "error") + "). The plan was not changed: nothing is planned from a partial read.");
                return;
            }

            foreach (var title in read.Titles.Values)
            {
                if (title.Trim().Length >= 4)
                {
                    _sensitive.Add(title); // second line of defence: titles never reach the logger
                }
            }

            // Keep the new plan. Tasks deleted while the sync ran lose their blocks; any edit made meanwhile plans again.
            // The event map is kept whole: it records what Outlook holds (an orphan is deleted at the next sync).
            var ids = new HashSet<string>(_tasks.Tasks.Select(t => t.Id), StringComparer.Ordinal);
            _tasks.Blocks = work.Blocks.Where(b => ids.Contains(b.TaskId)).ToList();
            _tasks.Booked = work.Booked;
            _sessionCreated += sync.Created;
            _sessionMoved += sync.Moved;
            _sessionRenamed += sync.Renamed;
            _sessionDeleted += sync.Deleted;
            if (version != _taskVersion)
            {
                _replanRequested = true;
            }

            SaveTasks();
            _lastOutcome = sync;
            _titles = read.Titles;
            _lastReadUtc = DateTime.UtcNow;
            NotifyAtRisk(sync.Plan);
            MorningReviewCheck(sync.Plan);
            HandleStops(sync);
            _clock.Start();
            _vm.ReadSummary = "Read at " + ZoneTime(DateTime.UtcNow, "t") + ": " + read.Events.Count + " events in " + read.Pages
                + (read.Pages == 1 ? " page" : " pages") + ", " + sync.WindowDays + " days ahead." + (read.OwnershipTagsRead ? string.Empty : " Graph did not return ownership tags (see About).");
            Present();
            if (_binding?.Status != BindingStatus.Mismatch && !_authStopped)
            {
                ClearBanner();
            }

            if (_tasksSaveFailed)
            {
                SetStatus("Tasks not saved", "warn");
            }
            else if (_authStopped)
            {
                SetStatus("Booking stopped", "warn");
            }
            else
            {
                SetStatus("Synced " + ZoneTime(DateTime.UtcNow, "t"), "ok");
            }
        }

        private GraphReader Reader()
        {
            if (_reader == null)
            {
                var handler = new HttpClientHandler
                {
                    UseProxy = true,
                    DefaultProxyCredentials = CredentialCache.DefaultCredentials,
                    AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate,
                };
                var signIn = SignIn;
                _reader = new GraphReader(handler, ct => signIn.GetAccessTokenAsync(ct), _log);
            }

            return _reader;
        }

        private GraphWriter Writer()
        {
            if (_writer == null)
            {
                var handler = new HttpClientHandler
                {
                    UseProxy = true,
                    DefaultProxyCredentials = CredentialCache.DefaultCredentials,
                    AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate,
                };
                var signIn = SignIn;
                _writer = new GraphWriter(handler, ct => signIn.GetAccessTokenAsync(ct), id => _writeTitles.TryGetValue(id, out var t) ? t : null, _log);
            }

            return _writer;
        }

        /// <summary>C9 and C11 after a sync: pause or stop, tell the user once. The notifications name no task.</summary>
        private void HandleStops(SyncOutcome sync)
        {
            if (sync.PausedByCap && !_settings.Paused)
            {
                _settings.Paused = true;
                TrySave();
                _notify("Task Planner paused", "More than 50 changes were needed in one sync, so booking is paused. Open Task Planner to check, then select Resume.");
                SetBanner("Booking is paused: more than 50 changes were needed in one sync (C9). Check the plan, then select Resume.", BannerAction.None);
                Present();
            }

            if (sync.StoppedByAuth && !_authStopped)
            {
                SetAuthStopped(true);
                _notify("Task Planner", "Outlook refused a change (sign-in or permission). Booking is stopped until you sign in again.");
                SetBanner("Outlook refused a change (sign-in or permission), so booking is stopped (C11). Select Sign in to continue.", BannerAction.SignIn);
                Present();
            }
        }

        /// <summary>Options for the write test and removal: Pause read live, the clock read at each write.</summary>
        private WriteTestOptions WriteOptions() => new WriteTestOptions
        {
            Rules = _settings.Rules,
            Zone = _zone,
            Binding = _binding?.Status ?? BindingStatus.NotBound,
            Paused = _settings.Paused,
            AuthStopped = _authStopped,
            StopRequested = () => _pausedFlag,
            Clock = () => DateTime.UtcNow,
        };

        private void SetAuthStopped(bool stopped)
        {
            _authStopped = stopped;
            _settings.WritesStoppedByAuth = stopped;
            TrySave();
        }

        /// <summary>C5, on the UI thread: keep the plan holding every block ID about to be created, and save it. False = do not write.</summary>
        private bool SavePlanBeforeWrites(TasksFile planned)
        {
            var ids = new HashSet<string>(_tasks.Tasks.Select(t => t.Id), StringComparer.Ordinal);
            _tasks.Blocks = planned.Blocks.Where(b => ids.Contains(b.TaskId)).Select(b => new PlannedBlock { BlockId = b.BlockId, TaskId = b.TaskId, StartUtc = b.StartUtc, EndUtc = b.EndUtc, Fixed = b.Fixed }).ToList();
            _tasks.Booked = planned.Booked.Select(b => b.Clone()).ToList();
            SaveTasks();
            return !_tasksSaveFailed;
        }

        /// <summary>C5, on the UI thread: the write test's block ID is saved before its POST. False = do not write.</summary>
        private bool SaveWriteTestState(WriteTestState state)
        {
            _settings.WriteTest = CopyOf(state);
            try
            {
                Save();
                return true;
            }
            catch (Exception)
            {
                return false;
            }
        }

        /// <summary>The banner's Sign in and Settings › Sign in again: an explicit reconnect, which alone clears a C11 stop.</summary>
        public async Task ReconnectAsync()
        {
            _reconnectRequested = true;
            try
            {
                await RefreshAsync(true);
            }
            finally
            {
                _reconnectRequested = false; // a later silent sync never clears a C11 stop
            }
        }

        private void TrySave()
        {
            try
            {
                Save();
            }
            catch (Exception)
            {
                // logged by Save; the setting still holds for this session
            }
        }

        private void CheckBinding(string? calendarId)
        {
            _observed = new ObservedAccount(SignIn.TenantId, SignIn.UserObjectId, calendarId);
            _binding = BindingCheck.Evaluate(_settings.Binding, _observed, _settings.TenantId!);
            if (_binding.Status == BindingStatus.NotBound)
            {
                _settings.Binding = BindingCheck.Create(_observed, DateTime.UtcNow);
                Save();
                SignIn.BoundUserObjectId = _settings.Binding.UserObjectId;
                _binding = BindingCheck.Evaluate(_settings.Binding, _observed, _settings.TenantId!);
                _log.Info("Account", "binding.created");
            }
            else if (_binding.Status == BindingStatus.Mismatch)
            {
                _log.Warn("Account", "binding.mismatch", LogField.Of("fields", string.Join(",", _binding.Mismatched)), LogField.Of("rule", "C8"));
                var what = string.Join(", ", _binding.Mismatched.Select(m => m == "user" ? "user" : m == "tenant" ? "organization (tenant)" : "primary calendar"));
                SetBanner(
                    "This is not the account Task Planner was set up with (different " + what + "). Calendar writes stay off until you choose. "
                    + (CanRebind ? "If this is the right account, select \"Use this account instead\"." : "Sign in with the original account, or set up again."),
                    CanRebind ? BannerAction.Rebind : BannerAction.SignIn);
            }

            _vm.BindingText = BindingText(_binding);
        }

        private void ShowSignInProblem(SignInOutcome outcome)
        {
            _vm.AccountText = "Not signed in";
            switch (outcome.Status)
            {
                case SignInStatus.NeedsInteraction:
                    SetStatus("Sign-in needed", "warn");
                    SetBanner("Sign-in needed. Select Sign in; Windows will ask for your work account if it has to.", BannerAction.SignIn);
                    if (!_signInNotified)
                    {
                        _signInNotified = true;
                        _notify("Task Planner", "Sign-in needed. Open Task Planner and select Sign in.");
                    }

                    break;
                case SignInStatus.Canceled:
                    SetStatus("Sign-in canceled", "warn");
                    SetBanner("Sign-in was canceled.", outcome.OfferBrowser ? BannerAction.SignInOrBrowser : BannerAction.SignIn);
                    break;
                default:
                    SetStatus("Sign-in failed", "warn");
                    SetBanner(
                        Core.Identity.SignInErrorText.Describe(outcome.ErrorCode, outcome.AadstsCode)
                        + (string.IsNullOrEmpty(outcome.CorrelationId) ? string.Empty : " Correlation ID " + outcome.CorrelationId + ".")
                        + (outcome.OfferBrowser ? " You can try again, or sign in with Edge instead." : string.Empty),
                        outcome.OfferBrowser ? BannerAction.SignInOrBrowser : BannerAction.SignIn);
                    break;
            }
        }

        private void ShowReadProblem(string text)
        {
            SetStatus("Read failed", "warn");
            SetBanner(text + " Task Planner will try again in 5 minutes, or select Sync now.", BannerAction.None);
            _vm.ReadSummary = (_lastReadUtc == null ? "Not read yet." : "Showing the plan from the last complete read, at " + ZoneTime(_lastReadUtc.Value, "t") + ".")
                + " The latest read failed.";
        }

        private PlannerSnapshot Snapshot() => new PlannerSnapshot
        {
            Tasks = _tasks.Tasks,
            Blocks = _tasks.Blocks,
            Outcome = _lastOutcome,
            PlannedAtUtc = _lastReadUtc,
            Booked = _tasks.Booked,
            Booking = IsBooking,
            MeetingTitles = _titles,
            NowUtc = DateTime.UtcNow,
            Zone = _zone,
            Rules = _settings.Rules,
            Culture = CultureInfo.CurrentCulture,
            ViewDay = _dayOffset == 0 ? (DateTime?)null : CalendarWindow.LocalToday(DateTime.UtcNow, _zone).AddDays(_dayOffset),
        };

        private void PresentTimeline(PlannerSnapshot? snapshot = null)
        {
            var s = snapshot ?? Snapshot();
            PlannerPresenter.FillToday(_vm, s);
            var (thisWeek, lastWeek) = WeekBounds();
            _weekStart = _weekStart < thisWeek ? thisWeek : _weekStart > lastWeek ? lastWeek : _weekStart; // a new week, a new zone or a shorter window
            _vm.WeekHeading = "Week of " + _weekStart.ToString("MMMM d", CultureInfo.CurrentCulture);
            _vm.WeekNavText = _weekStart == thisWeek ? "This week" : _weekStart == thisWeek.AddDays(7) ? "Next week" : "In " + ((_weekStart - thisWeek).Days / 7) + " weeks";
            WeekReady?.Invoke(PlannerPresenter.BuildWeek(s, _weekStart), s);
        }

        private void TasksChanged(string what, string taskId)
        {
            _taskVersion++;
            SaveTasks();
            _log.Info("Tasks", what, LogField.Of("task", taskId), LogField.Of("tasks", _tasks.Tasks.Count));
            Present();
            UpdateAbout();
            RequestReplan();
        }

        private void SaveTasks()
        {
            try
            {
                JsonFileStore.Save(_paths.TasksFile, _tasks);
                if (_tasksSaveFailed)
                {
                    _tasksSaveFailed = false;
                    _log.Info("Tasks", "tasks.saved-again");
                    ClearBanner();
                }
            }
            catch (Exception ex)
            {
                _log.Exception(LogLevel.Error, "Tasks", "tasks.save-failed", ex);
                _tasksSaveFailed = true; // stays on screen until a save works: every other banner is shown after it
                SetBanner(string.Empty, BannerAction.None);
                SetStatus("Tasks not saved", "warn");
            }
        }

        private void SetBanner(string text, BannerAction action)
        {
            if (_tasksSaveFailed)
            {
                text = "Your tasks could not be saved to " + AppInfo.FriendlyPath(_paths.TasksFile) + ", so changes will be lost when Task Planner closes. Details are in the log."
                    + (string.IsNullOrEmpty(text) ? string.Empty : " " + text);
            }

            _vm.SetBanner(text, action);
        }

        private void ClearBanner() => SetBanner(string.Empty, BannerAction.None);

        private (DateTime ThisWeek, DateTime LastWeek) WeekBounds()
        {
            var thisWeek = WeekView.StartOfWeek(CalendarWindow.LocalToday(DateTime.UtcNow, _zone));
            var lastDay = _lastOutcome != null ? TimeZoneInfo.ConvertTimeFromUtc(_lastOutcome.Window.End, _zone).Date.AddDays(-1) : thisWeek.AddDays(13);
            var lastWeek = WeekView.StartOfWeek(lastDay);
            return (thisWeek, lastWeek < thisWeek ? thisWeek : lastWeek);
        }

        private string ZoneTime(DateTime utc, string format) => TimeZoneInfo.ConvertTimeFromUtc(utc, _zone).ToString(format, CultureInfo.CurrentCulture);

        /// <summary>The 1-minute redraw. A failure is logged once and stops the timer, rather than repeating every minute.</summary>
        private void RedrawOnTick()
        {
            try
            {
                PresentTimeline();
            }
            catch (Exception ex)
            {
                _clock.Stop();
                _log.Exception(LogLevel.Error, "App", "ui.redraw-failed", ex);
                SetBanner("The Today and Week screens could not be updated. Details are in the log; Sync now tries again.", BannerAction.None);
            }
        }

        private void OnPowerModeChanged(object sender, PowerModeChangedEventArgs e)
        {
            if (e.Mode != PowerModes.Resume)
            {
                return;
            }

            _dispatcher.BeginInvoke(new Action(() =>
            {
                _log.Info("App", "app.resumed");
                _afterResume.Stop();
                _afterResume.Start();
            }));
        }

        /// <summary>One tray notification when a task becomes at risk (SPEC section 9). It names no task: Windows keeps notifications in its own store.</summary>
        /// <summary>The morning review (SPEC section 9): after the first complete sync of a work day, one tray prompt naming no task; Today shows each task with Done and Not done.</summary>
        private void MorningReviewCheck(SchedulePlan? plan)
        {
            var today = CalendarWindow.LocalToday(DateTime.UtcNow, _zone);
            if (plan == null || !MorningReview.Due(_settings.LastMorningReviewDate, today, _settings.Rules.WorkDays))
            {
                return;
            }

            _settings.LastMorningReviewDate = today;
            Save();
            var count = MorningReview.TasksToReview(plan.Status, _tasks.Tasks).Count;
            _log.Info("Plan", "review.morning", LogField.Of("tasks", count));
            if (count > 0)
            {
                _notify("Morning review", count == 1
                    ? "One task's planned time has passed. Open Task Planner to mark it Done or Not done."
                    : count + " tasks' planned time has passed. Open Task Planner to mark each Done or Not done.");
            }
        }

        private void NotifyAtRisk(SchedulePlan? plan)
        {
            if (plan == null)
            {
                return;
            }

            var atRisk = new HashSet<string>(plan.Status.Values.Where(st => st.AtRisk).Select(st => st.TaskId), StringComparer.Ordinal);
            var fresh = atRisk.Count(id => !_notifiedAtRisk.Contains(id));
            _notifiedAtRisk = atRisk;
            if (fresh > 0)
            {
                _log.Info("Plan", "notify.at-risk", LogField.Of("tasks", fresh));
                _notify("Deadline at risk", fresh == 1
                    ? "A task cannot be finished before its deadline. Open Task Planner to see which one."
                    : fresh + " tasks cannot be finished before their deadlines. Open Task Planner to see which.");
            }
        }

        internal static TaskItem CopyOf(TaskItem t) => t.Clone();

        /// <summary>The first sync of each day keeps a copy of the data files (SPEC section 13). A failure is logged, never fatal.</summary>
        private void DailyBackup()
        {
            try
            {
                var made = BackupService.CreateDailyBackup(_paths, CalendarWindow.LocalToday(DateTime.UtcNow, _zone));
                if (made != null)
                {
                    _log.Info("Data", "backup.daily");
                }
            }
            catch (Exception ex) when (ex is System.IO.IOException || ex is UnauthorizedAccessException)
            {
                _log.Exception(LogLevel.Warn, "Data", "backup.daily-failed", ex);
            }
        }

        /// <summary>Repeating tasks: keeps their occurrences 2 weeks ahead and passes series edits on (SPEC section 9, Recurrence).</summary>
        private void RefreshSeries()
        {
            var today = TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow, _zone).Date;
            var changes = Series.Refresh(_tasks.Tasks, today, _settings.Rules);
            if (changes.Any)
            {
                _log.Info("Plan", "series.refresh", LogField.Of("added", changes.Added.Count), LogField.Of("updated", changes.Updated.Count), LogField.Of("removed", changes.Removed.Count));
                SaveTasks();
            }
        }

        private void SetStatus(string text, string kind)
        {
            _vm.StatusText = text;
            _vm.StatusKind = kind;
        }

        private void Save()
        {
            try
            {
                JsonFileStore.Save(_paths.SettingsFile, _settings);
            }
            catch (Exception ex)
            {
                _log.Exception(LogLevel.Error, "Settings", "settings.save-failed", ex);
                throw;
            }
        }

        private static string BindingText(BindingCheckResult? r)
        {
            if (r == null)
            {
                return "-";
            }

            switch (r.Status)
            {
                case BindingStatus.Match:
                    return "Matches the account this app was set up with";
                case BindingStatus.NotBound:
                    return "Not set up yet";
                default:
                    return "Does not match (" + string.Join(", ", r.Mismatched) + "): writes off";
            }
        }

        private TimeZoneInfo ResolveZone(string id)
        {
            try
            {
                return TimeZoneInfo.FindSystemTimeZoneById(id);
            }
            catch (Exception)
            {
                _log.Warn("Settings", "timezone.unknown", LogField.Of("id", id), LogField.Of("using", TimeZoneInfo.Local.Id));
                return TimeZoneInfo.Local;
            }
        }

        private void UpdateAbout()
        {
            _vm.AboutRows.Clear();
            foreach (var row in Diagnostics(false))
            {
                _vm.AboutRows.Add(row);
            }
        }

        /// <summary>About screen rows. For export and "Copy diagnostics" the account name is left out and IDs are masked.</summary>
        private IReadOnlyList<KeyValuePair<string, string>> Diagnostics(bool forExport)
        {
            string Id(string? v) => forExport ? LogExporter.MaskIdentifier(v) : (string.IsNullOrEmpty(v) ? "(not set)" : v!);
            var rows = new List<KeyValuePair<string, string>>
            {
                Row("Version", AppInfo.FullVersion),
                Row("Code", "Written by an AI model (Claude, Anthropic) under the owner's direction; reviewed and approved by the owner"),
                Row("Installed in", AppInfo.FriendlyPath(AppInfo.InstallDirectory)),
                Row("Data folder", AppInfo.FriendlyPath(_paths.Root)),
                Row("Windows", SystemInfo.Windows),
                Row(".NET Framework", SystemInfo.NetFramework),
                Row("64-bit process", Environment.Is64BitProcess ? "Yes" : "No"),
                Row("Running as administrator", SystemInfo.IsElevated ? "Yes" : "No"),
                Row("Theme", _themeName()),
                Row("Time zone", _zone.Id),
                Row("Sign-in method", _signIn?.MethodText ?? "-"),
                Row("Windows sign-in (WAM) available", _signIn == null ? "-" : _signIn.WamAvailable ? "Yes" : "No"),
            };
            if (!forExport)
            {
                rows.Add(Row("Signed in as", _signIn?.Username ?? "-"));
            }

            rows.Add(Row("Tenant ID", Id(_settings.TenantId)));
            rows.Add(Row("Client ID", Id(_settings.ClientId)));
            rows.Add(Row("Account check (C8)", BindingText(_binding)));
            rows.Add(Row("Changes to Outlook", _settings.Paused ? "Paused: nothing is written (C10)"
                : IsBooking ? "Booking is on: the app creates, moves and deletes only its own appointments, each through the safety gate with a single-use permit"
                : "Preview only: the safety gate refuses every scheduler write (C10). Only the write test and Remove future events write, each confirmed by you"));
            rows.Add(Row("Write test", WriteTestText()));
            rows.Add(Row("Writes this session", _sessionCreated + " created, " + _sessionMoved + " moved, " + _sessionDeleted + " deleted" + (_authStopped ? ". Stopped after a 401/403 (C11) until you sign in" : string.Empty)));
            rows.Add(Row("Booked future events", _tasks.Booked.Count(b => !b.Removed && !b.Released && b.StartUtc > DateTime.UtcNow).ToString(CultureInfo.InvariantCulture)));
            rows.Add(Row("Write requests blocked this session", ReadOnlyGuardHandler.BlockedCount.ToString(CultureInfo.InvariantCulture)));
            var o = _lastOutcome;
            rows.Add(Row("Last sync", _lastReadUtc == null || o?.Read == null ? "-"
                : ZoneTime(_lastReadUtc.Value, "g") + ": " + o.Read.Events.Count + " events, " + o.Read.Pages + " page(s), " + o.WindowDays + " days read"));
            rows.Add(Row("Ownership tag read ($expand)", o?.Read == null ? "-" : o.Read.OwnershipTagsRead ? "Supported" : "Refused by Graph; read repeated without it"));
            rows.Add(Row("Tasks", _tasks.Tasks.Count(t => !t.Done) + " open, " + _tasks.Tasks.Count(t => t.Done) + " done"));
            rows.Add(Row("Planned blocks", _tasks.Blocks.Count(b => b.EndUtc > DateTime.UtcNow).ToString(CultureInfo.InvariantCulture) + " from now on"));
            rows.Add(Row(IsBooking ? "Last sync's writes" : "Would write if booking were on (last sync)", o?.Gate == null ? "-"
                : IsBooking ? o.Created + " created, " + o.Moved + " moved, " + o.Deleted + " deleted; " + o.Gate.Refused.Count + " refused by the safety gate"
                : o.WouldCreate + " create, " + o.WouldMove + " move, " + o.WouldDelete + " delete. All " + o.Gate.Refused.Count + " refused by the safety gate (C10: Preview)"));
            rows.Add(Row("Changes made in Outlook (last sync)", o?.OutlookChanges == null ? "-"
                : o.OutlookChanges.MovedInOutlook.Count + " moved or resized (kept), " + o.OutlookChanges.DeletedInOutlook.Count + " deleted (not recreated), " + o.OutlookChanges.Adopted.Count + " found again after a lost answer"));
            rows.Add(Row("Planning rules", RulesText(_settings.Rules)));
            rows.Add(Row("Last Graph request-id", _writer?.LastRequestId ?? _reader?.LastRequestId ?? "-"));
            rows.Add(Row("Logs", AppInfo.FriendlyPath(_paths.LogsDirectory) + " (kept 14 days)"));
            return rows;
        }

        private static KeyValuePair<string, string> Row(string key, string value) => new KeyValuePair<string, string>(key, value);

        private static string RulesText(PlanningRules r) =>
            string.Join(" ", r.WorkDays.Select(d => d.ToString().Substring(0, 3))) + ", " + r.DayStartMinutes / 60 + ":" + (r.DayStartMinutes % 60).ToString("00", CultureInfo.InvariantCulture)
            + "-" + r.DayEndMinutes / 60 + ":" + (r.DayEndMinutes % 60).ToString("00", CultureInfo.InvariantCulture) + "; blocks " + r.MinBlockMinutes + "-" + r.MaxBlockMinutes
            + " min; gap " + r.GapMinutes + "; buffer " + r.MeetingBufferMinutes + "; keep free " + r.KeepFreePercent + "%; protect " + r.ProtectMinutes + " min";
    }
}
