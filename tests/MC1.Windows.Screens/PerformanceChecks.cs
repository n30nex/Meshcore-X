using System.Diagnostics;
using MC1.Core.Models;
using MC1.Core.Services;
using MC1.Windows.Services;
using MC1.Windows.ViewModels;
using MeshCore;

internal static partial class PerformanceChecks
{
    // Isolated profile, synthetic packets, no radio, HTTP or external image loads.
    public static async Task RunAsync(string root)
    {
        await using var app = new MeshApp(root);
        AppHost.Core = app;
        const string radio = "benchmark";
        const int slot = 1;
        var db = app.Db;
        db.UpsertRadio(new RadioRecord { Id = radio, Name = "Demo", PublicKey = new byte[32] });
        db.UpsertChannel(new ChannelRecord { RadioId = radio, Idx = slot, Secret = ChannelSecrets.PublicChannelSecret });
        app.LoadOfflineRadio();
        MapPerformanceChecks.Run();
        HorizonChecks.Run();
        CheckFeedDecoding();
        var messages = new List<MessageRecord>();
        for (var i = 0; i < 200; i++)
        {
            uint stamp = 1700000000u + (uint)i;
            var message = new MessageRecord
            {
                RadioId = radio, ChannelIndex = slot, SenderName = "Alice", Text = $"Report {i} from the park",
                Timestamp = stamp, CreatedAt = stamp * 1000L, SortDate = stamp * 1000L,
                ReactionSummary = i % 3 == 0 ? "👍:2" : null, PathLength = 1, HeardRepeats = 3,
                IsRead = true, Snr = -3.5
            };
            messages.Add(message);
            db.SaveMessage(message);
            var body = ChannelCrypto.Encrypt(stamp, 0, "Alice: " + message.Text, ChannelSecrets.PublicChannelSecret);
            for (var j = 0; j < 4; j++)
                db.SaveRxLog(new RxLogRecord
                {
                    RadioId = radio, ChannelIndex = slot, SenderTimestamp = stamp, ReceivedAt = stamp * 1000L + j,
                    PayloadType = (int)PayloadType.GroupText, PacketPayload = [0x11, .. body], PathLength = 1,
                    PathNodes = [(byte)j], Rssi = -90 - j
                });
        }

        var chat = ConversationViewModel.Create("ch:1", null!)!;
        Check(chat.IsBeaconChannel, "Public Beacon controls");
        CheckHashtagChat(app, radio);
        var first = chat.Messages[0];
        var last = chat.Messages[^1];
        Check(first.VisibleReactions == first.Reactions && last.VisibleReactions == null && last.ReceptionContent == null,
            "Rows without reactions or receptions leave optional content empty");
        last.ReceptionBadge = new("Local", "Path", LocalOnly: true, Count: 1);
        Check(last.ReceptionContent == last, "A local match binds the original message");
        last.ReceptionBadge = ReceptionBadge.Checking;
        Check(last.ReceptionContent == null, "An invalidated match releases its receipt");
        Check(!chat.Messages.Any(m => m.HasParsedBody), "Opening a channel leaves unbound message bodies unparsed");
        var tokens = last.Tokens;
        Check(chat.Messages.Count(m => m.HasParsedBody) == 1 && last.Body == last.Text,
            "Inspecting one message parses only that message");
        var quote = MessageItemViewModel.From(new MessageRecord
        {
            Id = "quoted", RadioId = radio, ChannelIndex = slot, Text = "@[Alice]\n>Report\nSee https://example.com/path"
        }, chat);
        Check(!quote.HasParsedBody && quote.QuoteName == "Alice" && quote.QuoteText == "Report" &&
            quote.Body == "See https://example.com/path" && quote.FirstUrl == "https://example.com/path" &&
            !quote.HasMap, "On-demand parsing preserves quotes and links");
        var edited = MessageItemViewModel.From(new MessageRecord
        {
            Id = quote.Id, RadioId = radio, ChannelIndex = slot, Text = "Edited"
        }, chat, quote);
        Check(!edited.HasParsedBody && edited.Body == "Edited" && !edited.HasQuote && edited.FirstUrl == null,
            "Replacing a message cannot reuse old parsed content");
        int changes = 0;
        foreach (var bubble in chat.Messages)
        {
            bubble.PropertyChanged += (_, _) => changes++;
            bubble.Reactions.CollectionChanged += (_, _) => changes++;
        }
        Measure("Reload 200 chat bubbles", chat.LoadMessages);
        Check(changes == 0, $"Unchanged bubbles emitted {changes} notifications");
        Check(chat.Messages.Count(m => m.HasParsedBody) == 1 && ReferenceEquals(chat.Messages[^1].Tokens, tokens),
            "Reloads reuse formatted content and skip unseen rows");
        Measure("Match 800 receptions to 200 messages", () =>
        {
            var index = db.GetBeaconChatIndex(radio, slot, messages);
            Check(index.Count == 200 && index.Values.All(p => p.Receptions.Count == 4), "Public packet coverage");
        });
        Check(ReferenceEquals(first, chat.Messages[0]) && first.Reactions.Single().Count == 2, "Chat identity");
        var update = messages[0];
        update.ReactionSummary = null;
        update.HeardRepeats = 7;
        update.Snr = 6;
        update.RegionScope = "ykf";
        db.SaveMessage(update);
        chat.LoadMessages();
        Check(first.MetaText == "SNR 6 · ykf", "Refreshing SNR and region replaces the cached label");
        Check(first.Reactions.Count == 0 && first.VisibleReactions == null && first.HeardCount == 8,
            "Removing the last reaction clears its chip while repeat counts update");
        var next = new MessageRecord { RadioId = radio, ChannelIndex = slot, Text = "Later", SenderName = "Alice",
            Timestamp = 1700000200, SortDate = 1700000200000L, IsRead = true };
        db.SaveMessage(next);
        chat.LoadMessages();
        Check(chat.Messages.Count == 201 && ReferenceEquals(chat.Messages[199], last)
            && chat.Messages[^1].Id == next.Id, "Moving page retained existing chat bubbles");
        Check(chat.Messages.Count(b => b.HasDayHeader) == 1 && !chat.Messages[1].ShowSender, "Page boundary grouping");
        db.DeleteMessage(last.Id);
        chat.LoadMessages();
        Check(chat.Messages.Count == 200 && !chat.Messages.Contains(last) && chat.Messages[0] == first, "Deletion");
        db.UpsertContact(new() { Id = "contact", RadioId = radio, PublicKey = new byte[32], Name = "Sender" });
        var direct = new MessageRecord { RadioId = radio, ContactId = "contact", Text = "Direct",
            Direction = (int)MessageDirection.Outgoing, Status = (int)MessageStatus.Sending, Timestamp = 1700000200 };
        db.SaveMessage(direct);
        var dm = ConversationViewModel.Create("dm:contact", null!)!;
        Check(!dm.IsBeaconChannel, "Direct messages stay out of Beacon");
        var outgoing = dm.Messages.Single();
        Check(outgoing.ShowDelivery, "A pending send shows its delivery status");
        direct.Status = (int)MessageStatus.Failed;
        db.SaveMessage(direct);
        dm.LoadMessages();
        Check(dm.Messages.Single() == outgoing && outgoing.CanResend && outgoing.ShowDelivery && !outgoing.IsPending,
            "A failed send keeps the retry action visible");
        dm.AdvancedMode = false;
        direct.Status = (int)MessageStatus.Delivered;
        db.SaveMessage(direct);
        dm.LoadMessages();
        Check(outgoing.IsDelivered && !outgoing.ShowDelivery, "Compact mode hides completed delivery controls");
        dm.AdvancedMode = true;
        Check(outgoing.ShowDelivery && !first.ShowDelivery, "Advanced mode shows outgoing delivery controls");

        db.UpsertRemoteSession(new() { Id = "room", RadioId = radio, Name = "Test", IsRoom = true });
        db.SaveRoomMessage(new() { SessionId = "room", Timestamp = 1700000200, AuthorName = "Alice", Text = "Room" });
        var room = ConversationViewModel.Create("room:room", null!)!;
        Check(!room.IsBeaconChannel, "Room messages stay out of Beacon");
        var post = room.Messages.Single();
        room.LoadMessages();
        Check(room.Messages.Single() == post && post.Body == "Room", "Room refresh");
        var lookup = app.Contacts.LookupPath();
        Check(lookup.Name([0xAB]) is null, "Unknown hop");
        db.UpsertContact(new() { Id = "a", Name = "Ridge", RadioId = radio, PublicKey = [0xAB, 1],
            Latitude = 49, Longitude = -123, Type = (int)ContactType.Repeater });
        Check(lookup.Name([0xAB]) is null, "Stable route snapshot");
        var known = app.Contacts.LookupPath();
        Check(known.Name([0xAB]) == "Ridge" && known.Location([0xAB]) == (49, -123), "Known repeater");
        db.UpsertContact(new() { Id = "b", Name = "Hill", RadioId = radio, PublicKey = [0xAB, 2],
            Latitude = 50, Longitude = -120, Type = (int)ContactType.Repeater });
        var ambiguous = app.Contacts.LookupPath();
        Check(ambiguous.Name([0xAB]) is null && ambiguous.Location([0xAB]) is null &&
            ambiguous.TraceContact([0xAB, 2])?.Name == "Hill", "Colliding hop prefixes");
        CheckPlayback();
        CheckInspection(app, radio);
        CheckDesktopLoad(app);
        Console.WriteLine("Chat, RX and replay checks passed.");
    }

