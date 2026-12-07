using System;
using System.Collections.Generic;
using System.Linq;

namespace TaskPlanner.Core.Planning
{
    /// <summary>Checks a task before it is saved. Circular waits are rejected (SPEC section 9, "Dependencies").</summary>
    public static class TaskValidation
    {
        public const int MaxTitleLength = 200;
        public const int MaxEstimateMinutes = 525;

        public static IReadOnlyList<string> Validate(TaskItem candidate, IReadOnlyList<TaskItem> allTasks)
        {
            if (candidate == null)
            {
                throw new ArgumentNullException(nameof(candidate));
            }

            var errors = new List<string>();
            if (string.IsNullOrWhiteSpace(candidate.Title))
            {
                errors.Add("Enter a title.");
            }
            else if (candidate.Title.Trim().Length > MaxTitleLength)
            {
                errors.Add("Titles are at most " + MaxTitleLength + " characters.");
            }

            if (candidate.EstimateMinutes < 15 || candidate.EstimateMinutes > MaxEstimateMinutes || candidate.EstimateMinutes % 15 != 0)
            {
                errors.Add("The estimate must be 15 minutes to 8 h 45 m, in 15-minute steps.");
            }

            if (candidate.DeadlineKind != DeadlineKind.None && candidate.DeadlineLocal == null)
            {
                errors.Add("Pick the deadline's date.");
            }

            if (candidate.Recurrence != null)
            {
                var all = (DayOfWeek[])Enum.GetValues(typeof(DayOfWeek));
                var rule = Recurrence.Validate(candidate.Recurrence, all);
                if (rule != null)
                {
                    errors.Add(rule);
                }

                if (candidate.DeadlineKind != DeadlineKind.None)
                {
                    errors.Add("A repeating task has no deadline: each one is due by the end of its day.");
                }

                if (candidate.WaitsFor != null && candidate.WaitsFor.Count > 0)
                {
                    errors.Add("A repeating task cannot wait for other tasks.");
                }
            }

            if (candidate.WaitsFor != null && (allTasks ?? Array.Empty<TaskItem>()).Any(t => t.Recurrence != null && candidate.WaitsFor.Contains(t.Id)))
            {
                errors.Add("A task cannot wait for a repeating task.");
            }

            var others = (allTasks ?? Array.Empty<TaskItem>()).Where(t => t.Id != candidate.Id).ToDictionary(t => t.Id, StringComparer.Ordinal);
            var waits = (candidate.WaitsFor ?? new List<string>()).Distinct(StringComparer.Ordinal).ToList();
            if (waits.Contains(candidate.Id))
            {
                errors.Add("A task cannot wait for itself.");
            }

            if (waits.Any(id => id != candidate.Id && !others.ContainsKey(id)))
            {
                errors.Add("It waits for a task that no longer exists.");
            }

            if (ReachesItself(candidate, others))
            {
                errors.Add("These tasks would wait for each other in a circle. Remove one of the waits.");
            }

            return errors;
        }

        private static bool ReachesItself(TaskItem candidate, IReadOnlyDictionary<string, TaskItem> others)
        {
            var seen = new HashSet<string>(StringComparer.Ordinal);
            var stack = new Stack<string>((candidate.WaitsFor ?? new List<string>()).Where(id => id != candidate.Id));
            while (stack.Count > 0)
            {
                var id = stack.Pop();
                if (id == candidate.Id)
                {
                    return true;
                }

                if (!seen.Add(id) || !others.TryGetValue(id, out var t))
                {
                    continue;
                }

                foreach (var next in t.WaitsFor ?? new List<string>())
                {
                    stack.Push(next);
                }
            }

            return false;
        }
    }
}
