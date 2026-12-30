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
        Check(inspector.Status == "Outside the recent Beacon window",
            "An old capture cannot be ruled out by the rolling index");
        CheckHistory(message, local);
        CheckQueuedPublic(message, local);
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

    private static void CheckQueuedPublic(MessageItemViewModel message, BeaconChatLocal local)
    {
        var at = DateTimeOffset.UtcNow.AddMinutes(-1);
        var fresh = local with { Receptions = [local.Receptions[0] with { ReceivedAt = at }] };
        using var handler = new Archive(fresh);
        using var client = new HttpClient(handler);
        var feed = new BeaconChatFeed(new BeaconService("YKF", client));
        var candidate = new BeaconQueuedMessage("BADDBADDBADDBADD", fresh.PacketHash, fresh.ChannelHash, at);
        Check(feed.ResolveQueued(candidate) == null && handler.Details == 0,
            "No lookup of a locally reconstructed hash");
        feed.RefreshAsync(false, default).GetAwaiter().GetResult();
        Check(feed.ResolveQueued(candidate with { SentAt = at.AddSeconds(-121) }) == null &&
              feed.ResolveQueued(candidate with { WithSpaceHash = "0000000000000000" }) == null &&
              handler.Details == 0, "Time alone or a different timestamp cannot identify a packet");
        var resolved = feed.ResolveQueued(candidate)!;
        var panel = new MessageReceptionViewModel(message, resolved, feed.FindSummary(resolved), feed.Service);
        panel.LoadAsync(default, feed, null).GetAwaiter().GetResult();
        Check(panel.HasBeacon && panel.LocalCount == 0 && panel.ReceptionSummary.Contains(L.T("Beacon only · No local recording")) &&
            panel.Timeline.Count == 1 && !panel.Timeline[0].Local && panel.CreateReplay().Entries.Count == 1 &&
            handler.Indexes == 1 && handler.Details == 1, "A queued Public replay contains only the Beacon observations");
        var wrong = candidate with { ChannelHash = (byte)(candidate.ChannelHash ^ 1) };
        var different = feed.ResolveQueued(wrong)!;
        var invalid = new MessageReceptionViewModel(message, different, feed.FindSummary(different), feed.Service);
        invalid.LoadAsync(default, feed, null).GetAwaiter().GetResult();
        Check(!invalid.HasBeacon && invalid.Timeline.Count == 0, "Reject detail from a different channel");
    }

    private static void CheckHistory(MessageItemViewModel message, BeaconChatLocal local)
    {
        using var handler = new Archive(local);
        using var client = new HttpClient(handler);
        var feed = new BeaconChatFeed(new BeaconService("YKF", client));
        var time = local.Receptions[0].ReceivedAt;
        BeaconChatLocal At(DateTimeOffset at) => local with { Receptions = [local.Receptions[0] with { ReceivedAt = at }] };
        MessageReceptionViewModel Inspect(BeaconChatLocal capture)
        {
            var panel = new MessageReceptionViewModel(message, capture, feed.FindSummary(capture), feed.Service);
            panel.LoadAsync(default, feed, null).GetAwaiter().GetResult();
            return panel;
        }
        Check(!Inspect(At(DateTimeOffset.UtcNow.AddMinutes(-3))).HistoryChecked && handler.Indexes == 0,
            "Do not query the archive for an ordinary recent miss");
        var miss = Inspect(At(time.AddSeconds(-121)));
        Check(miss.Status == "No match in YKF history" && handler.Indexes == 1 && handler.Details == 0,
            "Never request a packet by hash alone");
        var other = local with { ChannelHash = (byte)(local.ChannelHash ^ 1) };
        Check(!Inspect(other).HasBeacon && feed.FindSummary(other) == null && handler.Details == 1,
            "A different channel cannot borrow the result");
        var panel = Inspect(local);
        Check(panel.HasBeacon && panel.LocalCount == 2 && panel.Status.Length == 0 &&
            panel.CreateReplay().Entries.Count == 3 && handler.Indexes == 1 && handler.Details == 2,
            "One cached history slice supports exact lookup, channel validation and replay");
        Check(feed.FindSummary(local)?.ObserverCount == 1 && feed.FindSummary(other) == null &&
            feed.FindSummary(At(time.AddSeconds(-121))) == null,
            "Only the verified channel, hash and time count toward restored badges");
        feed.RefreshAsync(true, default).GetAwaiter().GetResult();
        Check(feed.FindSummary(local) == null, "A successful manual refresh clears archived matches");
    }

    private sealed class Archive(BeaconChatLocal local) : HttpMessageHandler
    {
        internal int Indexes, Details;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var uri = request.RequestUri!;
            var hash = local.PacketHash;
            var ms = local.Receptions[0].ReceivedAt.ToUnixTimeMilliseconds();
            string json;
            if (uri.AbsolutePath == "/api/v1/packets")
            {
                Indexes++;
                Check(uri.Query.StartsWith("?iata=YKF&payloadType=5&limit=200&since=") && !uri.Query.Contains(hash),
                    "A regional archive query must not contain a local packet ID");
                json = $$"""
                    {"items":[{"packetHash":"{{hash}}","payloadType":5,"observationCount":1,
                               "firstHeardAt":{{ms}},"lastHeardAt":{{ms}}}]}
                    """;
            }
            else if (uri.AbsolutePath == "/api/v1/packets/" + hash.ToLowerInvariant())
            {
                Details++;
                string channel = local.ChannelHash.ToString("X2");
                json = $$"""
                    {"packetHash":"{{hash}}","header":{"payloadType":5},"channelHash":"{{channel}}",
                     "observations":[{"observerId":"station","iata":"YKF","heardAt":{{ms}},
                     "pathLength":{"hashSize":1,"hopCount":0},"pathBytes":""}]}
                    """;
            }
            else
            {
                Check(uri.AbsolutePath == "/api/v1/nodes", "Only observer locations remain to request");
                json = """{"items":[]}""";
            }
            return Task.FromResult(new HttpResponseMessage { Content = new StringContent(json) });
        }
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
