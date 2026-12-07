using TaskPlanner.Core.Planning;
using TaskPlanner.Core.Safety;
using TaskPlanner.Core.Tests.Support;

namespace TaskPlanner.Core.Tests.Safety;

[TestClass]
public class ReconcilerTests
{
    private static readonly DateTime Now = Utc.At(2026, 11, 18, 19); // 2:00 p.m. New York

    private static PlannedBlock P(string id, int hour) => new() { BlockId = id, TaskId = "t", StartUtc = Utc.At(2026, 11, 18, hour), EndUtc = Utc.At(2026, 11, 18, hour + 1) };

    private static BookedBlock K(string id, int hour, bool released = false) =>
        new() { BlockId = id, TaskId = "t", EventId = "ev-" + id, StartUtc = Utc.At(2026, 11, 18, hour), EndUtc = Utc.At(2026, 11, 18, hour + 1), Released = released };

    [TestMethod]
    public void New_future_blocks_become_creates_and_past_ones_nothing()
    {
        var intents = Reconciler.Diff(new[] { P("past", 15), P("new", 20) }, Array.Empty<BookedBlock>(), Now);
        Assert.AreEqual(1, intents.Count);
        Assert.AreEqual(WriteKind.Create, intents[0].Kind);
        Assert.AreEqual("new", intents[0].BlockId);
    }

    [TestMethod]
    public void A_booked_block_with_new_times_is_moved_and_an_unchanged_one_left_alone()
    {
        var intents = Reconciler.Diff(new[] { P("a", 21), P("b", 22) }, new[] { K("a", 20), K("b", 22) }, Now);
        var move = intents.Single();
        Assert.AreEqual(WriteKind.Move, move.Kind);
        Assert.AreEqual("ev-a", move.EventId);
        Assert.AreEqual(Utc.At(2026, 11, 18, 21), move.StartUtc);
    }

    [TestMethod]
    public void A_booked_block_no_longer_planned_is_deleted()
    {
        var intents = Reconciler.Diff(Array.Empty<PlannedBlock>(), new[] { K("gone", 21) }, Now);
        Assert.AreEqual(WriteKind.Delete, intents.Single().Kind);
        Assert.AreEqual("ev-gone", intents.Single().EventId);
    }

    [TestMethod]
    public void C7_booked_blocks_that_have_started_and_released_blocks_are_never_targeted()
    {
        var intents = Reconciler.Diff(new[] { P("started", 20) }, new[] { K("started", 18), K("released", 21, released: true), K("pastgone", 17) }, Now);
        Assert.AreEqual(0, intents.Count, string.Join(",", intents.Select(i => i.Kind + ":" + i.BlockId)));
    }

    [TestMethod]
    public void Ownership_tag_values_carry_the_block_id_and_a_schema_version()
    {
        Assert.AreEqual("v1|blk-1", OwnershipTagValue.For("blk-1"));
        Assert.AreEqual("blk-1", OwnershipTagValue.BlockIdOf("v1|blk-1"));
        Assert.IsNull(OwnershipTagValue.BlockIdOf("v9|blk-1"));
        Assert.IsNull(OwnershipTagValue.BlockIdOf(null));
        Assert.IsNull(OwnershipTagValue.BlockIdOf("blk-1"));
    }
}
