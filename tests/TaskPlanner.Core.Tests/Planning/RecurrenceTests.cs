using System;
using System.Linq;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using TaskPlanner.Core.Planning;

namespace TaskPlanner.Core.Tests.Planning
{
    [TestClass]
    public class RecurrenceTests
    {
        private static readonly DayOfWeek[] Work = { DayOfWeek.Monday, DayOfWeek.Tuesday, DayOfWeek.Wednesday, DayOfWeek.Thursday, DayOfWeek.Friday };
        private static DateTime D(int y, int m, int d) => new DateTime(y, m, d);

        [TestMethod]
        public void Daily_FallsOnWorkDaysOnly()
        {
            var r = new RecurrenceRule { Kind = RecurrenceKind.Daily, StartDate = D(2026, 12, 4) };
            var dates = Recurrence.Between(r, D(2026, 12, 4), D(2026, 12, 10), Work);
            CollectionAssert.AreEqual(new[] { D(2026, 12, 4), D(2026, 12, 7), D(2026, 12, 8), D(2026, 12, 9), D(2026, 12, 10) }, dates.ToArray());
        }

        [TestMethod]
        public void Weekly_ChosenDays()
        {
            var r = new RecurrenceRule { Kind = RecurrenceKind.Weekly, Days = { DayOfWeek.Monday, DayOfWeek.Thursday }, StartDate = D(2026, 12, 1) };
            CollectionAssert.AreEqual(new[] { D(2026, 12, 3), D(2026, 12, 7), D(2026, 12, 10) }, Recurrence.Next(r, D(2026, 12, 1), 3, Work).ToArray());
        }

        [TestMethod]
        public void MonthlyByDate_ShortMonthUsesLastDay()
        {
            var r = new RecurrenceRule { Kind = RecurrenceKind.MonthlyByDate, DayOfMonth = 31, StartDate = D(2027, 1, 1) };
            CollectionAssert.AreEqual(new[] { D(2027, 1, 31), D(2027, 2, 28), D(2027, 3, 31), D(2027, 4, 30) }, Recurrence.Next(r, D(2027, 1, 1), 4, Work).ToArray());
        }

        [TestMethod]
        public void MonthlyByDate_LeapYear()
        {
            var r = new RecurrenceRule { Kind = RecurrenceKind.MonthlyByDate, DayOfMonth = 30, StartDate = D(2028, 2, 1) };
            Assert.AreEqual(D(2028, 2, 29), Recurrence.Next(r, D(2028, 2, 1), 1, Work)[0]);
        }

        [TestMethod]
        public void MonthlyByPattern_FirstMonday()
        {
            var r = new RecurrenceRule { Kind = RecurrenceKind.MonthlyByPattern, WeekOfMonth = 1, PatternDay = DayOfWeek.Monday, StartDate = D(2026, 12, 1) };
            CollectionAssert.AreEqual(new[] { D(2026, 12, 7), D(2027, 1, 4), D(2027, 2, 1) }, Recurrence.Next(r, D(2026, 12, 1), 3, Work).ToArray());
        }

        [TestMethod]
        public void MonthlyByPattern_LastFriday()
        {
            var r = new RecurrenceRule { Kind = RecurrenceKind.MonthlyByPattern, WeekOfMonth = Recurrence.LastWeek, PatternDay = DayOfWeek.Friday, StartDate = D(2026, 12, 1) };
            CollectionAssert.AreEqual(new[] { D(2026, 12, 25), D(2027, 1, 29), D(2027, 2, 26) }, Recurrence.Next(r, D(2026, 12, 1), 3, Work).ToArray());
        }

        [TestMethod]
        public void MonthlyByPattern_FourthWeekdayExistsEveryMonth_NoFifthOption()
        {
            var r = new RecurrenceRule { Kind = RecurrenceKind.MonthlyByPattern, WeekOfMonth = 4, PatternDay = DayOfWeek.Wednesday, StartDate = D(2027, 1, 1) };
            Assert.AreEqual(12, Recurrence.Between(r, D(2027, 1, 1), D(2027, 12, 31), Work).Count);
        }

