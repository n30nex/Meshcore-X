using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using MC1.Core.Services;
using MC1.Core.Simulation;
using MC1.Windows.ViewModels;
using MC1.Windows.Views;

internal static class RepeaterSendChecks
{
    private sealed class Prompts : IDialogService
    {
        public int Count;
        public bool Accept;
        public Action? During;
        public Task<bool> Confirm(string title, string message, string? confirmText = null, bool destructive = false)
        {
            Count++;
            During?.Invoke();
            if (message.Contains("test-credential")) throw new InvalidOperationException("Credential in prompt");
            return Task.FromResult(Accept);
        }
        public Task ShowError(string title, string message) => throw new InvalidOperationException(title);
        public Task ShowInfo(string title, string message) => throw new NotSupportedException();
        public Task<string?> Prompt(string title, string message, string initial = "", string? watermark = null, bool password = false) => throw new NotSupportedException();
        public Task<string?> PickSaveFile(string title, string suggestedName, string extension, string description, string? startFolder = null) => throw new NotSupportedException();
        public Task<string?> PickOpenFile(string title, string[] extensions, string description) => throw new NotSupportedException();
        public Task CopyToClipboard(string text) => throw new NotSupportedException();
        public Task<string?> ReadClipboard() => throw new NotSupportedException();
        public Task ShowDialog(object viewModel, string title, double width = 520, double height = 600) => throw new NotSupportedException();
        public void OpenUrl(string url) => throw new NotSupportedException();
    }

