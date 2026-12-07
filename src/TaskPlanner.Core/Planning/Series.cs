using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace TaskPlanner.Core.Planning
{
    /// <summary>What <see cref="Series.Refresh"/> changed, by task ID (for the log: IDs only).</summary>
    public sealed class SeriesChanges
    {
        public List<string> Added { get; } = new List<string>();
        public List<string> Updated { get; } = new List<string>();
        public List<string> Removed { get; } = new List<string>();
        public bool Any => Added.Count + Updated.Count + Removed.Count > 0;
    }

    /// <summary>
    /// Keeps a repeating task's occurrences (SPEC section 9, Recurrence): each occurrence is an ordinary task for one
    /// day, booked 2 weeks ahead. Series edits reach occurrences from today on that are not Done; past ones keep what
    /// they were. Pure: the caller passes today's local date.
    /// </summary>
    public static class Series
    {
        public const int DaysAhead = 14;

        /// <summary>Done or missed occurrences older than this are dropped from the task list.</summary>
        public const int KeepPastDays = 30;

        public static string OccurrenceId(string seriesId, DateTime date) => seriesId + "@" + date.ToString("yyyyMMdd", CultureInfo.InvariantCulture);

        public static SeriesChanges Refresh(List<TaskItem> tasks, DateTime today, PlanningRules rules)
        {
            today = today.Date;
            var changes = new SeriesChanges();
            var workDays = (IReadOnlyCollection<DayOfWeek>)(rules?.WorkDays ?? new List<DayOfWeek>());
            var series = tasks.Where(t => t.Recurrence != null).ToDictionary(t => t.Id, StringComparer.Ordinal);
            var last = today.AddDays(DaysAhead - 1);

            // Occurrences whose series is gone or ended, or whose date the rule no longer gives: removed from tomorrow on.
            // Old occurrences: dropped after KeepPastDays.
            foreach (var o in tasks.Where(t => t.SeriesId != null && t.OccurrenceDate != null).ToList())
            {
                var date = o.OccurrenceDate!.Value.Date;
                bool remove;
                if (date < today.AddDays(-KeepPastDays))
                {
                    remove = true;
                }
                else if (date <= today || o.Done)
                {
                    remove = false; // today and the past keep what they were
                }
                else if (!series.TryGetValue(o.SeriesId!, out var s) || s.Done)
                {
                    remove = true;
                }
                else
                {
                    remove = !Recurrence.FallsOn(s.Recurrence!, date, workDays);
                }

                if (remove)
                {
                    tasks.Remove(o);
                    changes.Removed.Add(o.Id);
                }
            }

            // Past lunches are history only: dropped after KeepPastDays, like old occurrences.
            foreach (var l in tasks.Where(t => Lunch.Is(t) && t.LunchEndUtc!.Value < today.AddDays(-KeepPastDays)).ToList())
            {
                tasks.Remove(l);
                changes.Removed.Add(l.Id);
            }

            foreach (var s in series.Values.Where(s => !s.Done))
            {
                var have = new HashSet<string>(tasks.Where(t => t.SeriesId == s.Id).Select(t => t.Id), StringComparer.Ordinal);
                foreach (var o in tasks.Where(t => t.SeriesId == s.Id && !t.Done && t.OccurrenceDate != null && t.OccurrenceDate.Value.Date >= today))
                {
                    if (Copy(s, o))
                    {
                        changes.Updated.Add(o.Id);
                    }
                }

                foreach (var date in Recurrence.Between(s.Recurrence!, today, last, workDays))
                {
                    var id = OccurrenceId(s.Id, date);
                    if (have.Contains(id))
                    {
                        continue; // also when Done: a finished occurrence is never made again
                    }

                    var o = new TaskItem
                    {
                        Id = id,
                        SeriesId = s.Id,
                        OccurrenceDate = date,
                        CreatedUtc = s.CreatedUtc,
                        DeadlineKind = DeadlineKind.EndOfDay,
                        DeadlineLocal = date,
                    };
                    Copy(s, o);
                    tasks.Add(o);
                    changes.Added.Add(id);
                }
            }

            return changes;
        }

        /// <summary>Copies the series' editable fields to an occurrence. True when something changed.</summary>
        private static bool Copy(TaskItem s, TaskItem o)
        {
            var changed = o.Title != s.Title || o.Notes != s.Notes || o.EstimateMinutes != s.EstimateMinutes || o.Priority != s.Priority;
            o.Title = s.Title;
            o.Notes = s.Notes;
            o.EstimateMinutes = s.EstimateMinutes;
            o.Priority = s.Priority;
            return changed;
        }
    }
}
