using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using TaskPlanner.App.Ui;
using TaskPlanner.Core.Calendar;
using TaskPlanner.Core.Identity;
using TaskPlanner.Core.Planning;
using TaskPlanner.Core.Safety;
using TaskPlanner.Core.Views;
using TaskPlanner.Infrastructure.Graph;
using TaskPlanner.Infrastructure.Logging;
using TaskPlanner.Infrastructure.SelfTest;
using TaskPlanner.Infrastructure.Storage;
using TaskPlanner.Infrastructure.Sync;

namespace TaskPlanner.App.SelfTest
{
    /// <summary>
    /// The automated test run (v0.3.3, owner's standard of 2026-12-07: no manual steps). It works through the Gate 3
    /// checklist by calling the same controller methods as the window's buttons, so every write passes the safety gate
    /// exactly as in daily use. It writes only the app's own events: the write test's event and blocks of three tasks it
    /// adds and deletes again ("Task Planner self-test N (safe to delete)"), plus your own tasks' blocks while booking is
    /// on (check 9), which check 17 removes. Pause is left as it was; booking goes back on only if it was on and every check passed (v1.0.0).
    /// </summary>
    internal sealed class SelfTestRunner
    {
        private const string Install = "Install and update";
        private const string WriteTestSection = "Write test";
        private const string Diagnostic = "Read diagnostic (informational)";
        private const string Booking = "Booking";
        private const string Others = "Other events unchanged, logs clean";
        private const string DailyUse = "Daily use (M3)";
        private const string ManualSection = "Not automated";
        private const string TitlePrefix = "Task Planner self-test ";

        private readonly AppPaths _paths;
        private readonly Func<AppController> _newController;
        private readonly ILog _log;
        private readonly string _outDir;
        private readonly string? _expectVersion;
        private readonly DateTime? _updateSinceUtc;
        private readonly DateTime _startUtc = DateTime.UtcNow;
        private readonly SelfTestReport _report;
        private readonly HashSet<string> _appEventIds = new HashSet<string>(StringComparer.Ordinal);
        private readonly List<string> _extraSensitive = new List<string>();
        private AppController _c;

        public SelfTestRunner(AppPaths paths, Func<AppController> newController, ILog log, string outDir, string? expectVersion, DateTime? updateSinceUtc)
        {
            _paths = paths;
            _newController = newController;
            _log = log;
            _outDir = outDir;
            _expectVersion = expectVersion;
            _updateSinceUtc = updateSinceUtc;
            _report = new SelfTestReport(AppInfo.FullVersion, _startUtc);
            _c = newController();
        }

        /// <summary>0 = all automated checks passed, 1 = a check failed, 2 = incomplete (blocked), 3 = the run itself failed.</summary>
        public async Task<int> RunAsync()
        {
            _log.Info("SelfTest", "selftest.start", LogField.Of("version", AppInfo.Version));
            var paused0 = _c.IsPaused;
            var booking0 = _c.SettingsNow.BookingEnabled;
            var crashed = false;
            var testTasks = new List<string>();
            try
            {
                if (await SetupAsync())
                {
                    var before = await SnapshotAsync();
                    var writeTestPassed = await WriteTestAsync();
                    if (writeTestPassed)
                    {
                        await BookingAsync(testTasks);
                    }
                    else
                    {
                        BlockAll(Booking, "the write test did not pass", "9", "B1", "10", "13", "14", "15", "17");
                        BlockAll(DailyUse, "the write test did not pass", "R1", "R2", "R3", "R4", "R5");
                    }

                    await OthersAsync(before);
                }
            }
            catch (Exception ex)
            {
                crashed = true;
                _log.Exception(LogLevel.Error, "SelfTest", "selftest.crash", ex);
                _report.Add("X", "Run", "The test run stopped with an error", CheckResult.Failed, ex.GetType().Name + " (details in the log excerpt)");
            }
            finally
            {
                await CleanUpAsync(testTasks, paused0, booking0);
            }

            Manual();
            _report.FinishedUtc = DateTime.UtcNow;
            _log.Info("SelfTest", "selftest.done", LogField.Of("overall", _report.Overall),
                LogField.Of("passed", _report.Count(CheckResult.Passed)), LogField.Of("failed", _report.Count(CheckResult.Failed)), LogField.Of("blocked", _report.Count(CheckResult.Blocked)));
            WriteOutputs();
            _c.Dispose();
            return crashed ? 3 : _report.Overall == "PASSED" ? 0 : _report.Overall == "FAILED" ? 1 : 2;
        }

        // ---------------------------------------------------------------- setup

        private async Task<bool> SetupAsync()
        {
            var version = AppInfo.Version;
            var versionOk = _expectVersion == null || string.Equals(_expectVersion, version, StringComparison.Ordinal);
            var upgradeLine = _updateSinceUtc == null ? null
                : LogScan.Load(_paths.LogsDirectory).Since(_updateSinceUtc.Value).LastOrDefault(l => (l.Contains(" upgrade.complete ") || l.Contains(" install.complete ")) && l.Contains(" to=" + version));
            var s = _c.SettingsNow;
            var kept = _c.IsConfigured && s.Binding != null;
            _report.Pass("2", Install, "Installed version, and settings and sign-in kept", versionOk && kept && (_updateSinceUtc == null || upgradeLine != null || _expectVersion == null || UpToDateBefore()),
                "version " + version + (_expectVersion == null ? string.Empty : ", expected " + _expectVersion)
                + (_updateSinceUtc == null ? string.Empty : upgradeLine != null ? "; update logged by the installer" : "; no update logged in this run (already up to date?)")
                + "; set up: " + Yes(_c.IsConfigured) + ", account bound: " + Yes(s.Binding != null) + ", write test before the run: " + _c.WriteTestStepNow
                + ", booking: " + Yes(s.BookingEnabled) + ", paused: " + Yes(s.Paused));

            if (!_c.IsConfigured)
            {
                _report.Add("S1", Install, "Sign in and account check (C8)", CheckResult.Failed, "Task Planner is not set up on this PC (tenant and client ID)");
                BlockEverything("Task Planner is not set up");
                return false;
            }

            await _c.RefreshAsync(false);
            if (_c.LastReadUtc == null)
            {
                await _c.RefreshAsync(true); // a sign-in prompt only if Windows cannot sign in silently
            }

            var ok = _c.LastReadUtc != null && _c.BindingNow == BindingStatus.Match && !_c.AuthStoppedNow;
            _report.Pass("S1", Install, "Sign in, read the calendar, account check (C8)", ok,
                "calendar read: " + Yes(_c.LastReadUtc != null) + ", account check: " + _c.BindingNow + ", stopped by 401/403 (C11): " + Yes(_c.AuthStoppedNow) + ", status: " + _c.StatusTextNow);
            if (!ok)
            {
                BlockEverything("sign-in, the calendar read or the account check did not pass");
            }

            return ok;
        }

