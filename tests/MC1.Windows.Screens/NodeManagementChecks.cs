using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using MC1.Core.Models;
using MC1.Core.Services;
using MC1.Core.Utilities;
using MC1.Windows;
using MC1.Windows.Services;
using MC1.Windows.ViewModels;
using MC1.Windows.Views;

internal static class NodeManagementChecks
{
    public static void Run(string outDir, string theme, Action<int> pump)
    {
        // Populate the retained workspace directly. Never log in or send a radio command.
        var relay = AppHost.Core.Db.GetContact("relay")!;
        var now = DateTimeOffset.UtcNow;
        foreach (int hours in new[] { 2, 72, 336, 840 })
            AppHost.Core.Db.SaveSnapshot(new()
            {
                RadioId = relay.RadioId, PublicKey = relay.PublicKey, BatteryMv = 3890,
                CapturedAt = now.AddHours(-hours).ToUnixTimeMilliseconds()
            });
        var model = new NodeManagementViewModel(relay);
        var admin = model.Admin;
        admin.IsAdmin = admin.IsLoggedIn = true;
        admin.SessionText = "Signed in as admin";
        admin.RouteText = "2 hops · 34 → 42";
        admin.StatusUpdated = "Updated 14:32";
        admin.StatusRows.Add(new("Battery", "4.06 V (~87%)"));
        admin.StatusRows.Add(new("Uptime", "12 days 3 hours"));
        admin.StatusRows.Add(new("Noise floor", "−112 dBm"));
        admin.StatusRows.Add(new("Last RSSI / SNR", "−95 dBm · 8.5 dB"));
        admin.PacketRows.Add(new("Packets received", "2,156 (flood 1,946 · direct 210)"));
        admin.PacketRows.Add(new("Packets sent", "785 (flood 621 · direct 164)"));
        admin.TelemetryRows.Add(new("Temperature", "18.5 °C"));
        admin.Neighbours.Add(new("Pine Ridge", "3400", "2 minutes ago", 8.5, "8.5 dB", "#22A06B"));
        void SeedReadings()
        {
            string[] replies = ["v1.19.0", admin.Title, "910.525,62.5,7,5", "20", "on", "60", "12", "4",
                "43.4600", "-80.5100", "Waterloo Region", "14:32 - 15/12/2026 UTC"];
            foreach (var (query, reply) in RemoteNodeService.RepeaterSettingQueries.Zip(replies))
                if (!admin.AcceptReading(query, CliResponse.Parse(reply, query)))
                    throw new InvalidOperationException($"Unreadable fixture value for {query}");
            admin.ShowReadings();
        }
        if (admin.BatterySeries.Count != 0) throw new InvalidOperationException("Overview loaded history");
        admin.CliLines.Add(new("> get radio", CliLineKind.Input));
        admin.CliLines.Add(new("910.525,62.5,7,5", CliLineKind.Output));

        foreach (int width in new[] { 920, 360, 320 })
        {
            var mobile = width <= 360 ? new MobileDialogs(new Grid()) : null;
            var window = new Window { Width = width, Height = 740,
                Content = (Control?)mobile ?? new ContentControl { Content = model } };
            window.Show();
            try
            {
                if (mobile != null) _ = mobile.ShowDialog(model, $"Manage {admin.Title}");
                pump(200);
                var view = window.GetVisualDescendants().OfType<NodeManagementView>().Single();
                var tabs = view.FindControl<TabControl>("Sections")!;
                var picker = view.FindControl<SelectingItemsControl>("SectionPicker")!;
                if (view.ActualThemeVariant != Application.Current!.ActualThemeVariant ||
                    picker.IsEffectivelyVisible != (mobile != null))
                    throw new InvalidOperationException($"Incorrect theme or section navigation at {width}");

                var reads = view.FindControl<UniformGrid>("ReadActions")!;
                var actions = view.FindControl<UniformGrid>("AdminActions")!;
                if (reads.Columns != (mobile == null ? 4 : 2) || actions.Columns != reads.Columns ||
                    reads.Children.Count != 4 || actions.Children.Count != 4 || !actions.IsEffectivelyVisible)
                    throw new InvalidOperationException($"Missing overview actions at {width}");
                var commands = actions.Children.OfType<Button>().Select(b => b.Command).ToArray();
                if (!commands.Contains(admin.ReadClockCommand) || !commands.Contains(admin.SyncClockCommand) ||
                    !commands.Contains(admin.LocalAdvertCommand) || !commands.Contains(admin.SendAdvertCommand))
                    throw new InvalidOperationException("Incorrect admin shortcuts");
                admin.IsAdmin = false;
                pump(50);
                if (actions.IsEffectivelyVisible || !reads.IsEffectivelyVisible || admin.CanEditSettings)
                    throw new InvalidOperationException("Guest controls expose admin shortcuts");
                admin.IsAdmin = true;
                SeedReadings();
                admin.Busy = true;
                pump(50);
                if (reads.IsEnabled || actions.IsEnabled) throw new InvalidOperationException("Busy shortcuts enabled");
                admin.Busy = false;
                pump(50);
                // The offline fixture rejects the read. Still navigate to the requested panel, using the same picker.
                if (AppHost.Core.IsConnected) throw new InvalidOperationException("Expected an offline fixture");
                foreach (var (name, expected) in new[] { ("QuickTelemetry", 2), ("QuickNeighbours", 3) })
                {
                    view.FindControl<Button>(name)!.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
                    pump(50);
                    if (tabs.SelectedIndex != expected || picker.SelectedIndex != expected || string.IsNullOrEmpty(admin.Message))
                        throw new InvalidOperationException($"Quick read {name} failed at {width}");
                    admin.Message = null;
                    tabs.SelectedIndex = 0;
                    pump(50);
                }

                // The sensor-only tab (index 6) must be hidden for a repeater.
                if (((TabItem)tabs.Items[6]!).IsVisible || ((ComboBoxItem)picker.Items[6]!).IsVisible)
                    throw new InvalidOperationException("Sensor controls leaked into repeater management");
                int[] sections = [0, 1, 2, 3, 4, 5, 7];
                foreach (int index in sections)
                {
                    if (mobile != null) picker.SelectedIndex = index;
                    else tabs.SelectedIndex = index;
                    pump(100);
                    if (tabs.SelectedIndex != index)
                        throw new InvalidOperationException($"Cannot open section {index} at {width}");
                    if (index == 1 && mobile == null) CheckHistoryPicker(window, view, admin, pump);
                    if (index == 2 && (admin.BatterySeries.Count != 0 || admin.PastTelemetry.Count != 0))
                        throw new InvalidOperationException("Inactive charts retained");
                    if (index == 4)
                    {
                        admin.AcceptReading("get repeat", new CliResponse.Error("timeout"));
                        admin.ShowReadings();
                        pump(60);
                        var toggle = view.FindControl<ToggleSwitch>("RepeatSwitch")!;
                        if (admin.KnowsRepeat || toggle.IsEffectivelyVisible || admin.SettingChecks.Single().Query != "get repeat")
                            throw new InvalidOperationException("Unknown repeat state has an editable switch");
                        if (width == 360)
                        {
                            using var partial = window.CaptureRenderedFrame()!;
                            partial.Save(Path.Combine(outDir, $"repeater-retry-{theme.ToLowerInvariant()}.png"));
                        }
                        admin.AcceptReading("get repeat", new CliResponse.RepeatMode(false));
                        admin.ShowReadings();
                        pump(60);
                        if (!toggle.IsEffectivelyVisible || toggle.IsChecked != false || admin.SettingChecks.Count != 0)
                            throw new InvalidOperationException("An explicit off value must be editable");
                        admin.MarkForVerification("set repeat on");
                        if (admin.SettingChecks.Single().Action != L.T("Verify")) throw new InvalidOperationException("Missing verification");
                        SeedReadings();
                        admin.Message = null;
                        pump(60);
                    }
                    if (index == 5) CheckAccessList(view, admin, pump);
                    var controls = view.GetVisualDescendants().OfType<Control>()
                        .Where(c => c.IsEffectivelyVisible && c is Button { Command: not null } or Button { Name: "QuickTelemetry" or "QuickNeighbours" } or TextBox).ToArray();
                    if (!controls.OfType<Button>().Any() || (index is 4 or 7 && !controls.OfType<TextBox>().Any()))
                        throw new InvalidOperationException($"Missing actions or fields in section {index} at {width}");
                    foreach (var control in controls)
                    {
                        var viewport = (Control?)control.FindAncestorOfType<ScrollViewer>() ?? view;
                        var x = control.TranslatePoint(default, viewport)!.Value.X;
                        if (control.Bounds.Width < 44 || x < -1 || x + control.Bounds.Width > viewport.Bounds.Width + 1)
                            throw new InvalidOperationException($"Clipped {control.Name ?? (control as Button)?.Content} in section {index} at {width}: x={x}, width={control.Bounds.Width}");
                    }
                    var shot = (width, index) switch
                    {
                        (920, 0) => "desktop-status", (360, 0) => "phone-status",
                        (360, 4) => "phone-settings", (360, 7) => "phone-console", _ => null
                    };
                    if (shot == null) continue;
                    using var frame = window.CaptureRenderedFrame() ?? throw new InvalidOperationException(shot);
                    frame.Save(Path.Combine(outDir, $"repeater-{shot}-{theme.ToLowerInvariant()}.png"));
                }
                if (mobile == null)
                {
                    window.Width = 480;
                    pump(100);
                    if (!picker.IsEffectivelyVisible || picker.SelectedIndex != 7 || tabs.SelectedIndex != 7)
                        throw new InvalidOperationException("Resizing lost the current management section");
                }
                Console.WriteLine($"PASS Manage repeater · 7 sections at {width} ({theme})");
            }
            finally
            {
                mobile?.DismissTop();
                window.Close();
            }
        }
        CheckClosedHistory(relay);
        // A repeater before 1.14 interprets the zero-hop command as a regular flood.
        foreach (var version in new[] { "v1.13.0 (Build: 2025)", "v1.14.0-beta", "ERR: unknown command", "", "1.14" })
            if (RemoteAdminWorkspace.SupportsLocalAdvert(version))
                throw new InvalidOperationException("Unsafe zero-hop advert on unverified firmware");
        if (!RemoteAdminWorkspace.SupportsLocalAdvert("v1.14.0 (Build: 2026)") ||
            !RemoteAdminWorkspace.SupportsLocalAdvert("> MeshCore v1.19.0"))
            throw new InvalidOperationException("Supported zero-hop advert blocked");
        var local = RemoteAdminWorkspace.QuickActionResult("advert.zerohop", "OK - zerohop advert sent");
        if (local == RemoteAdminWorkspace.QuickActionResult("advert.zerohop", "OK - Advert sent") ||
            local == RemoteAdminWorkspace.QuickActionResult("advert.zerohop", "ERR: unknown command") ||
            RemoteAdminWorkspace.QuickActionResult("clock sync", "OK") ==
            RemoteAdminWorkspace.QuickActionResult("clock sync", "(ERR: clock cannot go backwards)"))
            throw new InvalidOperationException("Unconfirmed local advert or clock change reported as successful");
        Console.WriteLine("PASS Quick reads, admin-only shortcuts and firmware responses");

        // Submission is deliberately blocked by the offline fixture.
        admin.CliInput = "password test-only";
        admin.SendCliCommand.ExecuteAsync(null).GetAwaiter().GetResult();
        if (admin.CliInput.Length != 0 || admin.CliLines.Any(l => l.Text.Contains("test-only")))
            throw new InvalidOperationException("Rejected credential remained in the console");
        admin.CliInput = "set wifi.pwd test-only";
        admin.SetGuestPassword = "test-only";
        model.Detached();
        if (admin.CliInput.Length != 0 || admin.SetGuestPassword.Length != 0 ||
            RemoteNodeService.RoomSettingQueries.Contains("get guest.password"))
            throw new InvalidOperationException("A closed settings panel retained or requested credentials");
        admin.CliInput = "get radio";
        model.Detached();
        if (admin.CliInput != "get radio") throw new InvalidOperationException("Lost an ordinary CLI draft");
        Console.WriteLine("PASS Sensitive drafts cleared while ordinary commands survive");

        CheckCompactConnection(pump);
        var fresh = new LoginViewModel(relay);
        var host = new ContentControl { Content = fresh };
        var login = new Window { Width = 440, Height = 360, Content = host };
        login.Show();
        try
        {
            void WaitForLogin(LoginViewModel vm)
            {
                for (int i = 0; i < 100 && vm.Busy; ++i) pump(20);
                if (vm.Busy) throw new InvalidOperationException("Password lookup did not finish");
                pump(100);
            }
            WaitForLogin(fresh);
            var field = login.GetVisualDescendants().OfType<TextBox>().Single(t => t.Name == "PasswordBox");
            if (!field.IsEffectivelyVisible || field.PasswordChar == '\0' || field.RevealPassword || fresh.Remember || fresh.HasSavedPassword)
                throw new InvalidOperationException("Expected a masked password field");
            using var frame = login.CaptureRenderedFrame() ?? throw new InvalidOperationException("Missing sign-in frame");
            frame.Save(Path.Combine(outDir, $"repeater-login-{theme.ToLowerInvariant()}.png"));
            AppHost.Core.Secrets.SetPassword(relay.PublicKey, "synthetic");
            var saved = new LoginViewModel(relay);
            host.Content = saved;
            login.Width = 320;
            WaitForLogin(saved);
            field = login.GetVisualDescendants().OfType<TextBox>().Single(t => t.Name == "PasswordBox");
            if (!saved.Remember || !saved.HasSavedPassword || field.Text != "synthetic" || field.RevealPassword || field.PasswordChar == '\0')
                throw new InvalidOperationException("Saved repeater login was not restored masked");
            saved.ForgetPasswordCommand.Execute(null);
            WaitForLogin(saved);
            if (saved.Remember || saved.HasSavedPassword || !string.IsNullOrEmpty(field.Text) ||
                AppHost.Core.Secrets.GetPassword(relay.PublicKey) != null)
                throw new InvalidOperationException("Forgetting a repeater login left a password behind");
            Console.WriteLine($"PASS Repeater sign-in, masked restore and forget ({theme})");
        }
        finally { login.Close(); }
    }