    private static void CheckHashtagChat(MeshApp app, string radio)
    {
        const uint stamp = 1700000000;
        var channel = new ChannelRecord { RadioId = radio, Idx = 2, Name = "#ykf", Secret = ChannelSecrets.HashSecret("#ykf") };
        app.Db.UpsertChannel(channel);
        var message = new MessageRecord { RadioId = radio, ChannelIndex = 2, SenderName = "Alice", Text = "Test",
            Timestamp = stamp, SortDate = stamp * 1000L, IsRead = true };
        app.Db.SaveMessage(message);
        var body = ChannelCrypto.Encrypt(stamp, 0, "Alice: Test", channel.Secret);
        for (byte i = 1; i <= 2; i++)
            app.Db.SaveRxLog(new RxLogRecord
            {
                RadioId = radio, ChannelIndex = 2, SenderTimestamp = stamp, ReceivedAt = stamp * 1000L + i,
                PayloadType = (int)PayloadType.GroupText, PacketPayload = [ChannelCrypto.ChannelHash(channel.Secret), .. body],
                PathLength = 1, PathNodes = [i]
            });
        var chat = ConversationViewModel.Create("ch:2", null!)!;
        Check(chat.IsBeaconChannel, "Hashtag Beacon controls");
        var vm = new MessageReceptionViewModel(chat.Messages.Single(), app.Db.GetBeaconChatLocal(message)!,
            null, new BeaconService("YKF"));
        Check(vm.Caption.StartsWith("#ykf · YKF", StringComparison.Ordinal) && vm.Timeline.Count == 2 &&
            vm.BuildRoutes().Count == 2, "Hashtag reception includes both local routes");
        ChatInspectorChecks.Run(app, chat);

        channel.Secret = new byte[16];
        app.Db.UpsertChannel(channel);
        var privateChat = ConversationViewModel.Create("ch:2", null!)!;
        Check(!privateChat.IsBeaconChannel, "Custom-key hashtags stay out of Beacon");
        ChatInspectorChecks.Excluded(app, privateChat);
    }