        /// <summary>No update in this run: the script found this version already installed.</summary>
        private bool UpToDateBefore() => _expectVersion != null && string.Equals(_expectVersion, AppInfo.Version, StringComparison.Ordinal);

        // ---------------------------------------------------------------- write test (checks 4 to 8) and read diagnostic

        private async Task<bool> WriteTestAsync()
        {
            // Preview first, so un-pausing writes nothing for the scheduler; then the write test may run (C10).
            _c.SetBooking(false);
            if (_c.WriteTestStepNow == WriteTestStep.Created || _c.WriteTestStepNow == WriteTestStep.Moved)
            {
                _c.SetPaused(false);
                var leftover = await _c.RunWriteTestStepAsync("delete");
                _report.Notes.Add("A test event left by an earlier write test was " + (leftover.Ok ? "deleted first." : "not deleted (" + (leftover.Rule ?? "error") + "); delete it in Outlook by hand."));
            }

            _c.ResetWriteTest();

            // Check 7: Pause blocks the write test.
            var since7 = DateTime.UtcNow;
            _c.SetPaused(true);
            await SettleAsync();
            var disabledWhilePaused = !_c.CanCreateTestNow;
            var refused = await _c.RunWriteTestStepAsync("create");
            var postsWhilePaused = LogScan.Load(_paths.LogsDirectory).WriteTestCalls(since7).Count;
            _c.SetPaused(false);
            await SettleAsync();
            _report.Pass("7", WriteTestSection, "Pause blocks the write test", disabledWhilePaused && !refused.Ok && refused.Rule == "C10" && postsWhilePaused == 0 && _c.CanCreateTestNow,
                "button disabled while paused: " + Yes(disabledWhilePaused) + "; create while paused refused by " + (refused.Rule ?? "-") + ", writes sent: " + postsWhilePaused + "; enabled after Resume: " + Yes(_c.CanCreateTestNow));

            // Check 4: create.
            var created = await _c.RunWriteTestStepAsync("create");
            var state = _c.WriteTestNow;
            if (!created.Ok || state.Step != WriteTestStep.Created || state.EventId == null || state.BlockId == null)
            {
                _report.Add("4", WriteTestSection, "Create the test event", CheckResult.Failed, "refused or failed: " + (created.Rule ?? "no rule") + "; step " + state.Step);
                BlockAll(WriteTestSection, "the create failed", "5", "6", "8");
                return false;
            }

            _appEventIds.Add(state.EventId);
            var check4 = await _c.WithGraphAsync<(ReReadResult? live, TagLookup? lookup)>(async (r, w) =>
            {
                var live = await w.ReReadDetailedAsync(state.EventId!, CancellationToken.None);
                var lookup = await w.LookUpTagAsync(state.BlockId!, CancellationToken.None);
                return (live, lookup);
            }, (null, null));
            var e4 = check4.live?.Event;
            var ok4 = check4.live?.Outcome == ReReadOutcome.Found && e4 != null && e4.OwnershipTag == OwnershipTagValue.For(state.BlockId) && !e4.HasAttendees
                && (e4.EndUtc - e4.StartUtc) == TimeSpan.FromMinutes(WriteTest.Minutes) && OneEvent(check4.lookup, state.EventId);
            _report.Pass("4", WriteTestSection, "Create the test event (15 minutes, its tag, no attendees, exactly one)", ok4,
                "re-read by ID: " + (check4.live?.Outcome.ToString() ?? "-") + ", tag matches: " + Yes(e4?.OwnershipTag == OwnershipTagValue.For(state.BlockId))
                + ", attendees: " + Yes(e4?.HasAttendees == true) + ", minutes: " + (e4 == null ? "-" : ((int)(e4.EndUtc - e4.StartUtc).TotalMinutes).ToString(CultureInfo.InvariantCulture))
                + "; look for its tag (call 7): " + Describe(check4.lookup));

            await DiagnosticAsync(state);

            // Check 5: move 15 minutes later.
            var startBefore = state.StartUtc;
            var moved = await _c.RunWriteTestStepAsync("move");
            state = _c.WriteTestNow;
            var check5 = await _c.WithGraphAsync<(ReReadResult? Item1, TagLookup? Item2)>(async (r, w) =>
                (await w.ReReadDetailedAsync(state.EventId!, CancellationToken.None), await w.LookUpTagAsync(state.BlockId!, CancellationToken.None)), (null, null));
            var ok5 = moved.Ok && state.Step == WriteTestStep.Moved && check5.Item1?.Event?.StartUtc == startBefore.AddMinutes(15) && OneEvent(check5.Item2, state.EventId!);
            _report.Pass("5", WriteTestSection, "Move it 15 minutes later (same event, no copy)", ok5,
                "step: " + state.Step + (moved.Ok ? string.Empty : ", refused by " + (moved.Rule ?? "-")) + "; re-read at the new time: " + Yes(check5.Item1?.Event?.StartUtc == startBefore.AddMinutes(15))
                + "; look for its tag: " + Describe(check5.Item2));

            // Check 6: delete.
            var testEventId = state.EventId!;
            var deleted = await _c.RunWriteTestStepAsync("delete");
            state = _c.WriteTestNow;
            var gone = await _c.WithGraphAsync(async (r, w) => (await w.ReReadDetailedAsync(testEventId, CancellationToken.None)).Outcome, ReReadOutcome.Failed);
            var ok6 = deleted.Ok && state.Step == WriteTestStep.Passed && gone == ReReadOutcome.NotFound;
            _report.Pass("6", WriteTestSection, "Delete it; confirmed gone by its ID; write test Passed", ok6,
                "step: " + state.Step + (deleted.Ok ? string.Empty : ", refused by " + (deleted.Rule ?? "-")) + "; re-read by ID: " + gone);

            // Check 8: exactly the three writes, from the log (no PowerShell copied by hand).
            var calls = LogScan.Load(_paths.LogsDirectory).WriteTestCalls(_startUtc);
            _report.Pass("8", WriteTestSection, "The log holds exactly one POST, PATCH and DELETE for the write test", calls.SequenceEqual(new[] { "POST", "PATCH", "DELETE" }),
                "write-test lines in this run: " + (calls.Count == 0 ? "none" : string.Join(", ", calls)));
            return ok6;
        }

