using MC1.Core.Models;
using MC1.Core.Services;
using MC1.Windows.ViewModels;

internal static class ChatInspectorChecks
{
    // Uses the performance fixture's isolated profile and verified local copies. No HTTP or radio.
    public static void Run(MeshApp app, ConversationViewModel chat)
    {
        var foreground = app.Messages.AppIsForeground;
        app.Messages.AppIsForeground = true;
        app.Settings.Update(s => { s.BeaconRegion = ""; s.RxLogEnabled = true; });
        var message = chat.Messages.Single();
        CheckBeaconFeed(message, app.Db.GetBeaconChatLocal(message.Record!)!);
        chat.Activate(true);
        try
        {
            app.Settings.Update(s => { s.ChatFontSize = 16; s.CompactLayout = true; s.BubbleSpacing = 8; });
            Check(chat.ChatFontSize == 16 && chat.BubbleMargin.Bottom == 4, "Apply chat settings in place");
            chat.AdvancedMode = true;
            Check(app.Settings.Current.AdvancedMode, "Radio details switch persists");
            chat.RevealMessage(message.Id);
            Check(chat.SearchMatch == message && message.IsHighlighted, "Search highlights the existing message");
            chat.OpenReceptionCommand.ExecuteAsync(message).GetAwaiter().GetResult();
            Check(chat.InspectedMessage == message && chat.SearchMatch == null &&
                chat.Reception is { LocalCount: 2, Timeline.Count: 2 }, "Both local receptions in the packet panel");
            chat.CloseInspectionCommand.Execute(null);
            Check(!chat.InspectionOpen && !message.IsHighlighted && chat.Reception == null, "Close clears reception selection");

            var outgoing = new MessageRecord
            {
                RadioId = message.Record!.RadioId, ChannelIndex = message.Record.ChannelIndex, Text = "Echo test",
                SenderName = "Test", Direction = (int)MessageDirection.Outgoing, Status = (int)MessageStatus.Sent,
                Timestamp = 1700001000, SortDate = 1700001000000, IsRead = true
            };
            app.Db.SaveMessage(outgoing);
            chat.LoadMessages();
            var echo = chat.Messages.Single(m => m.Id == outgoing.Id);
            chat.OpenReceptionCommand.ExecuteAsync(echo).GetAwaiter().GetResult();
            Check(chat.InspectionOpen && echo.ReceptionBadge.Label == "No echo" && chat.Reception == null,
                "A send without a verified echo never creates a route");
            app.Db.DeleteMessage(outgoing.Id);
            chat.LoadMessages();
            Check(!chat.InspectionOpen, "Deleting the inspected message clears its panel");
        }
        finally
        {
            chat.Deactivate();
            app.Messages.AppIsForeground = foreground;
        }
    }

    public static void Excluded(MeshApp app, ConversationViewModel chat)
    {
        var foreground = app.Messages.AppIsForeground;
        app.Messages.AppIsForeground = true;
        chat.Activate(true);
        try
        {
            chat.OpenReceptionCommand.ExecuteAsync(chat.Messages.Single()).GetAwaiter().GetResult();
            Check(!chat.InspectionOpen && !chat.BeaconBusy, "Custom-key hashtag cannot open an inspector");
        }
        finally
        {
            chat.Deactivate();
            app.Messages.AppIsForeground = foreground;
        }
    }

    private static void Check(bool value, string message)
    {
        if (!value) throw new InvalidOperationException(message);
    }

