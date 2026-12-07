using TaskPlanner.Core.Tests.Support;
using TaskPlanner.Infrastructure.Graph;

namespace TaskPlanner.Core.Tests.Graph;

/// <summary>v0.1 (M0) makes no calendar writes of any kind: the HTTP pipeline refuses every method but GET.</summary>
[TestClass]
public class ReadOnlyGuardTests
{
    [TestMethod]
    [DataRow("POST")]
    [DataRow("PATCH")]
    [DataRow("PUT")]
    [DataRow("DELETE")]
    public async Task Write_methods_never_reach_the_network(string method)
    {
        var graph = new FakeGraph((_, _) => GraphJson.Ok("{}"));
        var log = new MemoryLog();
        using var client = new HttpClient(new ReadOnlyGuardHandler(graph, log));
        var request = new HttpRequestMessage(new HttpMethod(method), "https://graph.microsoft.com/v1.0/me/calendar/events");

        await Assert.ThrowsExactlyAsync<WriteBlockedException>(() => client.SendAsync(request));

        Assert.AreEqual(0, graph.Requests.Count);
        Assert.IsTrue(log.Lines.Any(l => l.Contains("safety.refused") && l.Contains("M0-read-only")), string.Join("\n", log.Lines));
    }

    [TestMethod]
    public async Task Get_passes_through()
    {
        var graph = new FakeGraph((_, _) => GraphJson.Ok("{}"));
        using var client = new HttpClient(new ReadOnlyGuardHandler(graph, new MemoryLog()));
        using var response = await client.GetAsync("https://graph.microsoft.com/v1.0/me/calendar");
        Assert.AreEqual(1, graph.Requests.Count);
    }
}
