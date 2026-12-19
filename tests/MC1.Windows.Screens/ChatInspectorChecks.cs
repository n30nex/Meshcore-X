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
        chat.Activate(true);
        try
        {
            app.Settings.Update(s => { s.ChatFontSize = 16; s.CompactLayout = true; s.BubbleSpacing = 8; });
            Check(chat.ChatFontSize == 16 && chat.BubbleMargin.Bottom == 4, "Apply chat settings in place");
            chat.AdvancedMode = true;
            Check(app.Settings.Current.AdvancedMode, "Radio details switch persists");
            chat.RevealMessage(message.Id);
            Check(chat.SearchMatch == message && message.IsHighlighted, "Search highlights the existing message");
            chat.ComparePathsCommand.ExecuteAsync(message).GetAwaiter().GetResult();
            Check(chat.InspectedMessage == message && chat.SearchMatch == null &&
                chat.Reception is { Page: 1, CanCompare: true, Comparison.Choices.Count: 2 }, "Inline local path comparison");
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
            chat.CompareBeaconCommand.ExecuteAsync(echo).GetAwaiter().GetResult();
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
            chat.CompareBeaconCommand.ExecuteAsync(chat.Messages.Single()).GetAwaiter().GetResult();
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
}
