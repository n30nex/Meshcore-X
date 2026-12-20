using Avalonia.Controls;
using Avalonia.Input;
using MC1.Windows.ViewModels;
using MC1.Windows.Views;

internal static class HistoryChecks
{
    public static void Run()
    {
        static void Check(bool ok, string what)
        {
            if (!ok) throw new InvalidOperationException(what);
            Console.WriteLine("PASS " + what);
        }

        var cursor = new InputHistory();
        string[] sent = ["newest", "newest", " ", "first"];
        Check(cursor.Move(false, "draft", 2, sent) is null &&
              cursor.Move(true, "draft", 2, sent) == new InputEntry("newest", 6) &&
              cursor.DraftForSave("newest") == "draft" &&
              cursor.Move(true, "newest", 6, []) == new InputEntry("first", 5) &&
              cursor.Move(true, "first", 5, []) == new InputEntry("first", 5) &&
              cursor.Move(false, "first", 5, []) == new InputEntry("newest", 6) &&
              cursor.Move(false, "newest", 6, []) == new InputEntry("draft", 2),
            "Up/Down skips adjacent duplicates, keeps the original draft on disk and restores the caret");

        cursor.Move(true, "draft", 2, sent);
        cursor.Edited("my edit");
        Check(cursor.Move(false, "my edit", 7, sent) is null && cursor.DraftForSave("my edit") == "my edit",
            "Editing a recalled message starts a fresh draft");

        Check(!CommandHistory.SensitiveChat("Good pass over the hill") &&
              CommandHistory.SensitiveChat("set guest.password dummy"), "Chat skips credential commands and keeps everyday language");

        var cli = new CommandHistory();
        cli.Select("radio-1", [1]);
        cli.Record("get radio");
        foreach (var command in new[] { "password dummy", "set guest.password dummy", "SET Wifi.Pwd dummy",
                     "set pin 0000", "login dummy", "set var api_key dummy", "get wifi.pwd" })
        {
            if (cli.Record(command) == command || CommandHistory.Transcript(command, "dummy") == "dummy")
                throw new InvalidOperationException("Sensitive CLI transcript");
        }
        Check(cli.Move(true, "", 0)?.Text == "get radio", "Credential commands are absent from history and masked in terminal output");
        cli.Select("radio-1", [2]);
        Check(cli.Move(true, "", 0) is null, "Changing remote nodes isolates history");
        cli.Select("radio-2", [1]);
        Check(cli.Move(true, "", 0) is null, "Changing companion radios isolates history");
        cli.Select("radio-1", [1]);
        Check(cli.Move(true, "working", 3)?.Text == "get radio" &&
              cli.Move(false, "get radio", 9) == new InputEntry("working", 3),
            "Returning to a CLI target keeps that target's commands and restores drafts");
        for (var i = 0; i <= InputHistory.Limit; i++) cli.Record($"command {i}");
        var current = "";
        for (var i = 0; i <= InputHistory.Limit; i++) current = cli.Move(true, current, 0)!.Value.Text;
        Check(current == "command 1", "Console history is bounded");

        var box = new TextBox { AcceptsReturn = true, Text = "first\nsecond\nthird", CaretIndex = 8 };
        var calls = 0;
        bool Press(Key key, KeyModifiers modifiers = KeyModifiers.None)
        {
            var e = new KeyEventArgs { Key = key, KeyModifiers = modifiers, RoutedEvent = TextBox.KeyDownEvent };
            HistoryKeys.Handle(box, e, (_, _) => { calls++; return new InputEntry("draft", 2); });
            return e.Handled;
        }
        Check(!Press(Key.Up) && !Press(Key.Down) && !Press(Key.Enter) && calls == 0,
            "Vertical movement within multiline drafts and Enter stay with the editor");
        box.Text = "draft";
        box.SelectionStart = box.SelectionEnd = box.CaretIndex = 3;
        Check(!Press(Key.Up, KeyModifiers.Shift) && !Press(Key.Down, KeyModifiers.Control) &&
              !Press(Key.Up, KeyModifiers.Meta) && calls == 0 && Press(Key.Up) && calls == 1 && box.CaretIndex == 2,
            "Only plain Up/Down navigate history");
    }
}