        /// <summary>Which reads return the app's tag (Gate 3 log review, 2026-12-07). Seven GETs, informational, never a write.</summary>
        private async Task DiagnosticAsync(WriteTestState state)
        {
            var variants = ReadDiagnostic.Variants(state.StartUtc.AddHours(-1), state.EndUtc.AddHours(2), state.BlockId!, state.EventId!);
            var found = new List<string>();
            foreach (var v in variants)
            {
                var answer = await _c.WithGraphAsync<(ReadOutcome Outcome, int? Status, string Body)>(
                    async (r, w) => await r.DiagnosticGetAsync(v.Url, v.ImmutableIds, CancellationToken.None), (ReadOutcome.AuthRequired, null, string.Empty));
                var a = answer.Outcome == ReadOutcome.Complete ? ReadDiagnostic.Analyse(answer.Body, state.BlockId!) : new VariantAnswer();
                if (a.TestTagFound)
                {
                    found.Add(v.Id);
                }

                _report.Add(v.Id, Diagnostic, v.Name, CheckResult.Info,
                    "HTTP " + (answer.Status?.ToString(CultureInfo.InvariantCulture) ?? answer.Outcome.ToString()) + (a.Readable ? ", events: " + a.Events + ", with any app tag: " + a.EventsWithAnyTag + ", test event's tag: " + (a.TestTagFound ? "FOUND" : "missing") + (a.MorePages ? ", more pages" : string.Empty) : ", no readable answer"));
            }

            _log.Info("SelfTest", "selftest.read-diagnostic", LogField.Of("tagFoundBy", found.Count == 0 ? "none" : string.Join(",", found)));
        }

        // ---------------------------------------------------------------- booking (checks 9, B1, 10, 13, 14, 15, 17)

        private async Task BookingAsync(List<string> testTasks)
        {
            var t1 = AddTask(testTasks, 1, 60, Priority.Normal, null);
            var t2 = AddTask(testTasks, 2, 120, Priority.Normal, null);
            await SettleAsync();

            // Check 9: booking on books the plan, each block found exactly once by its tag (call 7).
            var w0 = _c.SessionWrites;
            var refusal = _c.SetBooking(true);
            await SettleAsync();
            var w1 = _c.SessionWrites;
            var mine = FutureBooked(testTasks);
            var verify9 = await VerifyOnceAsync(FutureBooked(null));
            var refused9 = RefusedRules();
            var ok9 = refusal == null && _c.IsBooking && w1.Created > w0.Created && mine.Count > 0 && verify9.Bad == 0 && refused9.Length == 0;
            _report.Pass("9", Booking, "Booking on: planned blocks are booked in Outlook, each exactly once", ok9,
                "created " + (w1.Created - w0.Created) + " (self-test tasks' blocks: " + mine.Count + ", your tasks' blocks: " + (FutureBooked(null).Count - mine.Count) + "); found exactly once by tag: "
                + verify9.Ok + ", not: " + verify9.Bad + "; refused: " + (refused9.Length == 0 ? "none" : string.Join(",", refused9)) + (refusal == null ? string.Empty : "; booking refused: " + refusal));
            if (!ok9)
            {
                BlockAll(Booking, "booking did not start cleanly (check 9)", "B1", "10", "13", "14", "15");
                BlockAll(DailyUse, "booking did not start cleanly (check 9)", "R1", "R2", "R3", "R4", "R5");
                await RemovalAsync(testTasks);
                return;
            }

            // B1: the next two syncs write nothing (v0.3.0's fault moved everything again at each sync).
            var b1 = await TwoQuietSyncsAsync();
            _report.Pass("B1", Booking, "Booked events stay put: two more syncs write nothing", b1.Quiet, b1.Detail);

            // Check 10: a restart, then two syncs: still each block exactly once, nothing written.
            _c.Dispose();
            _c = _newController();
            var q10 = await TwoQuietSyncsAsync();
            var verify10 = await VerifyOnceAsync(FutureBooked(null));
            _report.Pass("10", Booking, "After a restart: each block in Outlook exactly once, two syncs write nothing", q10.Quiet && verify10.Bad == 0 && verify10.Ok > 0,
                q10.Detail + "; found exactly once by tag: " + verify10.Ok + ", not: " + verify10.Bad);

            // Check 13: a lower estimate loses future time; Done deletes the task's future events.
            var t2Before = Minutes(FutureBooked(new[] { t2 }));
            var edit = AppController.CopyOf(_c.FindTask(t2)!);
            edit.EstimateMinutes = 90;
            var saveErrors = _c.SaveTask(edit);
            await SettleAsync();
            var t2After = Minutes(FutureBooked(new[] { t2 }));
            var t1Events = FutureBooked(new[] { t1 }).Select(b => b.EventId).ToList();
            _c.SetDone(t1, true);
            await SettleAsync();
            var t1Gone = await GoneAsync(t1Events);
            var ok13 = saveErrors.Count == 0 && t2After < t2Before && t1Events.Count > 0 && t1Gone == t1Events.Count && FutureBooked(new[] { t1 }).Count == 0;
            _report.Pass("13", Booking, "Lower estimate loses future time; Done deletes the task's future events", ok13,
                "task 2 booked minutes " + t2Before + " -> " + t2After + "; task 1 events " + t1Events.Count + ", gone by ID: " + t1Gone);

            // Check 14: a High priority task due on the next work day is booked.
            var t3 = AddTask(testTasks, 3, 60, Priority.High, NextWorkDay());
            await SettleAsync();
            var t3Blocks = FutureBooked(new[] { t3 });
            var verify14 = await VerifyOnceAsync(t3Blocks);
            _report.Pass("14", Booking, "A High priority task due on the next work day is booked", t3Blocks.Count > 0 && verify14.Bad == 0,
                "blocks booked: " + t3Blocks.Count + ", found exactly once by tag: " + verify14.Ok + "; refused: " + Rules(RefusedRules()));

            await DailyUseAsync(testTasks, t2);

            // Check 15: Pause holds every write; Resume carries them out.
            var t3Events = t3Blocks.Select(b => b.EventId).ToList();
            var wp = _c.SessionWrites;
            _c.SetPaused(true);
            _c.SetDone(t3, true);
            await SettleAsync();
            var whilePaused = Delta(wp, _c.SessionWrites);
            var refusedPaused = RefusedRules();
            var stillThere = t3Events.Count - await GoneAsync(t3Events);
            _c.SetPaused(false);
            await SettleAsync();
            var t3Gone = await GoneAsync(t3Events);
            var ok15 = whilePaused == 0 && refusedPaused.Length > 0 && refusedPaused.All(r => r == "C10") && stillThere == t3Events.Count && t3Events.Count > 0 && t3Gone == t3Events.Count;
            _report.Pass("15", Booking, "Pause: Done changes nothing in Outlook; after Resume the events are deleted", ok15,
                "writes while paused: " + whilePaused + ", refused: " + Rules(refusedPaused) + ", events still there: " + stillThere + " of " + t3Events.Count + "; after Resume gone by ID: " + t3Gone);

            await RemovalAsync(testTasks);
        }