    private static void CheckClosedHistory(ContactRecord relay)
    {
        var db = AppHost.Core.Db;
        var now = DateTimeOffset.UtcNow;
        var contacts = new List<ContactRecord>();
        for (byte i = 1; i <= 20; i++)
        {
            var key = Enumerable.Repeat(i, 32).ToArray();
            key[0] = 0xa7;
            var node = new ContactRecord { RadioId = relay.RadioId, Name = $"Archive {i}",
                PublicKey = key, Type = relay.Type, TypeRaw = relay.TypeRaw };
            db.UpsertContact(node);
            contacts.Add(node);
            for (int day = 0; day < 30; day++)
                db.SaveSnapshot(new() { RadioId = node.RadioId, PublicKey = key, BatteryMv = 3950 - day,
                    NoiseFloor = -111, LastRssi = -97, LastSnr = 10, CapturedAt = now.AddDays(-day).ToUnixTimeMilliseconds() });
        }
        var memory = GC.GetTotalMemory(true);
        var timer = new System.Diagnostics.Stopwatch();
        foreach (bool warm in new[] { false, true })
        {
            timer.Reset();
            foreach (var node in contacts)
            {
                timer.Start();
                var model = new NodeManagementViewModel(node);
                timer.Stop();
                var admin = model.Admin;
                void AssertReleased()
                {
                    if (admin.BatterySeries.Count + admin.SnrSeries.Count + admin.NoiseSeries.Count + admin.PastTelemetry.Count != 0)
                        throw new InvalidOperationException("Idle manager retained chart data");
                }
                AssertReleased();
                if (warm && (admin.HistoryWindow != 2 || admin.CliInput != "get name"))
                    throw new InvalidOperationException("A reopened manager lost its range or draft");
                admin.HistoryWindow = 2;
                admin.CliInput = "get name";
                AssertReleased();
                var before = admin.Revision;
                admin.ShowHistory(true);
                admin.ShowHistory(true);
                if (admin.Revision != before + 1 || admin.BatterySeries.Single().Points.Count != 30)
                    throw new InvalidOperationException("Expected one 30-day chart load");
                model.Detached();
                AssertReleased();
            }
            Console.WriteLine($"PASS {(warm ? "Warm" : "Cold")} 20 managers × 30 days · overview model {timer.Elapsed.TotalMilliseconds / contacts.Count:F2} ms mean · retained managed delta {(GC.GetTotalMemory(true) - memory) / 1024} KiB · no retained chart points");
        }
    }

