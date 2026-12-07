using System.Collections.Generic;
using System.Windows;

namespace TaskPlanner.App.Ui
{
    /// <summary>One line of the Today timeline (mockup "Today").</summary>
    internal sealed class TodayRowView
    {
        public string TimeText { get; set; } = "";
        public string Title { get; set; } = "";
        public string Detail { get; set; } = "";

        /// <summary>meeting, oof, freemeeting, block, free or now: picks colours and icons.</summary>
        public string Kind { get; set; } = "free";

        public bool IsPast { get; set; }
        public string? TaskId { get; set; }
        public IReadOnlyList<ChipView> Chips { get; set; } = new List<ChipView>();

        public double RowOpacity => IsPast && Kind != "now" ? 0.65 : 1.0;
        public Visibility NowVisibility => Kind == "now" ? Visibility.Visible : Visibility.Collapsed;
        public Visibility ItemVisibility => Kind == "now" ? Visibility.Collapsed : Visibility.Visible;
        public Visibility TitleButtonVisibility => Kind == "block" && TaskId != null ? Visibility.Visible : Visibility.Collapsed;
        public Visibility TitleTextVisibility => Kind == "block" && TaskId != null ? Visibility.Collapsed : Visibility.Visible;
        public Visibility LockVisibility => Kind == "meeting" || Kind == "oof" || Kind == "freemeeting" ? Visibility.Visible : Visibility.Collapsed;
        public Visibility DetailVisibility => string.IsNullOrEmpty(Detail) ? Visibility.Collapsed : Visibility.Visible;
        public Visibility ChipsVisibility => Chips.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
    }

    internal sealed class ChipView
    {
        public string Text { get; set; } = "";

        /// <summary>plain, risk or info.</summary>
        public string Kind { get; set; } = "plain";
    }

    /// <summary>A card in the Today side panel: review, deadline at risk, does not fit, waiting.</summary>
    internal sealed class SideCardView
    {
        public string Heading { get; set; } = "";
        public string Title { get; set; } = "";
        public string Text { get; set; } = "";
        public string Hint { get; set; } = "";

        /// <summary>review, risk, nofit, overdue or wait.</summary>
        public string Kind { get; set; } = "wait";

        public string TaskId { get; set; } = "";
        public Visibility ReviewVisibility => Kind == "review" ? Visibility.Visible : Visibility.Collapsed;
        public Visibility EditVisibility => Kind == "risk" || Kind == "nofit" || Kind == "overdue" ? Visibility.Visible : Visibility.Collapsed;
        public Visibility WarnIconVisibility => Kind == "risk" || Kind == "nofit" || Kind == "overdue" ? Visibility.Visible : Visibility.Collapsed;
        public Visibility HintVisibility => string.IsNullOrEmpty(Hint) ? Visibility.Collapsed : Visibility.Visible;
    }

    /// <summary>A row of the Tasks list (mockup "Tasks").</summary>
    internal sealed class TaskRowView
    {
        public string Id { get; set; } = "";
        public bool Done { get; set; }
        public string Title { get; set; } = "";
        public string Estimate { get; set; } = "";
        public string Priority { get; set; } = "";
        public string Deadline { get; set; } = "";
        public bool DeadlineOverdue { get; set; }
        public string Schedule { get; set; } = "";

        /// <summary>plain, risk, wait or review.</summary>
        public string ScheduleKind { get; set; } = "plain";

        public Visibility NotDoneVisibility => ScheduleKind == "review" ? Visibility.Visible : Visibility.Collapsed;
        public string DoneLabel => "Done: " + Title;
    }

    /// <summary>A task offered in the editor's "Waits for" list.</summary>
    internal sealed class TaskChoice
    {
        public string Id { get; set; } = "";
        public string Title { get; set; } = "";

        public override string ToString() => Title;
    }

    /// <summary>A value with a label, for combo boxes (times, time zones).</summary>
    internal sealed class Choice<T>
    {
        public Choice(T value, string label)
        {
            Value = value;
            Label = label;
        }

        public T Value { get; }
        public string Label { get; }

        public override string ToString() => Label;
    }
}