    private static void CheckInspection(MeshApp app, string radio)
    {
        ContactRecord Node(byte first, byte second, double lat, ContactType type = ContactType.Repeater) => new()
        {
            RadioId = radio, Type = (int)type, PublicKey = [first, second, .. new byte[30]],
            Latitude = lat, Longitude = -122, Name = $"Station {second}"
        };
        var contacts = new[] { Node(0xAA, 1, 49), Node(0xAA, 2, 50), Node(0xBB, 3, 50) };
        foreach (var node in contacts) app.Db.UpsertContact(node);
        app.Db.UpsertContact(Node(0xCC, 4, 51, ContactType.Chat));
        var lookup = app.Contacts.LookupPath();
        Check(lookup.Repeater([0xCC]).Position == null && lookup.Repeater([0xAA]).Position == null,
            "Companions and colliding short keys cannot locate a flood relay");
        var record = new RxLogRecord { PathLength = 2, PathNodes = [0xAA, 0xBB], RouteType = (int)RouteType.Flood };
        var routes = MapLabTools.FromLog([record, record,
            new() { PathLength = 1, PathNodes = [0xBB], RouteType = (int)RouteType.Direct },
            new() { PathLength = 2, PathNodes = [0xBB] },
            new() { PathLength = 0x42, PathNodes = [0xAA, 1, 0xBB, 3] }], lookup, (51, -123));
        Check(routes.Count == 2 && routes[1].Points[0].Hash == "AA01", "Distinct, valid, variable-width flood routes");
        var first = routes[0].Points;
        var local = LocalRelay.Snapshot(contacts, []);
        var evidence = PathInspectorViewModel.Describe(first[0], 1, local);
        Check(evidence.Unplaced && !evidence.CanInspect && evidence.Detail.Contains("2 local candidates"),
            "Show the collision instead of picking a key");
        Check(PathInspectorViewModel.Describe(first[1], 2, local).Repeater == contacts[2], "Unique candidate");
        var blocked = Node(0xDD, 1, 45);
        blocked.IsBlocked = true;
        app.Db.UpsertContact(blocked);
        var room = Node(0xEA, 1, 48, ContactType.Room);
        app.Db.UpsertContact(room);
        var mixed = LocalRelay.Snapshot([.. contacts, blocked, room], [
            new() { PublicKey = contacts[2].PublicKey, Type = (int)ContactType.Repeater, Name = "Same node" },
            new() { PublicKey = Node(0xBB, 5, 51).PublicKey, Type = (int)ContactType.Repeater, Name = "Other node" }]);
        var remote = new BeaconHop("BB", "Relay", "high", Convert.ToHexString(contacts[2].PublicKey));
        Check(MessageReceptionViewModel.ResolveLocal("BB", [remote], mixed).Confidence == "ambiguous" &&
            MessageReceptionViewModel.ResolveLocal("BB03", [], mixed).Confidence == "local", "Preserve discovery collisions and merge duplicate full keys");
        var updated = app.Contacts.LookupPath();
        Check(updated.Repeater([0xDD]).Position == null &&
            MessageReceptionViewModel.ResolveLocal("DD", [], mixed).Latitude == null, "Blocked stations stay unplaced");
        var trace = MapLabTools.Relay(updated, [0xEA, 1, 0, 0], trace: true);
        Check(trace.Located && !MapLabTools.Relay(updated, [0xEA, 1]).Located &&
            PathInspectorViewModel.Describe(trace, 1, mixed).Detail.Contains("One local candidate"), "Four-byte room traces stay separate from flood paths");
        Check(PathInspectorViewModel.AdjacentLinks(routes[1].Points).Count == 2 &&
            PathInspectorViewModel.AdjacentLinks(first).Single().Index == 2, "Terrain on adjacent positions only");
        Check(PathInspectorViewModel.AdjacentLinks([first[1], first[0], first[2]]).Count == 0,
            "Never bridge an unlocated relay");
        Check(PathInspectorViewModel.AdjacentLinks([first[1], first[1]]).Count == 0, "No zero-length analysis");
    }