    private static void CheckHistoryPicker(Window window, NodeManagementView view, RemoteAdminWorkspace admin, Action<int> pump)
    {
        var picker = view.FindControl<ComboBox>("HistoryRangePicker")!;
        void Click(TopLevel root, Control control)
        {
            var point = control.TranslatePoint(new Point(22, control.Bounds.Height / 2), root)!.Value;
            root.MouseMove(point);
            root.MouseDown(point, MouseButton.Left);
            root.MouseUp(point, MouseButton.Left);
            pump(100);
        }

        // Exercise the actual popup. Assigning SelectedIndex alone misses pointer and focus regressions.
        foreach (var (index, count) in new[] { (1, 2), (2, 3), (0, 1) })
        {
            Click(window, picker);
            if (!picker.IsDropDownOpen) throw new InvalidOperationException("History menu did not open");
            var item = picker.ContainerFromIndex(index)!;
            Click(TopLevel.GetTopLevel(item)!, item);
            if (picker.IsDropDownOpen || picker.SelectedIndex != index || admin.HistoryWindow != index ||
                admin.BatterySeries.Single().Points.Count != count)
                throw new InvalidOperationException($"Incorrect History selection or chart for {admin.HistoryWindows[index]}");

            if (index != 2) continue;
            var tabs = view.FindControl<TabControl>("Sections")!;
            tabs.SelectedIndex = 5;
            pump(100);
            if (admin.BatterySeries.Count != 0 || admin.SnrSeries.Count != 0 || admin.NoiseSeries.Count != 0)
                throw new InvalidOperationException("Hidden History retains charts");
            tabs.SelectedIndex = 1;
            pump(100);
            if (!picker.IsEffectivelyVisible || picker.SelectedIndex != index || admin.HistoryWindow != index ||
                admin.BatterySeries.Single().Points.Count != count)
                throw new InvalidOperationException("History lost the 30-day selection after visiting Access list");
        }
        Console.WriteLine("PASS History menu · 7 days, 30 days, 24 hours with filtered readings and retained selection");
    }

