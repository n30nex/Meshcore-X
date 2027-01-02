using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using MC1.Core.Models;
using MC1.Core.Services;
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
        // The harness runs on a desktop runtime. Use the same defaults as a new phone.
        AppHost.Core.Settings.Update(s =>
        {
            s.ChatFontSize = AppSettings.PhoneChatSize;
            s.BubbleSpacing = AppSettings.PhoneBubbleSpacing;
        });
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
            MapThemeChecks.CheckHome(window, vm.Map, pump, Check);
            shell.IsForeground = false;
            Check(!AppHost.Core.Messages.AppIsForeground && !vm.Home.Regional.IsRunning && !vm.HealthClockRunning,
                "A sleeping phone stops Home and connection refreshes and preserves unread arrivals");
            shell.IsForeground = true;
            Check(AppHost.Core.Messages.AppIsForeground && vm.Home.Regional.IsRunning && vm.HealthClockRunning,
                "Resuming restarts Home and the connection clock");
            // Select the tab before simulating BLE support so the fixture never starts a scan.
            var connect = new ConnectViewModel { TabIndex = 0, BluetoothSupported = true };
            var prompt = dialogs.ShowDialog(connect, "Connect to a radio");
            pump(200);
            Check(window.GetVisualDescendants().OfType<MC1.Windows.Views.Mobile.Connect>().Any(),
                "Phone uses its compact radio picker");
            Capture("connect");
            connect.BleDevices.Add(new BleDeviceRow { Address = "001122334455", Name = "Maple Base", Signal = "-54 dBm" });
            connect.SelectedBle = connect.BleDevices[0];
            Capture("scan");
            Check(Named("ScanAction") is Button { IsEffectivelyVisible: true } scan && scan.Bounds.Height >= 48,
                "Bluetooth scan has a phone-sized tap target");
            connect.SelectTcp();
            pump(150);
            Check(Named("TcpHost") is TextBox { IsEffectivelyVisible: true } &&
                  Named("TcpAction") is Button { IsEffectivelyVisible: true } tcp && tcp.Bounds.Height >= 48 &&
                  tcp.Command == connect.ConnectTcpCommand && !connect.IsScanning,
                  "Phone TCP action opens without a Bluetooth scan and accepts a pasted host");
            Capture("tcp");
            connect.BluetoothSupported = false;
            pump(100);
            var tabs = window.GetVisualDescendants().OfType<MC1.Windows.Views.Mobile.Connect>().Single()
                .GetVisualDescendants().OfType<TabControl>().Single();
            Check(tabs.Items[0] is TabItem { IsVisible: false } && tabs.SelectedIndex == 2 &&
                  Named("TcpAction").IsEffectivelyVisible && !connect.IsScanning,
                "Without BLE hardware, the phone hides Bluetooth and keeps TCP available");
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
            Until(() => vm.Chats.Active is { Key: "ch:2" } thread && thread.Messages.Any(m => m.Id == "m3" && m.ShowReceptionBadge), "Open #ykf");
            Capture("thread");
            var chat = vm.Chats.Active!;
            var match = chat.Messages.Single(m => m.Id == "m3");
            T Part<T>(MessageItemViewModel item, string cls) where T : Control =>
                window.GetVisualDescendants().OfType<T>().Single(t => t.DataContext == item && t.Classes.Contains(cls));
            var meta = Part<Border>(match, "messageMeta");
            var sender = Part<TextBlock>(match, "sender");
            var body = Part<Grid>(match, "messageBody");
            var badge = Part<Button>(match, "reception");
            Check(chat.ChatFontSize == 13 && chat.BubbleMargin.Bottom == 4 && body.Bounds.Height is >= 48 and <= 62,
                "A short message uses a compact layout with a full-size tap area");
            Check(sender.Bounds.Right <= meta.Bounds.Left && sender.Bounds.Bottom > meta.Bounds.Top &&
                  Part<TextBlock>(match, "receiptNumber").Text == "2",
                "Name, numeric local path count and time share one line without an avatar gutter");
            var local = match.ReceptionBadge;
            match.ReceptionBadge = new("12 Beacon stations", "Reception report", Matched: true, Count: 12);
            pump(100);
            Check(Part<TextBlock>(match, "receiptNumber").Text == "12" &&
                Avalonia.Automation.AutomationProperties.GetName(badge)?.Contains("12 Beacon stations") == true,
                "A numeric Beacon badge keeps the full screen reader description");
            Tap(badge);
            Until(() => chat.InspectionOpen, "Tapping the compact count opens reception");
            shell.HandleBack();
            match.ReceptionBadge = local;
            pump(160);
            Tap(window.GetVisualDescendants().OfType<MessageText>().Single(t => t.DataContext == match));
            Until(() => chat.InspectionOpen && chat.Reception is { Busy: false, Timeline.Count: 2 },
                "Tap a #ykf message to see two local receptions");
            Capture("inspector");
            var reception = chat.Reception;
            foreach (var arrival in reception!.Timeline)
            {
                reception.FocusArrivalCommand.Execute(arrival);
                Check(arrival.Highlighted && reception.Selected == arrival && reception.Timeline.Count(r => r.Highlighted) == 1,
                    "Select exactly one path in the Android packet timeline");
            }
            Capture("route");
            reception.ShowAllCommand.Execute(null);
            shell.IsForeground = false;
            shell.IsForeground = true;
            shell.IsForeground = true;
            Check(chat.InspectionOpen && ReferenceEquals(chat.Reception, reception),
                "Returning to an inspected message preserves the selected packet");
            Check(shell.HandleBack() && !chat.InspectionOpen, "Back closes reception details");
            // Display-only samples. Never transmit or persist these synthetic messages.
            MessageItemViewModel Sample(string name, string text, bool outgoing, int count)
            {
                var row = MessageItemViewModel.From(new MessageRecord
                {
                    SenderName = name, Text = text, ChannelIndex = 2, Timestamp = DateTimeOffset.UtcNow.ToUnixTimeSeconds(),
                    Direction = (int)(outgoing ? MessageDirection.Outgoing : MessageDirection.Incoming),
                    Status = (int)MessageStatus.Sent, IsRead = true
                }, chat);
                row.ShowSender = !outgoing;
                row.ReceptionBadge = new($"{count} Beacon stations", "Reception report", Matched: true, Count: count);
                chat.Messages.Add(row);
                return row;
            }
            // Pause the live local RX scan while rendering the test-only Beacon counts.
            shell.IsForeground = false;
            var sent = Sample("", "Great! I’ll try again from the bridge.", true, 12);
            var longer = Sample("Waterloo Region Trail Station", "We can hear you all the way across the river. Signal is steady here.", false, 123);
            foreach (var width in new[] { 320, 390, 430 })
            {
                window.Width = width;
                Capture("thread-" + width);
                var title = Part<TextBlock>(longer, "sender");
                var header = Part<Border>(longer, "messageMeta");
                var row = Part<Grid>(longer, "messageBody");
                Check(title.Bounds.Width > 60 && title.Bounds.Right <= header.Bounds.Left + 1 &&
                      header.Bounds.Right <= row.Bounds.Width + 1 && row.Bounds.Width <= width &&
                      !Part<Border>(sent, "delivery").IsEffectivelyVisible &&
                      Part<TextBlock>(longer, "receiptNumber").Text == "123",
                    $"Long names leave space for the count and time at {width}");
            }
            chat.Messages.Remove(longer);
            chat.Messages.Remove(sent);
            shell.IsForeground = true;
            window.Width = 360;
            chat.AdvancedMode = true;
            Capture("thread-advanced");
            Check(meta.Bounds.Top >= Part<Border>(match, "bubble").Bounds.Bottom - 1, "Advanced signal chips get a separate line");
            chat.AdvancedMode = false;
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
            var avatar = Named("ThreadAvatar");
            var jump = Named("JumpButton");
            var scroll = (ScrollViewer)Named("Scroller");
            var composerWidth = Named("Composer").Bounds.Width;
            var samples = Enumerable.Range(1, 20).Select(i => Sample("Trail", $"Update {i}", false, 1)).ToList();
            pump(300);
            var point = scroll.TranslatePoint(new Point(30, 80), window)!.Value;
            window.MouseMove(point);
            window.MouseWheel(point, new Vector(0, 10));
            pump(220);
            Check(jump.IsEffectivelyVisible && jump.Bounds.Width >= 48 && jump.Bounds.Height >= 48 &&
                  jump.TranslatePoint(new Point(0, jump.Bounds.Height), scroll) is { Y: <= 0 } &&
                  avatar.Opacity == 0 && Math.Abs(Named("Composer").Bounds.Width - composerWidth) <= 1,
                "Jump to latest fits in the phone header without covering messages or shrinking the composer");
            window.MouseWheel(point, new Vector(0, 500));
            pump(200);
            Check(scroll.Offset.Y <= 1 && jump.IsEffectivelyVisible, "The phone jump button remains available at the start of history");
            Tap(jump);
            pump(180);
            Check(!jump.IsVisible && avatar.Opacity == 1 && scroll.Extent.Height - scroll.Offset.Y - scroll.Viewport.Height <= 1,
                "Tapping the phone header arrow catches up and restores the channel icon");
            foreach (var sample in samples) chat.Messages.Remove(sample);
            pump(100);
            Check(shell.HandleBack() && vm.Chats.Active == null, "Back closes the thread");

            Dock(Page.Contacts);
            Capture("contacts");
            var types = (ComboBox)Named("ContactTypePicker");
            Check(types.IsEffectivelyVisible && types.ItemCount == 7 && types.Bounds.Height >= 48 &&
                  types.Bounds.Top == Named("ContactQuery").Bounds.Top &&
                  types.TranslatePoint(new Point(types.Bounds.Width, 0), window) is { X: > 330 and <= 360 },
                "Contact type menu fits beside search and fills the available row");
            window.Width = 320;
            types.SelectedItem = ContactTypeFilter.Companions;
            Capture("contacts-narrow");
            Check(Named("ContactQuery").Bounds.Width >= 115 && types.Bounds.Width >= 100,
                "Search stays usable with a long filter name on a narrow phone");
            window.Width = 360;
            types.SelectedItem = ContactTypeFilter.Repeaters;
            pump(100);
            Check(vm.Contacts.TypeFilter == ContactTypeFilter.Repeaters, "Phone type menu filters the directory");
            types.SelectedItem = ContactTypeFilter.All;
            pump(100);
            vm.Contacts.Select("relay");
            Capture("profile");
            Check(shell.HandleBack() && vm.Contacts.Detail == null, "Back closes a contact");
            Dock(Page.Map);
            Capture("map");
            var styles = (ComboBox)Named("MapStylePicker");
            Check(styles.IsEffectivelyVisible && styles.Bounds.Height >= 44, "Map themes are within reach with tools closed");
            var initialLayer = vm.Map.SelectedLayer;
            styles.SelectedItem = vm.Map.Layers.Single(l => l.Id == "Liberty");
            pump(180);
            Check(vm.Map.LayerId == "Liberty" && AppHost.Core.Settings.Current.MapLayer == "Liberty",
                "Phone style picker switches to Liberty and saves the selection");
            Capture("liberty");
            styles.SelectedItem = vm.Map.Layers.Single(l => l.Id == "Dark");
            pump(180);
            Check(vm.Map.LayerId == "Dark", "Switching from Liberty to Dark doesn't need a restart");
            Capture("dark");
            Dock(Page.Home);
            Check(((MC1.Windows.Controls.MapControl)Named("RecentActivityMap")).LayerId == "Dark",
                "Returning to Home uses the style chosen on Map");
            Dock(Page.Map);
            ((ComboBox)Named(styles.Name!)).SelectedItem = initialLayer;
            vm.Map.ShowRegional = true;
            shell.IsForeground = false;
            Check(!vm.Map.Regional.IsRunning, "No background regional map polling");
            shell.IsForeground = true;
            Check(vm.Map.Regional.IsRunning, "Map refresh resumes after returning");
            vm.Map.ShowRegional = false;
            Tap(Named("ShowTools"));
            Capture("map-tools");
            window.Width = 320;
            vm.Map.SelectPresetCommand.Execute(MapPreset.Coverage);
            vm.Map.CoverageMode = 2;
            var history = vm.Map.ToggleHistoryCommand.ExecuteAsync(null);
            Until(() => history.IsCompletedSuccessfully && vm.Map.HistoryOpen, "Open survey history");
            Capture("survey-history");
            PacketReplayChecks.CheckSurveyLayout(window, Check);
            vm.Map.SelectPresetCommand.Execute(MapPreset.Explore);
            window.Width = 360;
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
                        if (section.Id == "appearance") CheckAppearance();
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

        void CheckAppearance()
        {
            var settings = vm.Settings;
            var page = Named("Setting_Palette").GetVisualAncestors().OfType<StackPanel>().First();
            var picker = (ComboBox)Named("CompactCategory");
            Check(picker.IsEffectivelyVisible && Equals(picker.SelectedItem, settings.SelectedCategory) && page.IsEffectivelyVisible,
                "The phone settings picker opens Appearance");
            var width = window.Width;
            var expanded = settings.ShowAllPalettes;
            try
            {
                window.Width = 320;
                settings.ShowAllPalettes = false;
                Capture("settings-appearance-narrow");
                var buttons = page.GetVisualDescendants().OfType<Button>();
                var toggle = buttons.Single(b => b.Command == settings.TogglePalettesCommand);
                var replay = buttons.Single(b => b.Command == settings.PlayStartupAnimationCommand);
                var tiles = buttons.Where(b => b.DataContext is PaletteChoice);
                Check(tiles.Count() == 6 && Fits(replay) && Fits(toggle) && tiles.All(Fits),
                    "Preview, replay and quick themes fit a 320-wide phone");
                Tap(toggle);
                Capture("settings-appearance-all");
                Check(tiles.Count() == settings.PaletteOptions.Count && tiles.All(b => b.Bounds.Height >= 48 && Fits(b)) &&
                      page.GetVisualDescendants().OfType<SettingRow>().Where(r => r.IsEffectivelyVisible)
                          .All(row => row.Content is { } control && Fits(control)),
                    "All theme buttons and appearance controls stay within the phone width");
            }
            finally
            {
                settings.ShowAllPalettes = expanded;
                window.Width = width;
            }

            bool Fits(Control control) => control.Bounds.Width > 0 &&
                control.TranslatePoint(default, window) is { } origin &&
                origin.X >= 0 && origin.X + control.Bounds.Width <= window.ClientSize.Width + 1;
        }

        void Capture(string name)
        {
            pump(140);
            // Optional offline screenshots include a cold vector render on worker threads.
            if (name is "home" or "liberty" or "dark" && Directory.Exists(Environment.GetEnvironmentVariable("MC1_MVT_SEED")))
                pump(1500);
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