        /// <summary>M3 checks with booking on: rename (R1), a repeating task (R2), lunch (R3), and the daily backup (R4).</summary>
        private async Task DailyUseAsync(List<string> testTasks, string t2)
        {
            // R1: a renamed task's future appointments get the new title (PATCH subject only), once.
            var t2Events = FutureBooked(new[] { t2 }).Count;
            var r0 = _c.SessionRenamed;
            var renamed = AppController.CopyOf(_c.FindTask(t2)!);
            renamed.Title = TitlePrefix + "2 renamed (safe to delete)";
            _extraSensitive.Add(renamed.Title);
            var renameErrors = _c.SaveTask(renamed);
            await SettleAsync();
            var r1 = _c.SessionRenamed - r0;
            var quiet = await TwoQuietSyncsAsync();
            var r2 = _c.SessionRenamed - r0;
            _report.Pass("R1", DailyUse, "Rename a task: its booked appointments get the new title, once", renameErrors.Count == 0 && t2Events > 0 && r1 == t2Events && r2 == r1 && quiet.Quiet,
                "events of the task: " + t2Events + ", renamed: " + r1 + ", renamed again in two more syncs: " + (r2 - r1) + "; " + quiet.Detail);

            // R2: a repeating task is booked on its days, each block exactly once; deleting the series removes its future events.
            var series = _c.NewTask();
            series.Title = TitlePrefix + "4 repeating (safe to delete)";
            series.EstimateMinutes = 30;
            series.Recurrence = new RecurrenceRule { Kind = RecurrenceKind.Daily, StartDate = CalendarWindow.LocalToday(DateTime.UtcNow, _c.Zone) };
            _extraSensitive.Add(series.Title);
            var seriesErrors = _c.SaveTask(series);
            testTasks.Add(series.Id);
            await SettleAsync();
            var occurrences = _c.Tasks.Where(t => t.SeriesId == series.Id).Select(t => t.Id).ToList();
            testTasks.AddRange(occurrences);
            var seriesBlocks = FutureBooked(occurrences);
            var verifySeries = await VerifyOnceAsync(seriesBlocks);
            var days = seriesBlocks.Select(b => TimeZoneInfo.ConvertTimeFromUtc(b.StartUtc, _c.Zone).Date).Distinct().Count();
            var onTheirDay = seriesBlocks.All(b => _c.FindTask(b.TaskId)?.OccurrenceDate?.Date == TimeZoneInfo.ConvertTimeFromUtc(b.StartUtc, _c.Zone).Date);
            var seriesEvents = seriesBlocks.Select(b => b.EventId).ToList();
            foreach (var id in occurrences.Concat(new[] { series.Id }))
            {
                _c.DeleteTask(id);
            }

            await SettleAsync();
            var seriesGone = await GoneAsync(seriesEvents);
            _report.Pass("R2", DailyUse, "A repeating task is booked on its own days, once each; deleting it removes its future events",
                seriesErrors.Count == 0 && occurrences.Count > 0 && seriesBlocks.Count > 0 && verifySeries.Bad == 0 && onTheirDay && seriesGone == seriesEvents.Count,
                "occurrences: " + occurrences.Count + ", booked blocks: " + seriesBlocks.Count + " on " + days + " days, each on its own day: " + Yes(onTheirDay)
                + "; found exactly once by tag: " + verifySeries.Ok + ", not: " + verifySeries.Bad + "; after deleting, gone by ID: " + seriesGone + " of " + seriesEvents.Count);

            // R3: lunch on the next work day, at the first time it is allowed; then removed.
            var day = NextWorkDay();
            string? lunchProblem = "no time tried";
            for (var m = 11 * 60; m <= 15 * 60 && lunchProblem != null; m += 30)
            {
                lunchProblem = _c.AddLunch(m, 30, day);
            }

            await SettleAsync();
            var lunch = _c.Tasks.FirstOrDefault(t => Lunch.Is(t) && !t.Done && TimeZoneInfo.ConvertTimeFromUtc(t.LunchStartUtc!.Value, _c.Zone).Date == day);
            if (lunch != null)
            {
                testTasks.Add(lunch.Id);
            }

            var lunchBlocks = lunch == null ? new List<BookedBlock>() : FutureBooked(new[] { lunch.Id });
            var verifyLunch = await VerifyOnceAsync(lunchBlocks);
            var atItsTime = lunch != null && lunchBlocks.Count == 1 && lunchBlocks[0].StartUtc == lunch.LunchStartUtc && lunchBlocks[0].EndUtc == lunch.LunchEndUtc;
            var lunchEvents = lunchBlocks.Select(b => b.EventId).ToList();
            if (lunch != null)
            {
                _c.DeleteTask(lunch.Id);
                testTasks.Remove(lunch.Id);
            }

            await SettleAsync();
            var lunchGone = await GoneAsync(lunchEvents);
            _report.Pass("R3", DailyUse, "Add lunch: one Out of Office appointment at its time; removing it deletes it", lunchProblem == null && atItsTime && verifyLunch.Bad == 0 && lunchGone == lunchEvents.Count,
                (lunchProblem == null ? "added for " + day.ToString("ddd", CultureInfo.InvariantCulture) : "not added: " + lunchProblem) + "; booked at its time: " + Yes(atItsTime)
                + ", found exactly once by tag: " + verifyLunch.Ok + "; after removing, gone by ID: " + lunchGone + " of " + lunchEvents.Count);

            // R5: weekly export (v1.1) of this week, to a temporary file that is deleted again.
            var weekStart = WeekView.StartOfWeek(CalendarWindow.LocalToday(DateTime.UtcNow, _c.Zone));
            var exportPath = Path.Combine(Path.GetTempPath(), "TaskPlanner-selftest-" + Guid.NewGuid().ToString("N") + ".csv");
            int exported;
            string csv;
            try
            {
                await _c.ExportWeekAsync(weekStart, exportPath);
                exported = _c.LastExportRows;
                csv = File.Exists(exportPath) ? File.ReadAllText(exportPath) : string.Empty;
            }
            finally
            {
                if (File.Exists(exportPath))
                {
                    File.Delete(exportPath);
                }
            }

            var weekEnd = TimeZoneInfo.ConvertTimeToUtc(DateTime.SpecifyKind(weekStart.AddDays(7), DateTimeKind.Unspecified), _c.Zone);
            var weekFrom = TimeZoneInfo.ConvertTimeToUtc(DateTime.SpecifyKind(weekStart, DateTimeKind.Unspecified), _c.Zone);
            var expected = _c.BookedNow.Count(b => b.TaskId != WriteTest.TaskId && b.StartUtc >= weekFrom && b.StartUtc < weekEnd);
            var lines = csv.Split(new[] { "\r\n" }, StringSplitOptions.None);
            var header = Array.IndexOf(lines, "\"Date\",\"Day\",\"Start\",\"End\",\"Minutes\",\"Task\",\"Type\",\"Task status\",\"Event\"");
            var dataRows = header < 0 ? -1 : lines.Skip(header + 1).TakeWhile(l => l.Length > 0).Count();
            var exportLogged = LogScan.Load(_paths.LogsDirectory).Events(_startUtc, "export.week").Count;
            _report.Pass("R5", DailyUse, "Export a week: a CSV row for each of the app's events and each other meeting that week, file removed again",
                header > 0 && dataRows == exported && exported - _c.LastExportMeetings >= expected && csv.StartsWith("\uFEFF", StringComparison.Ordinal) && exportLogged > 0,
                "rows exported: " + exported + " (meetings: " + _c.LastExportMeetings + "), the app's events in the event map this week: " + expected + ", rows in the file: " + dataRows + ", export logged: " + Yes(exportLogged > 0));

            // R4: today's backup copy exists, with the two data files only.
            var today = "daily-" + CalendarWindow.LocalToday(DateTime.UtcNow, _c.Zone).ToString("yyyyMMdd", CultureInfo.InvariantCulture);
            var backup = BackupService.List(_paths).FirstOrDefault(b => b.Name == today);
            var files = backup == null ? new string[0] : Directory.GetFiles(backup.Folder).Select(Path.GetFileName).OrderBy(n => n, StringComparer.Ordinal).ToArray();
            _report.Pass("R4", DailyUse, "Today's backup copy exists and holds only tasks.json and settings.json", backup != null && files.SequenceEqual(new[] { "settings.json", "tasks.json" }),
                backup == null ? "no copy for today" : "files: " + string.Join(", ", files) + "; copies kept: " + BackupService.List(_paths).Count);
        }