    private static void CheckPlayback()
    {
        var time = DateTimeOffset.UnixEpoch;
        var a = new PropagationPoint("A", 49, -123);
        var b = new PropagationPoint("B", 49.1, -122);
        var c = new PropagationPoint("C", 49.2, -122.8);
        var gap = new PropagationPoint("?", null, null);
        var replay = new PropagationViewModel("Gaps and loops", [
            new("B", time, [a, gap, b]),
            new("A", time.AddSeconds(1), [a, b, a]),
            new("C", time.AddSeconds(2), [a, b, c]),
            new("?", time.AddSeconds(3), [gap]),
            new("Empty", time.AddSeconds(4), [])
        ]);
        Check(replay.Lines.Count == 0 && replay.Markers.Count == 2, "Missing relay breaks the line");
        replay.SelectedIndex = 2;
        Check(replay.Lines.Count == 4 && replay.Lines[0].Dashed && !replay.Lines[2].Dashed, "Earlier paths");
        replay.Trail = false;
        Check(replay.Lines.Count == 2 && replay.Lines.All(line => !line.Dashed), "Trail hidden");
        replay.SelectedIndex = 3;
        Check(replay.Lines.Count == 0 && !replay.ShowMap, "Unlocated receiver");
        replay.SelectedIndex = 4;
        Check(replay.Steps.Count == 0 && replay.Markers.Count == 0, "Empty route");
        replay.Trail = true;
        replay.SelectedIndex = 1;
        Check(replay.Lines.Count == 2 && replay.Steps.Last().Active, "Return path");
        replay.Position = 0;
        Check(replay.Lines.Count == 0 && replay.Steps.First().Active && replay.Steps.Count(s => s.Active) == 1, "Rewind");

        var routes = Enumerable.Range(0, 200).Select(i => new PropagationRoute($"RX {i}", time.AddMilliseconds(i),
            [a, b, c, new($"RX {i}", 49 + i / 10000d, -123.1)])).ToArray();
        var many = new PropagationViewModel("Replay", routes);
        Measure("Scrub 200 routes", () =>
        {
            for (int i = 0; i < routes.Length; i++) many.SelectedIndex = i;
            Check(many.Lines.Count == 204, "Distinct trail segments");
        });
        var saved = many.Lines;
        var snapshot = saved.ToArray();
        many.SelectedIndex = 2;
        Check(many.Lines.Count == 7 && many.Lines.Take(4).All(line => line.Dashed)
              && many.Lines.Skip(4).All(line => !line.Dashed), "Backward seek shows only prior lines");
        many.Trail = false;
        Check(many.Lines.Count == 3 && saved.Count == snapshot.Length
              && snapshot.Select((line, i) => saved[i] == line).All(equal => equal)
              && saved.SequenceEqual(snapshot), "A prior map frame stays immutable while the trail changes");
    }

