using System;
using System.Collections.Generic;

namespace TaskPlanner.Core.Planning
{
    /// <summary>Checks Settings › Work schedule and Planning rules before they are saved.</summary>
    public static class RulesValidation
    {
        public static IReadOnlyList<string> Validate(PlanningRules rules)
        {
            if (rules == null)
            {
                throw new ArgumentNullException(nameof(rules));
            }

            var errors = new List<string>();
            if (rules.WorkDays == null || rules.WorkDays.Count == 0)
            {
                errors.Add("Pick at least one work day.");
            }

            if (rules.DayStartMinutes < 0 || rules.DayEndMinutes > 24 * 60)
            {
                errors.Add("The workday must start and end within the same day.");
            }
            else if (rules.DayEndMinutes <= rules.DayStartMinutes)
            {
                errors.Add("The workday must end after it starts.");
            }
            else if (rules.DayEndMinutes - rules.DayStartMinutes < rules.MinBlockMinutes)
            {
                errors.Add("The workday is shorter than the shortest block.");
            }

            if (rules.MinBlockMinutes < 15)
            {
                errors.Add("The shortest block is at least 15 minutes.");
            }
            else if (rules.MaxBlockMinutes > 240)
            {
                errors.Add("The longest block is at most 4 hours (240 minutes).");
            }
            else if (rules.MaxBlockMinutes < rules.MinBlockMinutes)
            {
                errors.Add("The longest block cannot be shorter than the shortest block.");
            }

            if (rules.GapMinutes < 0 || rules.GapMinutes > 60)
            {
                errors.Add("The gap between task blocks is 0 to 60 minutes.");
            }

            if (rules.MeetingBufferMinutes < 0 || rules.MeetingBufferMinutes > 60)
            {
                errors.Add("The buffer around meetings is 0 to 60 minutes.");
            }

            if (rules.KeepFreePercent < 0 || rules.KeepFreePercent > 50)
            {
                errors.Add("Keep 0 to 50 % of each day free.");
            }

            if (rules.ProtectMinutes < 0 || rules.ProtectMinutes > 120)
            {
                errors.Add("Blocks are protected for 0 to 120 minutes before they start.");
            }

            return errors;
        }
    }
}
