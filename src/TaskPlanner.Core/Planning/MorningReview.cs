using System;
using System.Collections.Generic;
using System.Linq;

namespace TaskPlanner.Core.Planning
{
    /// <summary>
    /// The morning review (SPEC section 9): on the first launch of each workday, one Done/Not done prompt for each task
    /// whose last block has passed. Pure: the caller passes today's local date and the plan's statuses.
    /// </summary>
    public static class MorningReview
    {
        /// <summary>True on a work day that has not had its review yet.</summary>
        public static bool Due(DateTime? lastReviewDate, DateTime today, IReadOnlyCollection<DayOfWeek> workDays) =>
            workDays != null && workDays.Contains(today.DayOfWeek) && (lastReviewDate == null || lastReviewDate.Value.Date != today.Date);

        /// <summary>Tasks waiting for Done or Not done. Lunch is never reviewed.</summary>
        public static IReadOnlyList<string> TasksToReview(IReadOnlyDictionary<string, TaskPlanStatus> status, IEnumerable<TaskItem> tasks) =>
            tasks.Where(t => !t.Done && !Lunch.Is(t) && status.TryGetValue(t.Id, out var s) && s.State == TaskState.AwaitingReview)
                .Select(t => t.Id).ToList();
    }
}