        [TestMethod]
        public void MonthlyLastDay()
        {
            var r = new RecurrenceRule { Kind = RecurrenceKind.MonthlyLastDay, StartDate = D(2027, 1, 1) };
            CollectionAssert.AreEqual(new[] { D(2027, 1, 31), D(2027, 2, 28) }, Recurrence.Next(r, D(2027, 1, 1), 2, Work).ToArray());
        }

        [TestMethod]
        public void StartAndEndDatesBoundTheSeries()
        {
            var r = new RecurrenceRule { Kind = RecurrenceKind.Daily, StartDate = D(2026, 12, 8), EndDate = D(2026, 12, 9) };
            CollectionAssert.AreEqual(new[] { D(2026, 12, 8), D(2026, 12, 9) }, Recurrence.Between(r, D(2026, 12, 1), D(2026, 12, 31), Work).ToArray());
        }

        [TestMethod]
        public void DaylightSavingDays_KeepTheirDates()
        {
            // US changes: 2027-03-14 and 2027-11-07 (Sundays). Dates are local, so a Sunday series stays on Sunday.
            var r = new RecurrenceRule { Kind = RecurrenceKind.Weekly, Days = { DayOfWeek.Sunday }, StartDate = D(2027, 3, 7) };
            CollectionAssert.AreEqual(new[] { D(2027, 3, 7), D(2027, 3, 14), D(2027, 3, 21) }, Recurrence.Next(r, D(2027, 3, 7), 3, Work).ToArray());
        }

        [TestMethod]
        public void Validate_RefusesBadRules()
        {
            Assert.IsNotNull(Recurrence.Validate(new RecurrenceRule { Kind = RecurrenceKind.Weekly, StartDate = D(2026, 12, 1) }, Work));
            Assert.IsNotNull(Recurrence.Validate(new RecurrenceRule { Kind = RecurrenceKind.MonthlyByDate, DayOfMonth = 32 }, Work));
            Assert.IsNotNull(Recurrence.Validate(new RecurrenceRule { Kind = RecurrenceKind.MonthlyByPattern, WeekOfMonth = 6 }, Work));
            Assert.IsNotNull(Recurrence.Validate(new RecurrenceRule { Kind = RecurrenceKind.Daily, StartDate = D(2026, 12, 2), EndDate = D(2026, 12, 1) }, Work));
            Assert.IsNotNull(Recurrence.Validate(new RecurrenceRule { Kind = RecurrenceKind.Daily }, Array.Empty<DayOfWeek>()));
            Assert.IsNull(Recurrence.Validate(new RecurrenceRule { Kind = RecurrenceKind.Daily }, Work));
        }

        [TestMethod]
        public void Describe_PlainSentences()
        {
            Assert.AreEqual("Every work day", Recurrence.Describe(new RecurrenceRule { Kind = RecurrenceKind.Daily }));
            Assert.AreEqual("Every week on Monday, Wednesday and Friday", Recurrence.Describe(new RecurrenceRule { Kind = RecurrenceKind.Weekly, Days = { DayOfWeek.Friday, DayOfWeek.Monday, DayOfWeek.Wednesday } }));
            Assert.AreEqual("Every month on the 2nd", Recurrence.Describe(new RecurrenceRule { Kind = RecurrenceKind.MonthlyByDate, DayOfMonth = 2 }));
            Assert.AreEqual("Every month on the 31st (or the last day of a shorter month)", Recurrence.Describe(new RecurrenceRule { Kind = RecurrenceKind.MonthlyByDate, DayOfMonth = 31 }));
            Assert.AreEqual("Every month on the last Friday, at 9:30 a.m. if free", Recurrence.Describe(new RecurrenceRule { Kind = RecurrenceKind.MonthlyByPattern, WeekOfMonth = 5, PatternDay = DayOfWeek.Friday, PreferredStartMinutes = 570 }));
            Assert.AreEqual("Every month on the 11th", Recurrence.Describe(new RecurrenceRule { Kind = RecurrenceKind.MonthlyByDate, DayOfMonth = 11 }));
        }
    }
}