    private static void CheckBeaconFeed(MessageItemViewModel message, BeaconChatLocal local)
    {
        using var handler = new Reports(local.PacketHash);
        using var client = new HttpClient(handler);
        var feed = new BeaconChatFeed(new BeaconService("YKF", client));
        var inspector = new MessageReceptionViewModel(message, local, null, feed.Service);
        inspector.LoadAsync(default).GetAwaiter().GetResult();
        Check(inspector.Status == "Checking Beacon…" && inspector.LocalCount == 2,
            "A restored packet with no index must not claim no match");
        feed.RefreshAsync(false, default).GetAwaiter().GetResult();
        var now = DateTimeOffset.UtcNow;
        inspector.UpdateIndexNotice(feed.Notice(local, false, now));
        Check(inspector.Status == "No match in YKF", "An old capture with an empty index is a confirmed miss");
        var fresh = local with { Receptions = [local.Receptions[0] with { ReceivedAt = now.AddSeconds(-2) }] };
        Check(feed.Notice(fresh, false, now) == "Checking Beacon…" &&
              feed.Delay([fresh], now) > TimeSpan.FromSeconds(5) &&
              feed.Delay([fresh], DateTimeOffset.UtcNow.AddSeconds(7)) <= TimeSpan.Zero,
            "New RX data coalesces into a prompt follow-up despite a warm index");
        handler.Heard = now.AddSeconds(-18);
        fresh = fresh with { Receptions = [fresh.Receptions[0] with { ReceivedAt = handler.Heard }] };
        feed.RefreshAsync(false, default).GetAwaiter().GetResult();
        Check(feed.FindSummary(fresh)?.ObserverCount == 7 && feed.FindSummary(local) == null,
            "A delayed summary matches only with nearby authenticated evidence");
        var summary = feed.FindSummary(fresh)!;
        var report = new BeaconPacket(summary.PacketHash, "",
            [new BeaconReception("observer", "Station", "YKF", handler.Heard, null, null, 1, "", [])]);
        feed.RememberPacket(summary, fresh.ChannelHash, report);
        var warm = new MessageReceptionViewModel(message, fresh, summary, feed.Service);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        bool early = false;
        warm.LoadAsync(timeout.Token, feed, report, () =>
        {
            early = warm.Busy && warm.HasBeacon && warm.Timeline.Count == 2;
            handler.Locations.TrySetResult(new HttpResponseMessage { Content = new StringContent("""{"items":[]}""") });
        }).GetAwaiter().GetResult();
        Check(early && !warm.Busy && !timeout.IsCancellationRequested,
            "A cached timeline is readable while observer coordinates are still pending");
        Check(feed.RecentPacket(summary, fresh.ChannelHash) == report &&
              feed.RecentPacket(summary with { ObserverCount = 8 }, fresh.ChannelHash) == null &&
              feed.RecentPacket(summary, (byte)(fresh.ChannelHash ^ 1)) == null &&
              new BeaconChatFeed(new BeaconService("YYZ", client)).RecentPacket(summary, fresh.ChannelHash) == null,
            "Restoring a packet requires the same regional feed, channel and unchanged Beacon summary");
        Check(feed.Delay([fresh], DateTimeOffset.UtcNow) > TimeSpan.FromSeconds(80),
            "A settled match returns to ordinary cadence");
        feed.RefreshAsync(false, default).GetAwaiter().GetResult();
        Check(feed.FindSummary(fresh)?.ObserverCount == 7 && feed.Notice(fresh, true, now) == "Cached Beacon reports" &&
              feed.Notice(local, false, now) == "Beacon unavailable" &&
              feed.Delay([fresh], DateTimeOffset.UtcNow) > TimeSpan.FromSeconds(80),
            "Rate limits keep prior matches, mark failures and stop rapid retries");
        feed.RefreshAsync(true, default).GetAwaiter().GetResult();
        Check(feed.RecentPacket(summary, fresh.ChannelHash) == null, "Explicit refresh discards saved packet details");
    }

    private sealed class Reports(string hash) : HttpMessageHandler
    {
        internal DateTimeOffset Heard;
        internal readonly TaskCompletionSource<HttpResponseMessage> Locations = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _count;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            if (request.RequestUri!.Query.Contains("iatas=YKF")) return Locations.Task.WaitAsync(ct);
            Check(request.RequestUri!.Query.Contains("iata=YKF&payloadType=5") &&
                  !request.RequestUri.Query.Contains(hash), "Refresh only the regional index");
            var ms = Heard.ToUnixTimeMilliseconds();
            return Task.FromResult(++_count switch
            {
                1 => new HttpResponseMessage { Content = new StringContent("""{"items":[]}""") },
                2 => new HttpResponseMessage { Content = new StringContent($$"""
                    {"items":[{"packetHash":"{{hash}}","payloadType":5,"observationCount":7,
                               "firstHeardAt":{{ms}},"lastHeardAt":{{ms}}}]}
                    """) },
                _ => new HttpResponseMessage(System.Net.HttpStatusCode.TooManyRequests)
            });
        }
    }
}
