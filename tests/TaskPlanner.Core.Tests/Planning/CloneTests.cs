using System.Reflection;
using TaskPlanner.Core.Planning;
using TaskPlanner.Core.Safety;

namespace TaskPlanner.Core.Tests.Planning;

/// <summary>
/// Gate 4 run of v1.0.0, 2026-12-07: the sync's copy of each task left out the lunch time, so lunch was planned as an
/// ordinary task in the first free slot. Every copy now goes through Clone, and these tests fail when a new property is
/// not copied.
/// </summary>
[TestClass]
public class CloneTests
{
    [TestMethod]
    public void TaskItem_Clone_copies_every_property()
        => AssertEveryPropertyCopied(Filled<TaskItem>(), t => t.Clone());

    [TestMethod]
    public void BookedBlock_Clone_copies_every_property()
        => AssertEveryPropertyCopied(Filled<BookedBlock>(), b => b.Clone());

    [TestMethod]
    public void RecurrenceRule_Clone_copies_every_property()
        => AssertEveryPropertyCopied(Filled<RecurrenceRule>(), r => r.Clone());

    [TestMethod]
    public void TaskItem_Clone_does_not_share_lists_or_rules()
    {
        var t = Filled<TaskItem>();
        var c = t.Clone();
        Assert.AreNotSame(t.WaitsFor, c.WaitsFor);
        Assert.AreNotSame(t.Recurrence, c.Recurrence);
    }

    private static T Filled<T>() where T : new()
    {
        var o = new T();
        var n = 0;
        foreach (var p in typeof(T).GetProperties(BindingFlags.Public | BindingFlags.Instance).Where(p => p.CanWrite))
        {
            n++;
            var type = Nullable.GetUnderlyingType(p.PropertyType) ?? p.PropertyType;
            object value = type == typeof(string) ? "v" + n
                : type == typeof(int) ? 100 + n
                : type == typeof(bool) ? true
                : type == typeof(DateTime) ? new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc).AddHours(n)
                : type.IsEnum ? Enum.GetValues(type).Cast<object>().Last()
                : type == typeof(List<string>) ? new List<string> { "w" + n }
                : type == typeof(List<DayOfWeek>) ? new List<DayOfWeek> { DayOfWeek.Tuesday, DayOfWeek.Friday }
                : type == typeof(RecurrenceRule) ? new RecurrenceRule { Kind = RecurrenceKind.Weekly, Days = new List<DayOfWeek> { DayOfWeek.Monday }, StartDate = new DateTime(2026, 1, 5) }
                : throw new AssertFailedException("CloneTests: add a value for " + p.Name + " (" + type.Name + ")");
            p.SetValue(o, value);
        }

        return o;
    }

    private static void AssertEveryPropertyCopied<T>(T source, Func<T, T> clone)
    {
        var copy = clone(source)!;
        foreach (var p in typeof(T).GetProperties(BindingFlags.Public | BindingFlags.Instance).Where(p => p.CanWrite))
        {
            var a = p.GetValue(source);
            var b = p.GetValue(copy);
            if (a is System.Collections.IEnumerable ea && a is not string)
            {
                CollectionAssert.AreEqual(ea.Cast<object>().ToList(), ((System.Collections.IEnumerable)b!).Cast<object>().ToList(), p.Name);
            }
            else if (a is RecurrenceRule ra)
            {
                Assert.AreEqual(Recurrence.Describe(ra), Recurrence.Describe((RecurrenceRule)b!), p.Name);
            }
            else
            {
                Assert.AreEqual(a, b, p.Name + " is not copied");
            }
        }
    }
}
