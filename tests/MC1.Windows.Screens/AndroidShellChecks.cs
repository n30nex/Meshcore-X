using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using MC1.Windows;
using MC1.Windows.Controls;
using MC1.Windows.Services;
using MC1.Windows.ViewModels;
using MC1.Windows.Views;

internal static class AndroidShellChecks
{
    // dotnet run --project tests/MC1.Windows.Screens -- screens Dark android-shell
    // Uses WorkspaceChecks.Seed's offline fixture. Native Android, permissions and BLE need device tests.
    public static void Run(MainWindowViewModel vm, Action<int> pump, string outDir)
    {
        var shell = new MobileShell { DataContext = vm };
        var dialogs = new MobileDialogs(shell);
        AppHost.Dialogs = dialogs;
        AppHost.ShowOverlay = shell.ShowOverlayAsync;
        AppHost.ChangeLanguage = setting => shell.SwitchLanguage(setting);
        var window = new Window { Content = dialogs, Width = 360, Height = 740 };
        window.Show();
        try
        {
            pump(200);
            Check(!dialogs.DataTemplates.Any(t => t.Match(null)),
                "An empty radio preset does not open a nested region picker");
            using (var input = new MemoryStream([1, 2, 3, 4]))
            using (var output = new MemoryStream())
            {
                MobileDialogs.CopyImport(input, output, limit: 4).GetAwaiter().GetResult();
                Check(output.ToArray().SequenceEqual(input.ToArray()), "A document exactly at the import limit is accepted");
                input.Position = 0;
                output.SetLength(0);
                bool rejected = false;
                try { MobileDialogs.CopyImport(input, output, limit: 3).GetAwaiter().GetResult(); }
                catch (InvalidDataException) { rejected = true; }
                Check(rejected && output.Length == 0, "Oversized imports fail before writing an oversized chunk");
            }
            Capture("home");
            shell.IsForeground = false;
            Check(!AppHost.Core.Messages.AppIsForeground && !vm.Home.Regional.IsRunning && !vm.HealthClockRunning,
                "A sleeping phone stops Home and connection refreshes and preserves unread arrivals");
            shell.IsForeground = true;
            Check(AppHost.Core.Messages.AppIsForeground && vm.Home.Regional.IsRunning && vm.HealthClockRunning,
                "Resuming restarts Home and the connection clock");
            var connect = new ConnectViewModel { TabIndex = 0 };
            var prompt = dialogs.ShowDialog(connect, "Connect to a radio");
            pump(200);
            Check(window.GetVisualDescendants().OfType<MC1.Windows.Views.Mobile.Connect>().Any(),
                "Phone uses its compact radio picker");
            Capture("connect");
            connect.BleDevices.Add(new BleDeviceRow { Address = "001122334455", Name = "Maple Base", Signal = "-54 dBm" });
            connect.SelectedBle = connect.BleDevices[0];
            Capture("scan");
            Check(Named("ScanAction").Bounds.Height >= 48, "Bluetooth scan has a phone-sized tap target");
            dialogs.DismissTop();
            Until(() => prompt.IsCompleted, "Close the connection sheet");
            Tap(Named("More"));
            Check(vm.ConnectionOpen, "More opens the radio menu");
            Capture("menu");
            Check(shell.HandleBack() && !vm.ConnectionOpen, "Back dismisses the menu");
            Tap(Named("SearchButton"));
            vm.Search.Query = "Cedar";
            Capture("search");
            Check(shell.HandleBack() && !vm.Search.IsOpen, "Back closes search");

            Dock(Page.Chats);
            Capture("chats");
            vm.OpenConversation("ch:2");
            Until(() => vm.Chats.Active is { Key: "ch:2", HasLocalPair: true }, "Open #ykf");
            Capture("thread");
            var chat = vm.Chats.Active!;
            var match = chat.Messages.Single(m => m.Id == "m3");
            Tap(window.GetVisualDescendants().OfType<MessageText>().Single(t => t.DataContext == match));
            Until(() => chat.InspectionOpen && chat.Reception is { Busy: false, Timeline.Count: 2 },
                "Tap a #ykf message to see two local receptions");
            Capture("inspector");
            var reception = chat.Reception;
            shell.IsForeground = false;
            shell.IsForeground = true;
            shell.IsForeground = true;
            Check(chat.InspectionOpen && ReferenceEquals(chat.Reception, reception),
                "Returning to an inspected message preserves the selected packet");
            Check(shell.HandleBack() && !chat.InspectionOpen, "Back closes reception details");
            window.Height = 255;
            chat.Draft = "First line\nSecond line\nThird line\nFourth line";
            Capture("keyboard");
            Check(!Named("TabStrip").IsVisible, "Short viewport reserves room for the composer");
            var send = Named("SendButton");
            Check(send.Bounds.Width >= 48 && Named("PlusButton").Bounds.Height >= 48 &&
                  ((TextBox)Named("Composer")).MaxHeight <= 80 &&
                  send.TranslatePoint(new Point(0, send.Bounds.Height), window) is { Y: > 0 and <= 255 },
                "The keyboard leaves room for the composer and Send");
            chat.Draft = "";
            window.Height = 740;
            pump(100);
            Check(shell.HandleBack() && vm.Chats.Active == null, "Back closes the thread");

            Dock(Page.Contacts);
            Capture("contacts");
            vm.Contacts.Select("relay");
            Capture("profile");
            Check(shell.HandleBack() && vm.Contacts.Detail == null, "Back closes a contact");
            Dock(Page.Map);
            Capture("map");
            vm.Map.ShowRegional = true;
            shell.IsForeground = false;
            Check(!vm.Map.Regional.IsRunning, "No background regional map polling");
            shell.IsForeground = true;
            Check(vm.Map.Regional.IsRunning, "Map refresh resumes after returning");
            vm.Map.ShowRegional = false;
            Tap(Named("ShowTools"));
            Capture("map-tools");
            Check(shell.HandleBack() && vm.SelectedNav.Page == Page.Map, "Back dismisses map tools");
            vm.Map.ToggleDownloadPanelCommand.Execute(null);
            Capture("download");
            Check(shell.HandleBack() && !vm.Map.IsDownloadPanelOpen, "Back dismisses offline maps");

            foreach (var page in new[] { Page.Radio, Page.Settings, Page.Tools })
            {
                Tap(Named("More"));
                Tap(window.GetVisualDescendants().OfType<Button>().Single(b => b.Tag as string == page.ToString()));
                Check(vm.SelectedNav.Page == page, "More opens " + page);
                Capture(page.ToString());
                if (page == Page.Radio)
                {
                    var summary = Named("DeviceSummary").Bounds;
                    var status = Named("DeviceStatus").Bounds;
                    Check(summary.Width >= 240 && status.Top >= summary.Bottom,
                        "Radio name has a full row above battery and capacity");
                }
                if (page == Page.Settings)
                {
                    var previous = vm.Settings.SelectedCategory;
                    foreach (var section in vm.Settings.Categories)
                    {
                        vm.Settings.SelectedCategory = section;
                        Capture("settings-" + section.Id);
                    }
                    vm.Settings.SelectedCategory = previous;
                }
            }
            foreach (var tool in vm.Tools.Items)
            {
                vm.Tools.Selected = tool;
                Capture("tool-" + tool.Id);
                if (vm.Tools.Current is not RxLogViewModel log) continue;
                Tap(Named("Packets").GetVisualDescendants().OfType<ListBoxItem>().First());
                Capture("packet");
                Check(log.Selected != null && shell.HandleBack() && log.Selected == null, "RX log packet details");
                log.Paused = true;
                shell.IsForeground = false;
                shell.IsForeground = true;
                Check(log.Paused && log.Rows.Count > 0, "Returning to the RX log respects a manual pause");
                log.Paused = false;
                log.Search = "never-matches-an-rx-packet";
                Until(() => log.Rows.Count == 0 && Named("EmptyPackets").IsVisible, "An empty packet filter has a clear state");
                log.Search = "";
            }

            Dock(Page.Home);
            Check(!shell.HandleBack(), "Back on Home goes to Android");
            window.Width = 320;
            window.Height = 640;
            using var region = new RegionPickerViewModel(firstRun: true);
            var card = shell.ShowOverlayAsync(region);
            Capture("region");
            window.Height = 240;
            region.Search = "YKF";
            pump(100);
            Tap(Named("Regions").GetVisualDescendants().OfType<ListBoxItem>().Single());
            Capture("region-keyboard");
            var use = Named("UseRegion");
            Check(region.Selected?.Code == "YKF" && use.IsEffectivelyEnabled && use.IsEffectivelyVisible &&
                  use.TranslatePoint(new Point(0, use.Bounds.Height), window) is { Y: > 0 and <= 240 },
                "The use-region button is reachable while typing");
            shell.HandleBack();
            Until(() => card.IsCompleted, "Back closes the region picker");
            window.Height = 640;
            card = shell.ShowOverlayAsync(new WelcomeGuideViewModel(includeConnect: true));
            Capture("guide");
            shell.HandleBack();
            Until(() => card.IsCompleted, "Back closes the guide");
        }
        finally { window.Close(); }

        Control Named(string name) => window.GetVisualDescendants().OfType<Control>().Single(c => c.Name == name);

        void Capture(string name)
        {
            pump(140);
            using var frame = window.CaptureRenderedFrame() ?? throw new InvalidOperationException("No frame for " + name);
            frame.Save(Path.Combine(outDir, "android-" + name + ".png"));
        }

        void Tap(Control target)
        {
            var center = target.TranslatePoint(new Point(target.Bounds.Width / 2, target.Bounds.Height / 2), window)!.Value;
            window.MouseMove(center);
            window.MouseDown(center, MouseButton.Left);
            window.MouseUp(center, MouseButton.Left);
            window.MouseMove(new Point(1, 1));
            pump(120);
        }

        void Dock(Page page)
        {
            // Let any pending profile or inspection dismissal finish layout before hit testing.
            pump(150);
            Tap(Named("TabBar").GetVisualDescendants().OfType<ListBoxItem>()
                .Single(item => item.DataContext is NavItem tab && tab.Page == page));
            Check(vm.SelectedNav.Page == page, "Dock opens " + page);
        }

        void Until(Func<bool> condition, string description)
        {
            var end = Environment.TickCount64 + 5000;
            while (!condition() && Environment.TickCount64 < end) pump(50);
            Check(condition(), description);
        }

        static void Check(bool ok, string description)
        {
            if (!ok) throw new InvalidOperationException(description);
            Console.WriteLine("PASS " + description);
        }
    }
}
