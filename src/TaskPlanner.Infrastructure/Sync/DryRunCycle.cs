using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using TaskPlanner.Core.Calendar;
using TaskPlanner.Core.Identity;
using TaskPlanner.Core.Planning;
using TaskPlanner.Core.Safety;
using TaskPlanner.Infrastructure.Graph;
using TaskPlanner.Infrastructure.Logging;
using TaskPlanner.Infrastructure.Storage;

namespace TaskPlanner.Infrastructure.Sync
{
    public sealed class SyncOutcome
    {
        public ReadOutcome ReadOutcome { get; set; }
        public CalendarReadResult? Read { get; set; }
        public SchedulePlan? Plan { get; set; }
        public UtcRange Window { get; set; }
        public int WindowDays { get; set; }
        public int WouldCreate { get; set; }
        public int WouldMove { get; set; }
        public int WouldDelete { get; set; }
        public int WouldRename { get; set; }

        /// <summary>The gate's report. In M1 every intent is refused under C10 (dry-run).</summary>
        public RunReport? Gate { get; set; }

        /// <summary>Writes Outlook confirmed in this sync (M2).</summary>
        public int Created { get; set; }
        public int Moved { get; set; }
        public int Deleted { get; set; }
        public int Renamed { get; set; }

        /// <summary>Changes the owner made in Outlook, found by this sync's read (M2).</summary>
        public EventMapChanges? OutlookChanges { get; set; }

        /// <summary>C9: the sync stopped at the cap; booking must pause and the user be alerted.</summary>
        public bool PausedByCap { get; set; }

        /// <summary>C11: a write got 401 or 403; no further writes until the user signs in again.</summary>
        public bool StoppedByAuth { get; set; }
    }

    public sealed class DryRunOptions
    {
        public PlanningRules Rules { get; set; } = new PlanningRules();
        public TimeZoneInfo Zone { get; set; } = TimeZoneInfo.Utc;
        public BindingStatus Binding { get; set; }
        public int StartDays { get; set; } = 14;
        public int MaxDays { get; set; } = 84;
    }

    /// <summary>
    /// The M1 sync in Preview: <see cref="SyncCycle"/> with booking off and no write path. Every intended write is refused (C10).
    /// </summary>
    public static class DryRunCycle
    {
        public static Task<SyncOutcome> RunAsync(GraphReader reader, TasksFile tasks, DryRunOptions options, DateTime nowUtc, ILog log, CancellationToken cancellationToken)
        {
            if (options == null)
            {
                throw new ArgumentNullException(nameof(options));
            }

            return SyncCycle.RunAsync(reader, null, tasks, new SyncOptions
            {
                Rules = options.Rules,
                Zone = options.Zone,
                Binding = options.Binding,
                StartDays = options.StartDays,
                MaxDays = options.MaxDays,
                Booking = false,
            }, nowUtc, log, cancellationToken);
        }
    }
}