    private static void CheckAccessList(NodeManagementView view, RemoteAdminWorkspace admin, Action<int> pump)
    {
        var button = view.FindControl<Button>("RequestAclButton")!;
        var hint = view.FindControl<Control>("AccessListSignInHint")!;
        var rows = view.FindControl<ItemsControl>("AccessListRows")!;
        void Check(bool enabled, bool signIn)
        {
            pump(50);
            if (button.IsEffectivelyEnabled != enabled || admin.RequestAclCommand.CanExecute(null) != enabled ||
                hint.IsEffectivelyVisible != signIn || rows.IsEffectivelyVisible == signIn)
                throw new InvalidOperationException($"Access list mismatch for login={admin.IsLoggedIn}, admin={admin.IsAdmin}, busy={admin.Busy}");
        }

        Check(true, false);
        admin.Busy = true;
        Check(false, false);
        admin.Busy = false;
        Check(true, false);
        admin.Acl.Add(new("Sample", "A001", "Guest"));
        admin.IsLoggedIn = false; // An old role flag alone must never unlock the list.
        Check(false, true);
        if (admin.Acl.Count != 0) throw new InvalidOperationException("Signed-out view kept access entries");
        admin.IsAdmin = false;
        admin.IsLoggedIn = true;
        Check(false, true);
        admin.RequestAclCommand.ExecuteAsync(null).GetAwaiter().GetResult();
        if (admin.Busy || admin.Message != L.T("Sign in as admin first."))
            throw new InvalidOperationException("A guest could invoke the access list command");
        admin.Message = null;
        admin.IsAdmin = true;
        Check(true, false);
        admin.Acl.Add(new("Sample", "A002", "Guest"));
        admin.IsAdmin = false;
        Check(false, true);
        if (admin.Acl.Count != 0) throw new InvalidOperationException("Demotion kept access entries");
        admin.IsAdmin = true;
        Check(true, false);
        Console.WriteLine("PASS Access list · signed out, guest, administrator, busy and revoked access");
    }