    private static void CheckFeedDecoding()
    {
        const int events = 1_000;
        var segments = string.Join(",", Enumerable.Range(0, 8).Select(i =>
            $$"""{"routeId":"{{i}}-a","fromId":"relay-{{i}}","toId":"relay-{{i + 1}}"}"""));
        var json = $$"""{"seq":32,"channel":"#demo","payloadType":"GRPTXT","label":"Érable 🗺","at":1766309540012,"segments":[{{segments}}]}""";
        var input = System.Text.Encoding.UTF8.GetBytes(string.Concat(Enumerable.Repeat(
            $"event: packet\ndata: {json}\n\n", events)));
        Measure("Decode 1,000 CartoMini events (8 segments each)", () =>
        {
            using var stream = new MemoryStream(input);
            int seen = 0;
            CartoFeed.ReadEventsAsync(stream, (type, packet) =>
            {
                if (type == "packet" && packet.GetProperty("seq").GetInt32() == 32 &&
                    packet.GetProperty("segments").GetArrayLength() == 8) seen++;
            }, default).GetAwaiter().GetResult();
            Check(seen == events, "CartoMini event count and payload");
        });
    }

    private static void Check(bool ok, string description)
    {
        if (!ok) throw new InvalidOperationException(description);
    }

    private static void Measure(string label, Action run)
    {
        const int repeats = 25;
        for (int i = 0; i < 4; i++) run();
        var times = new double[repeats];
        var start = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < repeats; i++)
        {
            var t = Stopwatch.GetTimestamp();
            run();
            times[i] = Stopwatch.GetElapsedTime(t).TotalMilliseconds;
        }
        var bytes = (GC.GetAllocatedBytesForCurrentThread() - start) / repeats;
        Array.Sort(times);
        Console.WriteLine($"{label}: {times[repeats / 2]:F2} ms median, {bytes:N0} bytes per run");
    }
}