        /// <summary>Check 17: back to Preview changes nothing; removal deletes exactly the app's future events it lists.</summary>
        private async Task RemovalAsync(List<string> testTasks)
        {
            var w = _c.SessionWrites;
            _c.SetBooking(false);
            await SettleAsync();
            var previewWrites = Delta(w, _c.SessionWrites);
            if (_c.IsPaused)
            {
                // Paused by C9 or by an earlier step: in Preview, Resume writes nothing for the scheduler, and removal may run.
                _c.SetPaused(false);
                await SettleAsync();
            }

            var listed = _c.FutureBookedEvents();
            var events = _c.BookedNow.Where(b => listed.Any(l => l.BlockId == b.BlockId)).Select(b => b.EventId).ToList();
            var message = await _c.RemoveFutureEventsAsync(listed.Select(l => l.BlockId).ToList());
            var gone = await GoneAsync(events);
            var left = _c.FutureBookedEvents().Count;
            _report.Pass("17", Booking, "Preview changes nothing; removal deletes exactly the listed future events", previewWrites == 0 && gone == events.Count && left == 0 && !_c.IsBooking,
                "writes after switching to Preview: " + previewWrites + "; listed " + listed.Count + ", gone by ID: " + gone + ", still listed: " + left + "; booking now: " + (_c.IsBooking ? "on" : "off (Preview)"));

            if (FutureBooked(testTasks).Count > 0)
            {
                return; // their events are still in Outlook: the clean-up tries again and says so
            }

            foreach (var id in testTasks)
            {
                _c.DeleteTask(id);
            }

            testTasks.Clear();
            await SettleAsync();
        }

