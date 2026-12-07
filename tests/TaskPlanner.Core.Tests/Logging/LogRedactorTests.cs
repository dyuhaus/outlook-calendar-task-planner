using TaskPlanner.Core.Logging;
using TaskPlanner.Core.Tests.Support;

namespace TaskPlanner.Core.Tests.Logging;

[TestClass]
public class LogRedactorTests
{
    [TestMethod]
    public void Removes_jwt_shaped_tokens() => Assert.IsFalse(LogRedactor.Redact("token " + Fake.AccessToken + " end").Contains("eyJ"));

    [TestMethod]
    public void Removes_bearer_values()
    {
        var r = LogRedactor.Redact("Authorization: Bearer abc.def-ghi_123");
        Assert.IsFalse(r.Contains("abc.def-ghi_123"), r);
    }

    [TestMethod]
    public void Removes_refresh_tokens_and_secret_query_values()
    {
        var r = LogRedactor.Redact("rt=" + Fake.RefreshToken + " url?code=SplxlOBeZQQYbYS6WxSbIA&refresh_token=abc123&client_secret=s3cr3t");
        Assert.IsFalse(r.Contains("AXoAfakeRefreshToken"), r);
        Assert.IsFalse(r.Contains("SplxlOBeZQQYbYS6WxSbIA"), r);
        Assert.IsFalse(r.Contains("abc123"), r);
        Assert.IsFalse(r.Contains("s3cr3t"), r);
    }

    [TestMethod]
    public void Removes_email_addresses() => Assert.IsFalse(LogRedactor.Redact("user Jane.Doe+cal@example.org signed in").Contains("example.org"));

    [TestMethod]
    public void Removes_registered_values_case_insensitively()
    {
        var r = LogRedactor.Redact("task 'prepare q4 BOARD deck' moved", new[] { "Prepare Q4 Board Deck" });
        Assert.IsFalse(r.Contains("board", StringComparison.OrdinalIgnoreCase), r);
        Assert.IsTrue(r.Contains(LogRedactor.Mask));
    }

    [TestMethod]
    public void Short_registered_values_are_removed_as_whole_words_only()
    {
        var r = LogRedactor.Redact("HR review in THREAD", new[] { "HR" });
        Assert.IsFalse(r.StartsWith("HR"), r);
        Assert.IsTrue(r.Contains("THREAD"), r);
    }

    [TestMethod]
    public void Long_opaque_blobs_are_removed_but_graph_event_ids_are_kept()
    {
        var eventId = "AAkALgAAAAAAHYQDEapmEc2byACqAC-EWg0AFakeEventIdForTests" + new string('A', 96) + "AAA=";
        Assert.IsTrue(LogRedactor.Redact("id=" + eventId).Contains(eventId));
        var blob = new string('Q', 600);
        Assert.IsFalse(LogRedactor.Redact("x " + blob).Contains(blob));
    }

    [TestMethod]
    public void Null_becomes_empty() => Assert.AreEqual("", LogRedactor.Redact(null));
}
