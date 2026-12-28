using System.Text.Json;
using MC1.Core.Services;
using MC1.Windows.ViewModels;

// Exercise partial publication on the actual dispatcher. A stalled next page
// must neither hide validated reports nor advance the completed index.
internal static class BeaconProgressChecks
{
    private const string Hash = "0011223344556677";
    private sealed class TwoPages(long at) : HttpMessageHandler
    {
        public readonly TaskCompletionSource Next = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _page;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var first = Interlocked.Increment(ref _page) == 1;
            if (!first) await Next.Task.WaitAsync(ct);
            var row = new { packetHash = Hash, payloadType = 5, observationCount = first ? 2 : 5,
                firstHeardAt = at, lastHeardAt = at };
            return new() { Content = new StringContent(JsonSerializer.Serialize(
                new { items = new[] { row }, hasMore = first, nextCursor = at })) };
        }
    }

    internal static void Run(Action<int> pump, Action<bool,string> check)
    {
        var at = DateTimeOffset.UtcNow.AddMinutes(-4);
        var local = new BeaconChatLocal(Hash, [new(at, [], null, null)], 8);
        var other = local with { Receptions = [new(at.AddMinutes(3), [], null, null)] };
        foreach (bool cancel in new[] { false, true })
        {
            using var handler = new TwoPages(at.ToUnixTimeMilliseconds());
            using var client = new HttpClient(handler);
            using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            var feed = new BeaconChatFeed(new BeaconService("YKF", client));
            int updates = 0;
            var loading = feed.RefreshAsync(false, stop.Token, () => updates++);
            void Until(Func<bool> ready)
            {
                var deadline = Environment.TickCount64 + 4000;
                while (!ready() && Environment.TickCount64 < deadline) pump(20);
            }
            Until(() => updates > 0 || loading.IsCompleted);
            check(!loading.IsCompleted && updates == 1 && feed.Fetched == default &&
                feed.FindSummary(local)?.ObserverCount == 2 && feed.FindSummary(other) == null,
                "A valid packet appears before the final page, with hash and time checks");
            if (cancel) stop.Cancel();
            else handler.Next.TrySetResult();
            Until(() => loading.IsCompleted);
            if (cancel)
                check(loading.IsCanceled && feed.FindSummary(local) == null && feed.Fetched == default,
                    "Leaving the channel discards incomplete reports");
            else
                check(loading.IsCompletedSuccessfully && feed.FindSummary(local)?.ObserverCount == 5 &&
                    feed.Fetched != default, "Completed index replaces early counts without double counting");
        }
    }
}
