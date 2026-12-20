using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using CommunityToolkit.Mvvm.Input;
using MC1.Core.Utilities;
using MC1.Windows.Controls;

internal static class MessageTextChecks
{
    public static void Run(Action<bool, string> check)
    {
        LinkDetector.Token? opened = null;
        var text = new MessageText
        {
            DataContext = new object(),
            Tokens = LinkDetector.Tokenize("#before"),
            LinkCommand = new RelayCommand<LinkDetector.Token>(token => opened = token)
        };
        var host = new Window { Content = text, Width = 240, Height = 80 };
        host.Show();
        try
        {
            host.UpdateLayout();
            text.SelectionStart = 1;
            text.SelectionEnd = 4;
            text.DataContext = new object();
            check(text.SelectionStart == 0 && text.SelectionEnd == 0,
                "A recycled message drops the old text selection");

            var point = text.TranslatePoint(new Point(6, 8), host)!.Value;
            host.MouseMove(point);
            host.MouseDown(point, MouseButton.Left);
            text.Tokens = LinkDetector.Tokenize("#after");
            host.UpdateLayout();
            host.MouseUp(point, MouseButton.Left);
            check(opened == null, "A press on the previous message cannot follow the new link");
            host.MouseDown(point, MouseButton.Left);
            host.MouseUp(point, MouseButton.Left);
            check(opened?.Text == "#after", "A fresh click follows the recycled row's own link");
            text.Tokens = LinkDetector.Tokenize("ordinary text");
            host.UpdateLayout();
            check(text.Text == "ordinary text" && text.LinkAt(new Point(6, 8)) == null,
                "Plain messages replace linked text without retaining a click target");
            text.Tokens = LinkDetector.Tokenize("#again");
            host.UpdateLayout();
            check(text.LinkAt(new Point(6, 8))?.Text == "#again", "A plain row can display a link again");
        }
        finally { host.Close(); }
    }
}