        // ---------------------------------------------------------------- others and logs (checks 18 to 22, B2)

        private async Task OthersAsync(Dictionary<string, string>? before)
        {
            var after = await SnapshotAsync();
            if (before == null || after == null)
            {
                _report.Add("18", Others, "Every other meeting and appointment unchanged", CheckResult.Blocked, "a calendar read for the comparison failed");
            }
            else
            {
                var compared = before.Keys.Where(k => !_appEventIds.Contains(k)).ToList();
                var changed = compared.Count(k => after.TryGetValue(k, out var sig) && sig != before[k]);
                var missing = compared.Count(k => !after.ContainsKey(k));
                var added = after.Keys.Count(k => !before.ContainsKey(k) && !_appEventIds.Contains(k));
                _report.Pass("18", Others, "Every other meeting and appointment unchanged (time, status, title)", changed == 0 && missing == 0,
                    "compared " + compared.Count + " events in the next 4 weeks: changed " + changed + ", gone " + missing + "; new during the run (not the app's): " + added
                    + (changed + missing > 0 ? ". If you or a colleague changed a meeting during the run, that shows here" : string.Empty));
            }

            _report.Pass("19", Others, "Write requests blocked by the guards this session", ReadOnlyGuardHandler.BlockedCount == 0, "blocked: " + ReadOnlyGuardHandler.BlockedCount);

            var scan = LogScan.Load(_paths.LogsDirectory);
            var writes = scan.WriteCalls();
            _report.Pass("20", Others, "Every write in the logs went to /me/calendar/events with a block= field", writes.Writes > 0 && writes.Writes == writes.WithBlock,
                "writes: " + writes.Writes + ", with block=: " + writes.WithBlock);

            var secrets = Sensitive();
            var hits = scan.Occurrences(secrets);
            var at = scan.Addresses();
            var jwt = scan.Count("eyJ");
            _report.Pass("21", Others, "No task title, task note, meeting title, address or token in the logs", hits == 0 && at == 0 && jwt == 0,
                "values searched: " + LogScan.Searchable(secrets).Count + " of " + secrets.Count + " (task titles and notes, meeting titles read, the account name; single short words are skipped); found: " + hits + "; addresses: " + at + "; 'eyJ': " + jwt);

            var export = _c.BuildExport();
            var settings = export.Entries.FirstOrDefault(e => e.Name == "settings.json")?.Text ?? string.Empty;
            var exportText = string.Join("\n", export.Entries.Select(e => e.Text));
            var exportHits = LogScan.FromText(exportText).Occurrences(secrets);
            var fields = new[] { "\"rules\"", "\"bookingEnabled\"", "\"paused\"", "\"writeTest\"", "\"window\"" }.All(settings.Contains);
            var passedMasked = settings.Contains("\"step\": \"Passed\"") && settings.Contains("\"eventId\": \"****");
            _report.Pass("22", Others, "Export logs: settings.json complete, IDs masked, no titles", fields && passedMasked && exportHits == 0,
                "fields present: " + Yes(fields) + ", write test Passed with masked event ID: " + Yes(passedMasked) + ", sensitive values in the export: " + exportHits + ", files: " + export.Entries.Count);

            var matches = scan.Events(_startUtc, "sync.match");
            var tagsMissing = scan.Events(_startUtc, "sync.tags-missing").Count;
            var c4c5 = scan.Since(_startUtc).Count(l => l.Contains(" safety.refused ") && (l.Contains(" rule=C4") || l.Contains(" rule=C5")));
            var lookups = scan.Events(_startUtc, "graph.tag-lookup").Count;
            var unmatched = matches.Count(l => !l.Contains(" unmatched=0"));
            _report.Pass("B2", Others, "Sync log: the app's events recognised, no C4/C5 refusals, tags looked up before creates", matches.Count > 0 && unmatched == 0 && tagsMissing == 0 && c4c5 == 0 && lookups > 0,
                "sync.match lines: " + matches.Count + " (with unmatched above 0: " + unmatched + "), sync.tags-missing: " + tagsMissing + ", C4/C5 refusals: " + c4c5 + ", tag lookups: " + lookups);
        }