    private static void CheckCompactConnection(Action<int> pump)
    {
        var ble = new ConnectionTarget(ConnectionKind.Bluetooth, "112233445566", "Test companion");
        var tcp = new ConnectionTarget(ConnectionKind.Tcp, "192.0.2.10");
        var model = new ConnectViewModel { BluetoothSupported = true, HasRecent = true };
        model.BleDevices.Add(new BleDeviceRow { Address = ble.Address, Name = "Test companion" });
        model.Recent.Add(new(ble, tcp));
        model.Recent.Add(new(tcp, ble));
        model.TabIndex = 0;
        model.BleStatus = "Found 1 radio.";
        model.Error = "Could not connect. Check the PIN on the radio and retry.";
        model.ShowPairingHelp = true;
        var view = new ConnectView { DataContext = model };
        var window = new Window { Width = 560, Height = 515, Content = view };
        window.Show();
        try
        {
            pump(100);
            view.GetVisualDescendants().OfType<Expander>().Single().IsExpanded = true;
            pump(300);
            var buttons = view.GetVisualDescendants().OfType<Button>().Where(b => b.IsEffectivelyVisible).ToArray();
            var scan = buttons.Single(b => b.Command == model.ScanCommand);
            var connect = buttons.Single(b => b.Command == model.ConnectBluetoothCommand);
            var error = view.GetVisualDescendants().OfType<TextBlock>().First(t => t.Text == model.Error);
            double Top(Control c) => c.TranslatePoint(default, window)!.Value.Y;
            if (Top(scan) + scan.Bounds.Height > Top(connect) || Top(connect) + connect.Bounds.Height > Top(error))
                throw new InvalidOperationException("Expanded recents or pairing help overlap the Bluetooth controls");
            window.Width = 320;
            model.Host = "";
            model.SelectTcp();
            pump(150);
            if (model.TabIndex != 2 || model.Host != tcp.Address || model.Port != tcp.Port.ToString() || model.IsScanning)
                throw new InvalidOperationException("TCP shortcut lost the saved target or kept scanning");
            Console.WriteLine("PASS TCP shortcut restores saved host and port without scanning");
            var row = view.GetVisualDescendants().OfType<Button>().First(b => b.Command == model.ConnectRecentCommand);
            if (row.Bounds.Width < 140) throw new InvalidOperationException("Compact recent connection title was squeezed out");
            Console.WriteLine("PASS Expanded recents, pairing help and compact alternate links");
        }
        finally { window.Close(); }
    }
}
