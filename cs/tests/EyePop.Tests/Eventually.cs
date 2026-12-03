using System.Text.Json.Nodes;

namespace EyePop.Tests;

internal static class Eventually
{
    public static async Task True(Func<bool> condition)
    {
        var until = DateTime.UtcNow.AddSeconds(5);
        while (!condition())
        {
            if (DateTime.UtcNow > until) throw new TimeoutException("the condition did not become true");
            await Task.Delay(5);
        }
    }

    public static async Task<List<JsonNode>> Sent(FakeSocket socket, int count)
    {
        await True(() => socket.SentJson.Count() >= count);
        return socket.SentJson.ToList();
    }

    /// <summary>For asserting that something does not happen: lets every runnable task run first.</summary>
    public static async Task Settle()
    {
        for (var i = 0; i < 20; i++) await Task.Delay(5);
    }
}
