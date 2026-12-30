using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using MC1.Core.Models;
using MC1.Windows;
using MC1.Windows.ViewModels;
using MC1.Windows.Views;

internal static class ChatFeatureChecks
{
    public static void Run(MainWindow window, MainWindowViewModel main, Action<int> pump)
    {
        static void Check(bool ok, string label)
        {
            if (!ok) throw new InvalidOperationException(label);
            Console.WriteLine($"PASS {label}");
        }

        void Wait(Func<bool> ready, string label)
        {
            var end = DateTime.UtcNow.AddSeconds(7);
            while (!ready() && DateTime.UtcNow < end) pump(40);
            Check(ready(), label);
        }

        Check(ConversationViewModel.RankMentions(["East York", "York", "YORK", "York]x", "Yorkton"], "yo")
                .SequenceEqual(["York", "Yorkton", "East York"]),
            "Mentions rank recent prefixes above substrings, reject broken tags and deduplicate names");
        Check(ConversationViewModel.RankMentions(Enumerable.Range(0, 2000).Select(i => $"Radio {i}"), "").Length == 8,
            "Mention picker stays bounded");

        void KeyStroke(Key key, RawInputModifiers modifiers = RawInputModifiers.None)
        {
            window.KeyPress(key, modifiers, PhysicalKey.None, null);
            window.KeyRelease(key, modifiers, PhysicalKey.None, null);
            pump(100);
        }

        Check(SettingsViewModel.ParseTag("v1.6.5-xcan.1") == new Version(1, 6, 5) &&
              SettingsViewModel.ParseTag("1.7") == new Version(1, 7, 0) &&
              SettingsViewModel.ParseTag("1.8-preview") == null &&
              SettingsViewModel.ParseTag("https://invalid.example") == null &&
              !SettingsViewModel.NewerThanBuild("1.7") && !SettingsViewModel.NewerThanBuild("1.8") &&
              !SettingsViewModel.NewerThanBuild("1.8.1") && !SettingsViewModel.NewerThanBuild("1.8.2") && !SettingsViewModel.NewerThanBuild("1.9") &&
              !SettingsViewModel.NewerThanBuild("v1.9.0-xcan.1") &&
              !SettingsViewModel.NewerThanBuild("1.9.1") && !SettingsViewModel.NewerThanBuild("1.9.2") &&
              !SettingsViewModel.NewerThanBuild("1.10") && !SettingsViewModel.NewerThanBuild("v1.10.0-xcan.1") &&
              !SettingsViewModel.NewerThanBuild("1.10.1") && !SettingsViewModel.NewerThanBuild("1.10.9") &&
              !SettingsViewModel.NewerThanBuild(AppHost.BuildVersion) &&
              SettingsViewModel.NewerThanBuild("1.11.4") == (System.Version.Parse(AppHost.BuildVersion) < new System.Version(1, 11, 4)) &&
              SettingsViewModel.NewerThanBuild("1.11.3") == (System.Version.Parse(AppHost.BuildVersion) < new System.Version(1, 11, 3)) &&
              SettingsViewModel.NewerThanBuild("1.11.2") == (System.Version.Parse(AppHost.BuildVersion) < new System.Version(1, 11, 2)) &&
              SettingsViewModel.NewerThanBuild("1.11.1") == (System.Version.Parse(AppHost.BuildVersion) < new System.Version(1, 11, 1)) &&
              !SettingsViewModel.NewerThanBuild("1.11") && !SettingsViewModel.NewerThanBuild("v1.11.0-xcan.1"), "Public update tags compare numerically and exclude drafts");
        var pin = main.Settings.ToolShortcuts.Single(t => t.Title == main.Tools.Items.Single(i => i.Id == "rxlog").Title);
        pin.IsPinned = true;
        Check(main.Settings.HasPins && main.Settings.Pins.Contains(pin) &&
              AppHost.Core.Settings.Current.PinnedTools?.Contains("rxlog") == true, "Tool pin persists");
        pin.OpenCommand.Execute(null);
        Check(main.CurrentPage == main.Tools && main.Tools.Current == main.Tools.RxLog, "Pinned RX log opens directly");
        pin.IsPinned = false;
        Check(!main.Settings.HasPins, "Unpin removes shortcuts");
        main.Navigate(Page.Home);
        var stamp = DateTimeOffset.UtcNow.ToUnixTimeSeconds() - 1000;
        for (int i = 0; i < 245; i++)
        {
            AppHost.Core.Db.SaveMessage(new() { RadioId = "demo", ChannelIndex = 0, Id = $"find-{i}",
                Text = i is 7 or 226 ? $"LITERAL %_ {i}" : $"Message number {i}", SenderName = "Blue Sky",
                Timestamp = stamp + i, SortDate = (stamp + i) * 1000L, CreatedAt = (stamp + i) * 1000L, IsRead = true });
        }
        main.Chats.Reload();
        main.OpenConversation("ch:0");
        ChatNavigationChecks.Paint(window);
        var convo = main.Chats.Active!;
        var source = convo.Messages.Single(m => m.Id == "find-226");
        var prefix = "@[Blue Sky] ";
        var composer = window.GetVisualDescendants().OfType<TextBox>().Single(c => c.Name == "Composer" && c.DataContext == convo);
        convo.Draft = "Hello @bl";
        composer.Focus();
        pump(100);
        Check(convo.ShowMentions && convo.MentionSuggestions[0] == "Blue Sky", "Typing a prefix surfaces a recent sender");
        KeyStroke(Key.Tab);
        Check(convo.Draft == "Hello " + prefix && !convo.ShowMentions, "Tab inserts the selected wire mention without sending");
        convo.Draft = "Hi";
        convo.MentionSenderCommand.Execute(source);
        Check(convo.Draft == "Hi " + prefix, "Sender shortcut appends a mention to the existing draft");
        var exact = new string('x', convo.MaxBytes - System.Text.Encoding.UTF8.GetByteCount(prefix + "é🌲")) + "é🌲";
        convo.Draft = $"  {exact}  ";
        convo.ReplyCommand.Execute(source);
        Check(!convo.OverLimit && convo.ByteCounter == $"{convo.MaxBytes}/{convo.MaxBytes}",
            "Reply counts the trimmed UTF-8 bytes including the mention without the quoted line");
        convo.Draft = exact + "!";
        Check(convo.OverLimit, "One extra reply byte exceeds the channel limit");
        convo.Draft = prefix + exact;
        Check(!convo.OverLimit, "Reply avoids duplicating a mention from history");
        convo.CancelReplyCommand.Execute(null);
        convo.Draft = "";
        Check(!convo.OverLimit && convo.ByteCounter == "", "Clearing a reply resets the counter");
        foreach (var nl in new[] { "\n", "\r\n" })
        {
            var legacy = MessageItemViewModel.From(new MessageRecord
                { Id = "legacy", RadioId = "demo", Text = $"@[Blue Sky]{nl}>older text{nl}Thank you!" }, convo);
            Check(legacy.HasQuote && legacy.QuoteText == "older text" && legacy.Body == "Thank you!",
                  "Existing quoted replies remain readable");
        }
        var stampRow = convo.Messages[^1];
        bool previous = stampRow.DetailsExpanded;
        stampRow.ToggleDetails();
        Check(previous != stampRow.DetailsExpanded && convo.Messages[^2].DetailsExpanded == previous,
              "Timestamp expands only the chosen message");
        stampRow.ToggleDetails();
        var oldDensity = main.Settings.DensityIndex;
        main.Settings.DensityIndex = 1;
        var compact = convo.BubbleMargin.Bottom;
        main.Settings.DensityIndex = 0;
        Check(compact < convo.BubbleMargin.Bottom, "Comfortable spacing expands the conversation");
        main.Settings.DensityIndex = oldDensity;
        var vm = main.Chats.Active!;
        var scroller = window.GetVisualDescendants().OfType<ScrollViewer>().Single(v => v.Name == "Scroller" && v.DataContext == vm);
        var list = scroller.GetVisualDescendants().OfType<ItemsControl>().Single(c => c.Name == "MessageList");
        (string Id, double Y) FirstVisible() => list.GetRealizedContainers()
            .Select(c => (Id: ((MessageItemViewModel)c.DataContext!).Id, Y: c.TranslatePoint(default, scroller)!.Value.Y, c.Bounds.Height))
            .Where(c => c.Y < scroller.Viewport.Height && c.Y + c.Height > 0)
            .OrderBy(c => c.Y).Select(c => (c.Id, c.Y)).First();
        vm.Draft = "unsent draft";
        scroller.Offset = new Vector(0, 755);
        pump(160);
        var before = FirstVisible();
        KeyStroke(Key.F, RawInputModifiers.Control);
        Check(vm.Finding && window.GetVisualDescendants().OfType<TextBox>().Any(t => t.Name == "FindBox" && t.IsFocused),
            "Ctrl+F focuses Find in chat");
        vm.FindText = "discard this stale query";
        vm.FindText = "literal %_";
        Wait(() => vm.FindCounter == "2/2" && vm.SearchMatch is { Id: "find-226", IsHighlighted: true },
            "Search is case insensitive and literal, newest match first");
        KeyStroke(Key.Enter);
        Wait(() => vm.SearchMatch is { Id: "find-7", IsHighlighted: true } && vm.FindCounter == "1/2",
            "Older result loads a previous page");
        Check(vm.Messages.Count(m => m.IsHighlighted) == 1, "Only one bubble is highlighted");
        vm.FindNewerCommand.Execute(null);
        Check(vm.SearchMatch?.Id == "find-226", "Step forward");
        vm.FindText = "Morning from the trail.";
        Wait(() => vm.FindCounter == "0/0" && vm.SearchMatch == null && !vm.CanStep, "Other channels are excluded");
        KeyStroke(Key.Escape);
        ChatNavigationChecks.Paint(window);
        var after = FirstVisible();
        Check(!vm.Finding && before.Id == after.Id && Math.Abs(before.Y - after.Y) <= 2 && vm.Draft == "unsent draft",
            $"Escape restores draft and position {before} to {after}");
        vm.OpenFind();
        vm.FindText = "literal";
        main.Chats.OpenByKeyForce("ch:2");
        pump(400);
        Check(!vm.Finding && vm.SearchMatch == null && main.Chats.Active is { Finding: false, SearchMatch: null },
            "Changing channels cancels pending search");

        var db = AppHost.Core.Db;
        db.UpsertContact(new() { RadioId = "demo", Id = "find-contact", Name = "Wind", PublicKey = [0x65, ..new byte[31]] });
        db.SaveMessage(new() { RadioId = "demo", ContactId = "find-contact", Id = "find-dm", Text = "private sample" });
        db.UpsertRemoteSession(new() { Id = "find-room", RadioId = "demo", IsRoom = true, Name = "Lake", PublicKey = [0x71, ..new byte[31]] });
        db.SaveRoomMessage(new() { Id = "find-post", SessionId = "find-room", AuthorName = "Cloud", Text = "private sample" });
        Check(db.FindInConversation("demo", "dm:find-contact", "PRIVATE").Single().Id == "find-dm" &&
            db.FindInConversation("demo", "room:find-room", "cloud").Single().Id == "find-post" &&
            db.FindInConversation("other", "room:find-room", "cloud").Count == 0 &&
            db.FindInConversation("other", "dm:find-contact", "private").Count == 0, "DM and room search respect the active identity");

        var sent = new MessageRecord { Timestamp = stamp, ChannelIndex = 0, Direction = (int)MessageDirection.Outgoing,
            Status = (int)MessageStatus.Sent };
        bool Eligible(int seconds) => ConversationViewModel.EligibleForRepeatPrompt(sent, stamp + seconds);
        Check(!Eligible(11) && Eligible(12) && !Eligible(120), "Limited, delayed channel repeat prompt");
        sent.HeardRepeats = 1;
        Check(!Eligible(20), "A late echo clears the prompt");
        sent.HeardRepeats = 0;
        sent.SendCount = 2;
        Check(!Eligible(20), "No second prompt after manual resend");
        sent.SendCount = 1;
        sent.ChannelIndex = null;
        Check(!Eligible(20), "No prompt for DMs");
        sent.ChannelIndex = 0;
        sent.Direction = (int)MessageDirection.Incoming;
        Check(!Eligible(20), "No prompt on received messages");
        sent.Direction = (int)MessageDirection.Outgoing;
        sent.Status = (int)MessageStatus.Failed;
        Check(!Eligible(20), "Failed sends keep their separate retry action");
        Check(ConversationView.CompletedSwipe(new(72, 5)) && ConversationView.CompletedSwipe(new(-80, 4)) &&
            !ConversationView.CompletedSwipe(new(25, 3)) && !ConversationView.CompletedSwipe(new(75, 67)) &&
            !ConversationView.HorizontalTouch(new(8, 40)), "Horizontal swipes reject vertical scroll and accidental drags");
    }
}
