using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using TaskPlanner.Core.Calendar;
using TaskPlanner.Core.Views;

namespace TaskPlanner.App.Ui
{
    /// <summary>
    /// Draws the Week screen (mockup "Week"): a time gutter, one column per day, an all-day strip, items in lanes and the
    /// red "now" line. Positions come from <see cref="WeekView"/> in Core; this class only draws. Colours are TP.* keys.
    /// </summary>
    internal static class WeekGrid
    {
        private const double PxPerHour = 56;

        public static UIElement Build(WeekModel model, PlannerSnapshot s, Action<string> openTask)
        {
            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(64) });
            foreach (var _ in model.Days)
            {
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star), MinWidth = 60 });
            }

            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var hours = Math.Max(1, model.LastHour - model.FirstHour);
            var bodyHeight = hours * PxPerHour;
            grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(bodyHeight + 1) });

            // Time gutter.
            var gutter = new Canvas { Height = bodyHeight };
            var twelveHour = s.Culture.DateTimeFormat.ShortTimePattern.IndexOf('t') >= 0 && !string.IsNullOrEmpty(s.Culture.DateTimeFormat.AMDesignator);
            for (var h = model.FirstHour; h <= model.LastHour; h++)
            {
                var label = new TextBlock { Text = new DateTime(2000, 1, 1).AddHours(h % 24).ToString(twelveHour ? "h tt" : "HH:mm", s.Culture), FontSize = 12, Width = 56, TextAlignment = TextAlignment.Right };
                label.SetResourceReference(TextBlock.ForegroundProperty, "TP.Text2");
                Canvas.SetTop(label, (h - model.FirstHour) * PxPerHour - 8);
                gutter.Children.Add(label);
            }

            Grid.SetRow(gutter, 2);
            grid.Children.Add(gutter);

            for (var i = 0; i < model.Days.Count; i++)
            {
                var day = model.Days[i];
                var column = i + 1;

                var header = new TextBlock
                {
                    Text = day.Date.ToString("ddd d", s.Culture) + (day.IsToday ? " · today" : day.IsPast ? " · past" : string.Empty),
                    FontWeight = day.IsToday ? FontWeights.SemiBold : FontWeights.Normal,
                    Margin = new Thickness(6, 0, 4, 6),
                    TextTrimming = TextTrimming.CharacterEllipsis,
                };
                header.SetResourceReference(TextBlock.ForegroundProperty, day.IsToday ? "TP.Tinttext" : "TP.Text");
                Grid.SetColumn(header, column);
                grid.Children.Add(header);

                var strip = new StackPanel { Margin = new Thickness(2, 0, 2, 4) };
                foreach (var a in day.AllDay)
                {
                    strip.Children.Add(AllDayChip(a, s));
                }

                Grid.SetColumn(strip, column);
                Grid.SetRow(strip, 1);
                grid.Children.Add(strip);

                var canvas = DayCanvas(day, model, s, bodyHeight, openTask);
                Grid.SetColumn(canvas, column);
                Grid.SetRow(canvas, 2);
                grid.Children.Add(canvas);
            }

            return grid;
        }

        private static Border AllDayChip(WeekAllDay a, PlannerSnapshot s)
        {
            var title = s.MeetingTitles.TryGetValue(a.EventId, out var t) && !string.IsNullOrWhiteSpace(t) ? t : FreeBusy.Label(a.Status);
            var text = (a.IsCancelled ? "Canceled · " : string.Empty) + title + " · all day";
            var chip = new Border { CornerRadius = new CornerRadius(4), BorderThickness = new Thickness(1), Padding = new Thickness(6, 2, 6, 2), Margin = new Thickness(0, 0, 0, 2), ToolTip = text };
            Paint(chip, a.IsCancelled ? "free" : Kind(a.Status), out var fg, out _);
            chip.Child = Text(text, fg, FontWeights.SemiBold, 12);
            AutomationProperties.SetName(chip, text);
            return chip;
        }

        private static Canvas DayCanvas(WeekDay day, WeekModel model, PlannerSnapshot s, double bodyHeight, Action<string> openTask)
        {
            var canvas = new Canvas { Height = bodyHeight, ClipToBounds = true, Margin = new Thickness(1, 0, 1, 0) };
            canvas.SetResourceReference(Panel.BackgroundProperty, day.IsToday ? "TP.Todaycol" : day.IsPast || !day.IsRead ? "TP.Bg" : "TP.Surface");

            var lines = new List<Rectangle>();
            for (var h = 0; h <= model.LastHour - model.FirstHour; h++)
            {
                var line = new Rectangle { Height = 1 };
                line.SetResourceReference(Shape.FillProperty, "TP.Rule");
                Canvas.SetTop(line, h * PxPerHour);
                canvas.Children.Add(line);
                lines.Add(line);
            }

            if (!day.IsRead)
            {
                // Meetings on this day were not read, so it must not look free. Any task blocks shown are the app's own plan.
                var note = Text(day.IsPast ? "Past days are not read." : "Not read yet: outside the planning window.", "TP.Text2", FontWeights.Normal, 12);
                note.Margin = new Thickness(6, 6, 6, 0);
                note.TextWrapping = TextWrapping.Wrap;
                canvas.Children.Add(note);
                canvas.SizeChanged += (o, e) => note.Width = Math.Max(0, e.NewSize.Width - 12);
            }

            var placed = new List<(Border Box, WeekItem Item)>();
            foreach (var item in day.Items)
            {
                var top = ((item.StartLocal - day.Date).TotalMinutes - model.FirstHour * 60) * PxPerHour / 60;
                var height = Math.Max(20, (item.EndLocal - item.StartLocal).TotalMinutes * PxPerHour / 60 - 2);
                var box = ItemBox(item, s, height, openTask);
                Canvas.SetTop(box, top + 1);
                canvas.Children.Add(box);
                placed.Add((box, item));
            }

            Rectangle? now = null;
            if (day.IsToday)
            {
                var minute = (model.NowLocal - day.Date).TotalMinutes - model.FirstHour * 60;
                if (minute >= 0 && minute <= (model.LastHour - model.FirstHour) * 60)
                {
                    now = new Rectangle { Height = 2 };
                    now.SetResourceReference(Shape.FillProperty, "TP.Now");
                    Canvas.SetTop(now, minute * PxPerHour / 60 - 1);
                    canvas.Children.Add(now);
                    AutomationProperties.SetName(now, "Now");
                }
            }

            canvas.SizeChanged += (o, e) =>
            {
                var width = e.NewSize.Width;
                foreach (var line in lines)
                {
                    line.Width = width;
                }

                if (now != null)
                {
                    now.Width = width;
                }

                foreach (var (box, item) in placed)
                {
                    var lane = width / Math.Max(1, item.Lanes);
                    Canvas.SetLeft(box, item.Lane * lane + 2);
                    box.Width = Math.Max(10, lane - 4);
                }
            };
            return canvas;
        }

        private static Border ItemBox(WeekItem item, PlannerSnapshot s, double height, Action<string> openTask)
        {
            string title;
            string sub;
            string kind;
            if (item.Kind == WeekItemKind.Block)
            {
                var status = item.TaskId == null ? null : s.StatusOf(item.TaskId);
                title = s.TaskTitle(item.TaskId ?? string.Empty);
                sub = item.BlockNumber + " of " + item.BlockCount + (status?.AtRisk == true ? " · at risk" : string.Empty);
                kind = "block";
            }
            else
            {
                var hasTitle = item.EventId != null && s.MeetingTitles.TryGetValue(item.EventId, out var t) && !string.IsNullOrWhiteSpace(t);
                title = (item.IsCancelled ? "Canceled · " : string.Empty) + (hasTitle ? s.MeetingTitles[item.EventId!] : FreeBusy.Label(item.Status));
                sub = AgendaBuilder.FormatTimeRange(item.StartLocal, item.EndLocal, s.Culture);
                kind = item.IsCancelled ? "free" : Kind(item.Status);
            }

            var time = AgendaBuilder.FormatTimeRange(item.StartLocal, item.EndLocal, s.Culture);
            var box = new Border
            {
                Height = height,
                CornerRadius = new CornerRadius(4),
                BorderThickness = new Thickness(kind == "block" ? 3 : 1, 1, 1, 1),
                Padding = new Thickness(6, 2, 4, 2),
                Opacity = item.IsPast ? 0.6 : 1,
                ToolTip = title + "\n" + (item.Kind == WeekItemKind.Block ? time + " · block " + sub : sub),
            };
            Paint(box, kind, out var fg, out var fg2);
            var panel = new StackPanel();
            panel.Children.Add(Text(title, fg, FontWeights.SemiBold, 12));
            if (height >= 34)
            {
                panel.Children.Add(Text(sub, fg2, FontWeights.Normal, 12));
            }

            box.Child = panel;
            AutomationProperties.SetName(box, title + ", " + time);
            if (item.Kind == WeekItemKind.Block && item.TaskId != null)
            {
                box.Cursor = Cursors.Hand;
                var id = item.TaskId;
                box.MouseLeftButtonUp += (o, e) => openTask(id);
            }

            return box;
        }

        private static string Kind(FreeBusyStatus status) =>
            status == FreeBusyStatus.OutOfOffice ? "oof" : FreeBusy.BlocksTime(status) ? "busy" : "free";

        private static void Paint(Border box, string kind, out string fg, out string fg2)
        {
            string bg;
            string border;
            switch (kind)
            {
                case "block":
                    bg = "TP.Tint";
                    border = "TP.Tintborder";
                    fg = "TP.Tinttext";
                    fg2 = "TP.Tinttext2";
                    break;
                case "oof":
                    bg = "TP.Oofbg";
                    border = "TP.Oofborder";
                    fg = "TP.Ooftext";
                    fg2 = "TP.Ooftext";
                    break;
                case "free":
                    bg = "TP.Surface";
                    border = "TP.Freelegend";
                    fg = "TP.Text2";
                    fg2 = "TP.Text2";
                    break;
                default:
                    bg = "TP.Busybg";
                    border = "TP.Legendbusy";
                    fg = "TP.Text";
                    fg2 = "TP.Busytext2";
                    break;
            }

            box.SetResourceReference(Border.BackgroundProperty, bg);
            box.SetResourceReference(Border.BorderBrushProperty, border);
        }

        private static TextBlock Text(string text, string brushKey, FontWeight weight, double size)
        {
            var block = new TextBlock { Text = text, FontWeight = weight, FontSize = size, TextTrimming = TextTrimming.CharacterEllipsis };
            block.SetResourceReference(TextBlock.ForegroundProperty, brushKey);
            return block;
        }
    }
}