    internal static void Run(MainWindowViewModel main, Action<int> pump, string outDir)
    {
        static void Check(bool value, string description)
        {
            if (!value) throw new InvalidOperationException(description);
            Console.WriteLine("PASS " + description);
        }

        void Wait(Task task)
        {
            var end = DateTime.UtcNow.AddSeconds(40);
            while (!task.IsCompleted && DateTime.UtcNow < end) pump(20);
            if (!task.IsCompleted) throw new TimeoutException();
            task.GetAwaiter().GetResult();
        }

        var core = AppHost.Core;
        var radio = new SimulatedRadio(chatter: false);
        core.SimulatorFactory = () => radio;
        var dialogs = new Prompts();
        AppHost.Dialogs = dialogs;
        Wait(core.ConnectAsync(new ConnectionTarget(ConnectionKind.Simulator, "demo")));
        var relay = core.Contacts.GetAll().Single(r => r.Name == "Hilltop Repeater");
        var login = core.Remote.LoginAsync(relay, "password", remember: false);
        Wait(login);
        Check(login.Result.IsAdmin, "Simulator admin sign-in");
        var twin = new MC1.Core.Models.ContactRecord
        {
            RadioId = relay.RadioId, PublicKey = Enumerable.Repeat((byte)0xb5, 32).ToArray(),
            Name = relay.Name, Type = relay.Type, TypeRaw = relay.TypeRaw
        };
        core.Db.UpsertContact(twin);
        var manager = new NodeManagementViewModel(relay);
        var admin = manager.Admin;
        var terminal = new CliViewModel(main);
        terminal.SelectTarget(relay);
        var settings = main.Settings;
        Check(settings.RepeaterCommandMode == 0 && settings.SearchTargets.Any(t => t.Id == "RepeaterCommandMode"),
            "Confirm sends is the searchable default");
        var count = radio.RemoteCommandCount;
        terminal.Input = "set tx 15";
        Wait(terminal.SubmitCommand.ExecuteAsync(null));
        Check(dialogs.Count == 1 && radio.RemoteCommandCount == count && terminal.Input == "set tx 15" &&
            terminal.Lines.All(l => !l.Text.Contains("set tx 15")) && terminal.Recall(true, 0) == null,
            "Cancelling preserves a normal draft and records no send");
        admin.CliInput = "set tx 15";
        Wait(admin.SendCliCommand.ExecuteAsync(null));
        Check(admin.CliInput == "set tx 15" && admin.CliLines.Count == 0 && radio.RemoteCommandCount == count,
            "Inline cancellation preserves the draft too");
        terminal.Input = "password test-credential";
        Wait(terminal.SubmitCommand.ExecuteAsync(null));
        Check(terminal.Input.Length == 0 && terminal.Lines.All(l => !l.Text.Contains("test-credential")),
            "Declined credential never appears in a draft or transcript");
        terminal.Input = "session " + relay.Name;
        Wait(terminal.SubmitCommand.ExecuteAsync(null));
        Check(terminal.Target?.Contact?.Id == relay.Id && terminal.Lines.Last().Kind == CliLineKind.Error &&
            radio.RemoteCommandCount == count, "Duplicate names require an explicit selection");
        dialogs.Accept = true;
        dialogs.During = () => terminal.Target = terminal.Targets[0];
        terminal.Input = "set tx 15";
        Wait(terminal.SubmitCommand.ExecuteAsync(null));
        dialogs.During = null;
        Check(radio.RemoteCommandCount == count, "Changing target during confirmation cancels the command");
        terminal.SelectTarget(relay);
        terminal.Input = "get name";
        Wait(terminal.SubmitCommand.ExecuteAsync(null));
        pump(40);
        Check(dialogs.Count == 5 && radio.RemoteCommandCount == ++count && terminal.Lines.Last().Text.Contains(relay.PublicKeyHex[..8]) &&
            terminal.Lines.Count(l => l.Kind == CliLineKind.Output) == 1,
            "One confirmation and an attributed result");
        settings.RepeaterCommandMode = 1;
        Check(!new SettingsStore(AppPaths.Settings).Current.ConfirmRepeaterCommands, "No confirmation survives reload");
        var prompts = dialogs.Count;
        foreach (var line in new[] { "reboot", "reset", "erase", "set radio 910.525,62.5,7,5", "set freq 910.525" })
        {
            terminal.Input = line;
            Wait(terminal.SubmitCommand.ExecuteAsync(null));
            Check(dialogs.Count == prompts && radio.RemoteCommandCount == ++count && terminal.Input.Length == 0,
                "No modal or typed confirmation for simulated " + line.Split(' ')[0]);
        }
        Wait(admin.RebootCommand.ExecuteAsync(null));
        Check(radio.RemoteCommandCount == ++count && dialogs.Count == prompts, "Quick reboot uses the same preference");
        admin.CliInput = "get name";
        var once = admin.SendCliCommand.ExecuteAsync(null);
        admin.CliInput = "set tx 18";
        Wait(admin.SendCliCommand.ExecuteAsync(null));
        Wait(once);
        Check(radio.RemoteCommandCount == ++count && admin.CliInput == "set tx 18", "A second Enter while waiting does not send or discard the next draft");
        terminal.Input = "get tx";
        var pending = terminal.SubmitCommand.ExecuteAsync(null);
        terminal.SelectTarget(twin);
        Wait(pending);
        Check(terminal.Target?.Contact?.Id == twin.Id && radio.RemoteCommandCount == ++count &&
              terminal.Lines.Last().Text.Contains(relay.PublicKeyHex[..8]) &&
              !terminal.Lines.Last().Text.Contains(twin.PublicKeyHex[..8]),
            "A delayed result remains labelled with the original destination");
        terminal.SelectTarget(relay);
        terminal.Input = "advert.zerohop";
        Wait(terminal.SubmitCommand.ExecuteAsync(null));
        Check(radio.RemoteCommandCount == ++count && terminal.Lines.Last().Kind == CliLineKind.Error,
            "Unverified simulator firmware receives the version query only");
        admin.CliInput = "advert.zerohop";
        Wait(admin.SendCliCommand.ExecuteAsync(null));
        Check(radio.RemoteCommandCount == ++count && dialogs.Count == prompts, "Inline local advert also fails closed");
        Wait(admin.LocalAdvertCommand.ExecuteAsync(null));
        Check(radio.RemoteCommandCount == ++count && dialogs.Count == prompts, "Local advert shortcut checks firmware");
        terminal.Input = "get radio";
        terminal.ToggleFavouriteCommand.Execute(null);
        admin.Reattach();
        Check(admin.CliInput == "advert.zerohop", "Reopening the manager retains a rejected ordinary draft");
        admin.CliInput = "";
        Check(admin.CliChoices.Contains("get radio") && admin.CliChoices[0] == "get radio" &&
            radio.RemoteCommandCount == count, "Full terminal favourite is available in Manage Repeater without sending");
        admin.CliInput = "get tx";
        admin.ToggleFavouriteCommand.Execute(null);
        terminal.OnShown();
        Check(terminal.Favourites.Contains("get tx"), "Inline favourite available in full terminal");
        terminal.SelectTarget(twin);
        Check(terminal.Favourites.Length == 0, "Same-name repeater has its own favourite list");
        terminal.SelectTarget(relay);
        terminal.Input = "password test-credential";
        Check(!terminal.CanFavourite, "Sensitive commands cannot be made favourites");
        terminal.Input = "";
        int beforeBatch = terminal.Lines.Count;
        var loading = admin.LoadSettingsCommand.ExecuteAsync(null);
        var deadline = DateTime.UtcNow.AddSeconds(8);
        while (radio.RemoteCommandCount < count + 3 && DateTime.UtcNow < deadline) pump(20);
        Check(admin.ReadingSettings && !string.IsNullOrWhiteSpace(admin.SettingsProgress) &&
              admin.SettingsProgress.Contains("12"), "Settings progress shows the full batch size");
        admin.StopReadingCommand.Execute(null);
        Wait(loading);
        Check(radio.RemoteCommandCount == count + 3 && !admin.Busy && !admin.ReadingSettings &&
            admin.KnowsName && !admin.KnowsRepeat &&
            admin.SettingChecks.Any(r => r.Query == "get repeat"), "Stop keeps finished reads and marks missing values unknown");
        count = radio.RemoteCommandCount;
        Wait(admin.ApplyRepeatCommand.ExecuteAsync(null));
        Check(radio.RemoteCommandCount == count, "Unknown repeat mode cannot be written");
        Wait(admin.RetrySettingCommand.ExecuteAsync("get repeat"));
        Check(radio.RemoteCommandCount == ++count && admin.KnowsRepeat && admin.SetRepeat, "Retry asks for just one field");
        admin.SetRepeat = false;
        Wait(admin.ApplyRepeatCommand.ExecuteAsync(null));
        Check(radio.RemoteCommandCount == ++count && dialogs.Count == prompts &&
            admin.SettingChecks.Any(r => r.Query == "get repeat" && r.Action == L.T("Verify")), "Changed setting offers read-back");
        Wait(admin.RetrySettingCommand.ExecuteAsync("get repeat"));
        Check(radio.RemoteCommandCount == ++count && admin.SetRepeat && admin.Message!.Contains(L.T("Repeat packets")),
            "Read-back uses the reported value without repeating the write");
        pump(40);
        Check(terminal.Lines.Count == beforeBatch, "Automatic settings reads do not appear in the other console");
        terminal.Input = "advert.zerohop extra";
        Wait(terminal.SubmitCommand.ExecuteAsync(null));
        Check(radio.RemoteCommandCount == count && terminal.Input.Length > 0, "Malformed zero-hop request cannot become a flood");
        settings.RepeaterCommandMode = 0;
        dialogs.Accept = false;
        Wait(admin.RebootCommand.ExecuteAsync(null));
        Check(dialogs.Count == prompts + 1 && radio.RemoteCommandCount == count, "Re-enabling confirmation blocks a declined reboot");
        dialogs.Accept = true;
        terminal.Input = "advert.zerohop";
        Wait(terminal.SubmitCommand.ExecuteAsync(null));
        Check(dialogs.Count == prompts + 2 && radio.RemoteCommandCount == ++count &&
              terminal.Lines.Last().Kind == CliLineKind.Error, "Confirmed adverts also require verified firmware");
        terminal.Input = "";
        var local = terminal.Targets.First(t => t.IsLocal);
        terminal.Target = local;
        settings.RepeaterCommandMode = 1;
        terminal.Input = "reboot";
        Wait(terminal.SubmitCommand.ExecuteAsync(null));
        Check(terminal.Lines.Last().Text.Contains("y") && core.IsConnected, "Local radio still needs its own confirmation");
        terminal.SelectTarget(relay);
        var view = new CliView { DataContext = terminal };
        var window = new Window { Width = 360, Height = 740, Content = view };
        window.Show();
        try
        {
            pump(120);
            using var frame = window.CaptureRenderedFrame()!;
            frame.Save(Path.Combine(outDir, "terminal-compact.png"));
            var picker = view.FindControl<ComboBox>("FavouritePicker")!;
            picker.SelectedIndex = 0;
            pump(30);
            Check(terminal.Input == "get tx" && radio.RemoteCommandCount == count, "Picking a favourite only edits the draft");
            void KeyStroke(Key key)
            {
                window.KeyPress(key, RawInputModifiers.None, PhysicalKey.None, null);
                window.KeyRelease(key, RawInputModifiers.None, PhysicalKey.None, null);
                pump(60);
            }
            var input = view.FindControl<TextBox>("InputBox")!;
            input.Focus();
            terminal.Input = "get radi";
            pump(40);
            KeyStroke(Key.Tab);
            Check(terminal.Input == "get radio" && input.IsFocused, "Tab completes the draft");
            KeyStroke(Key.Escape);
            Check(terminal.Input.Length == 0, "Escape clears the draft");
            terminal.Input = "get ";
            pump(40);
            KeyStroke(Key.Tab);
            Check(!input.IsFocused && radio.RemoteCommandCount == count, "Tab leaves an ambiguous prefix without sending");
        }
        finally { window.Close(); manager.Detached(); }

        var remote = core.Remote.GetOrCreateSession(relay);
        Wait(core.Remote.LogoutAsync(remote));
        pump(80);
        terminal.Input = "reboot";
        Wait(terminal.SubmitCommand.ExecuteAsync(null));
        Check(terminal.Input == "reboot" && terminal.Lines.Last().Kind == CliLineKind.Error &&
              radio.RemoteCommandCount == count, "No confirmation does not bypass sign-in");

        foreach (var width in new[] { 360, 980 })
        {
            var page = new SettingsView { DataContext = settings };
            var shell = new Window { Width = width, Height = 740, Content = page };
            shell.Show();
            try
            {
                settings.ShowSetting("RepeaterCommandMode");
                pump(250);
                var picker = page.FindControl<ComboBox>("RepeaterCommandMode")!;
                Check(picker.IsEffectivelyVisible && picker.SelectedIndex == 1 &&
                    Avalonia.Automation.AutomationProperties.GetName(picker) == L.T("Repeater commands") &&
                    Avalonia.Automation.AutomationProperties.GetHelpText(picker) == L.T("Applies to all repeaters, including restarts and resets."),
                    $"Visible and labelled confirmation mode at {width}");
                picker.SelectedIndex = 0;
                pump(40);
                Check(core.Settings.Current.ConfirmRepeaterCommands, "Selecting Confirm sends enables prompts");
                picker.SelectedIndex = 1;
                pump(40);
                Check(!core.Settings.Current.ConfirmRepeaterCommands, "Selecting No confirmation disables prompts");
                using var shot = shell.CaptureRenderedFrame()!;
                shot.Save(Path.Combine(outDir, $"confirmation-{width}.png"));
            }
            finally { shell.Close(); }
        }
    }
}