        private void Manual()
        {
            _report.Add("1", ManualSection, "Installer hash", CheckResult.Manual, "checked by the PowerShell script; see its lines at the top of the results");
            _report.Add("W1-W6", ManualSection, "Window size and place", CheckResult.Manual, "passed on v0.3.2 (2026-12-07); the code that sizes and places the window is unchanged since. Needs your eyes, not automated");
            _report.Add("11", ManualSection, "Drag a booked block in Outlook; the app keeps your time", CheckResult.Manual, "needs a change made by you in Outlook. Covered by automated tests in the build (EventMap); optional by hand");
            _report.Add("12", ManualSection, "Delete a booked block in Outlook; it is not recreated", CheckResult.Manual, "needs a change made by you in Outlook. Covered by automated tests in the build; optional by hand");
            _report.Add("16", ManualSection, "Attendee added to a block: never changed again", CheckResult.Manual, "optional; needs a second mailbox you control. The app itself never adds attendees");
            _report.Add("23", ManualSection, "Uninstall and reinstall", CheckResult.Manual, "optional (Gate 2 follow-up); not run, because it removes the app mid-test");
            _report.Add("M1", ManualSection, "Theme: Settings › Appearance applies to every window at once and survives a restart", CheckResult.Manual, "needs your eyes; the theme choice itself is covered by automated tests in the build");
            _report.Add("M2", ManualSection, "Repeat editor: the plain sentence and the next 5 dates look right", CheckResult.Manual, "needs your eyes; the rules are covered by automated tests in the build");
            _report.Add("M3", ManualSection, "Morning review: the tray prompt on the first launch of a work day", CheckResult.Manual,
                "comes once a day, so the run cannot trigger it on demand" + (_c.SettingsNow.LastMorningReviewDate == null ? string.Empty : "; last prompt check: " + _c.SettingsNow.LastMorningReviewDate.Value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)));
            _report.Add("M4", ManualSection, "Restore a backup (Settings › Backup and restore)", CheckResult.Manual, "optional: it replaces your tasks with the backup's and pauses booking, so the run does not do it. Covered by automated tests in the build");
            _report.Add("M5", ManualSection, "Today: step to other days and back", CheckResult.Manual, "needs your eyes");
            _report.Add("M6", ManualSection, "Export a week from Settings and from the Week screen; the file opens in Excel", CheckResult.Manual, "needs your eyes and a place to save; R5 checks the file's content automatically");
            _report.Add("24", ManualSection, "Gate 4 decision", CheckResult.Manual, "yours: accept v1.0 after a day of daily use");
        }

        // ---------------------------------------------------------------- clean-up

        private async Task CleanUpAsync(List<string> testTasks, bool paused0, bool booking0)
        {
            try
            {
                if (testTasks.Count > 0)
                {
                    // The run stopped early: take the self-test tasks' events out of Outlook, then the tasks.
                    var blocks = FutureBooked(testTasks).Select(b => b.BlockId).ToList();
                    if (blocks.Count > 0)
                    {
                        _c.SetBooking(false); // Preview first: Resume then writes nothing for the scheduler
                        if (_c.IsPaused)
                        {
                            _c.SetPaused(false);
                        }

                        var msg = await _c.RemoveFutureEventsAsync(blocks);
                        _report.Notes.Add("Clean-up after an early stop removed the self-test tasks' events: " + msg);
                    }

                    foreach (var id in testTasks)
                    {
                        _c.DeleteTask(id);
                    }

                    _c.SetBooking(false);
                }

                _c.SetPaused(paused0);
                var restored = string.Empty;
                if (booking0 && !_c.IsBooking && testTasks.Count == 0 && _report.Count(CheckResult.Failed) == 0 && _report.Count(CheckResult.Blocked) == 0)
                {
                    // Daily use was approved (Gate 3, 2026-12-07): a clean run puts booking back as it was.
                    var refusal = _c.SetBooking(true);
                    restored = refusal == null ? " Booking was on before the run and the run passed, so it is on again." : " Booking could not be switched on again: " + refusal;
                }

                await SettleAsync();
                _report.Notes.Add("Left as: booking " + (_c.IsBooking ? "on" : "off (Preview only)") + ", " + (_c.IsPaused ? "paused" : "not paused")
                    + ". Before the run: booking " + (booking0 ? "on" : "off") + ", " + (paused0 ? "paused" : "not paused") + "."
                    + restored
                    + (booking0 && !_c.IsBooking ? " Check 17 switches booking off; switch it on again in Settings." : string.Empty));
                var leftover = _c.Tasks.Count(t => t.Title.StartsWith(TitlePrefix, StringComparison.Ordinal));
                if (leftover > 0)
                {
                    _report.Notes.Add(leftover + " self-test task(s) are still in the task list: delete them by hand.");
                }
            }
            catch (Exception ex)
            {
                _log.Exception(LogLevel.Error, "SelfTest", "selftest.cleanup-failed", ex);
                _report.Notes.Add("Clean-up did not finish (" + ex.GetType().Name + "). Open Task Planner, check Settings, and delete any \"" + TitlePrefix + "...\" task.");
            }
        }

        // ---------------------------------------------------------------- helpers

        private string AddTask(List<string> ids, int n, int minutes, Priority priority, DateTime? dueLocal)
        {
            var t = _c.NewTask();
            t.Title = TitlePrefix + n + " (safe to delete)";
            t.EstimateMinutes = minutes;
            t.Priority = priority;
            if (dueLocal != null)
            {
                t.DeadlineKind = DeadlineKind.EndOfDay;
                t.DeadlineLocal = dueLocal.Value.Date;
            }

            var errors = _c.SaveTask(t);
            if (errors.Count > 0)
            {
                throw new InvalidOperationException("The self-test task was refused: " + errors.Count + " reason(s).");
            }

            ids.Add(t.Id);
            _extraSensitive.Add(t.Title);
            return t.Id;
        }

        private DateTime NextWorkDay()
        {
            var day = CalendarWindow.LocalToday(DateTime.UtcNow, _c.Zone).AddDays(1);
            for (var i = 0; i < 14 && !_c.Rules.WorkDays.Contains(day.DayOfWeek); i++)
            {
                day = day.AddDays(1);
            }

            return day;
        }

        /// <summary>One sync, as Sync now; it also waits for any sync a change asked for.</summary>
        private async Task SettleAsync()
        {
            await _c.RefreshAsync(true);
            foreach (var b in _c.BookedNow)
            {
                _appEventIds.Add(b.EventId);
            }
        }

        private async Task<(bool Quiet, string Detail)> TwoQuietSyncsAsync()
        {
            var a = _c.SessionWrites;
            await SettleAsync();
            var first = Delta(a, _c.SessionWrites);
            var b = _c.SessionWrites;
            await SettleAsync();
            var second = Delta(b, _c.SessionWrites);
            var refused = RefusedRules();
            return (first == 0 && second == 0 && refused.Length == 0 && _c.LastReadUtc != null,
                "writes in sync 1: " + first + ", sync 2: " + second + "; refused in the last sync: " + Rules(refused));
        }

