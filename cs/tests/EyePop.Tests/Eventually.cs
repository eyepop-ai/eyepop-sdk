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

    /// <summary>Only for a negative with no event to wait on first: lets every runnable task run, so the forbidden action had its chance. Say at the call what cannot be observed.</summary>
    public static async Task Settle()
    {
        for (var i = 0; i < 20; i++) await Task.Delay(5);
    }
}