        private List<BookedBlock> FutureBooked(IEnumerable<string>? taskIds)
        {
            var set = taskIds == null ? null : new HashSet<string>(taskIds, StringComparer.Ordinal);
            var now = DateTime.UtcNow;
            return _c.BookedNow.Where(b => !b.Removed && !b.Released && b.StartUtc > now && (set == null || set.Contains(b.TaskId))).ToList();
        }

        private static int Minutes(IEnumerable<BookedBlock> blocks) => (int)blocks.Sum(b => (b.EndUtc - b.StartUtc).TotalMinutes);

        private static int Delta((int Created, int Moved, int Deleted) a, (int Created, int Moved, int Deleted) b) =>
            (b.Created - a.Created) + (b.Moved - a.Moved) + (b.Deleted - a.Deleted);

        private string[] RefusedRules() => _c.LastOutcome?.Gate?.Refused.Select(r => r.Value.Rule).Distinct().OrderBy(r => r, StringComparer.Ordinal).ToArray() ?? Array.Empty<string>();

        private static string Rules(string[] rules) => rules.Length == 0 ? "none" : string.Join(",", rules);

        /// <summary>Each block's tag found on exactly one event, its booked one (C5, call 7).</summary>
        private Task<(int Ok, int Bad)> VerifyOnceAsync(IReadOnlyList<BookedBlock> blocks) =>
            _c.WithGraphAsync(async (r, w) =>
            {
                int ok = 0, bad = 0;
                foreach (var b in blocks)
                {
                    var l = await w.LookUpTagAsync(b.BlockId, CancellationToken.None);
                    var live = await w.ReReadDetailedAsync(b.EventId, CancellationToken.None);
                    if (OneEvent(l, b.EventId) && live.Outcome == ReReadOutcome.Found && live.Event != null && !live.Event.HasAttendees)
                    {
                        ok++;
                    }
                    else
                    {
                        bad++;
                    }
                }

                return (ok, bad);
            }, (0, blocks.Count));

        /// <summary>How many of the events are gone when re-read by their IDs.</summary>
        private Task<int> GoneAsync(IReadOnlyList<string> eventIds) =>
            _c.WithGraphAsync(async (r, w) =>
            {
                var n = 0;
                foreach (var id in eventIds)
                {
                    if ((await w.ReReadDetailedAsync(id, CancellationToken.None)).Outcome == ReReadOutcome.NotFound)
                    {
                        n++;
                    }
                }

                return n;
            }, -1);

        private static bool OneEvent(TagLookup? l, string eventId) =>
            l != null && l.Status == ReReadStatus.Found && l.Events.Count == 1 && l.Events[0].EventId == eventId;

        private static string Describe(TagLookup? l) => l == null ? "not run" : l.Status == ReReadStatus.Found ? l.Events.Count + " event(s)" : l.Status.ToString();

        /// <summary>Every event in the next four weeks, by ID: times, status and a hash of the title (kept in memory only).</summary>
        private async Task<Dictionary<string, string>?> SnapshotAsync()
        {
            var now = DateTime.UtcNow;
            var read = await _c.WithGraphAsync<CalendarReadResult?>(async (r, w) => await r.ReadCalendarViewAsync(now.AddHours(-1), now.AddDays(28), CancellationToken.None), null);
            if (read == null || read.Outcome != ReadOutcome.Complete)
            {
                return null;
            }

            _extraSensitive.AddRange(read.Titles.Values.Where(t => t.Trim().Length >= 4));
            var result = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var e in read.Events)
            {
                if (e.OwnershipTag != null)
                {
                    _appEventIds.Add(e.Id);
                    continue;
                }

                read.Titles.TryGetValue(e.Id, out var title);
                result[e.Id] = e.StartUtc.Ticks + "|" + e.EndUtc.Ticks + "|" + e.ShowAs + "|" + e.IsCancelled + "|" + e.IsAllDay + "|" + Hash(title);
            }

            return result;
        }

        private static string Hash(string? s)
        {
            using (var sha = SHA256.Create())
            {
                return Convert.ToBase64String(sha.ComputeHash(Encoding.UTF8.GetBytes(s ?? string.Empty)));
            }
        }

        private List<string> Sensitive()
        {
            var all = new List<string>(_c.SensitiveNow);
            all.AddRange(_c.MeetingTitlesInMemory);
            all.AddRange(_extraSensitive);
            foreach (var t in _c.Tasks)
            {
                all.Add(t.Title);
                all.Add(t.Notes);
            }

            return all.Where(v => !string.IsNullOrWhiteSpace(v) && v.Trim().Length >= 4).Select(v => v.Trim()).Distinct().ToList();
        }

        private void BlockAll(string section, string why, params string[] ids)
        {
            foreach (var id in ids)
            {
                _report.Add(id, section, "Not run", CheckResult.Blocked, why);
            }
        }

        private void BlockEverything(string why)
        {
            BlockAll(WriteTestSection, why, "7", "4", "5", "6", "8");
            BlockAll(Booking, why, "9", "B1", "10", "13", "14", "15", "17");
            BlockAll(DailyUse, why, "R1", "R2", "R3", "R4", "R5");
            BlockAll(Others, why, "18", "19", "20", "21", "22", "B2");
        }

        private static string Yes(bool b) => b ? "yes" : "no";

        private void WriteOutputs()
        {
            Directory.CreateDirectory(_outDir);
            var scrubber = new SelfTestScrubber(Sensitive());
            File.WriteAllText(Path.Combine(_outDir, "app-results.txt"), _report.ToText(scrubber), new UTF8Encoding(false));
            File.WriteAllText(Path.Combine(_outDir, "app-results.tsv"), _report.ToTsv(scrubber), new UTF8Encoding(false));
            var lines = LogScan.Load(_paths.LogsDirectory).Since(_updateSinceUtc ?? _startUtc).Select(scrubber.Scrub);
            File.WriteAllText(Path.Combine(_outDir, "app-log-excerpt.txt"), string.Join("\n", lines) + "\n", new UTF8Encoding(false));
        }
    }
}
