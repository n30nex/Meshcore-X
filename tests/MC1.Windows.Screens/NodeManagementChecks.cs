using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.VisualTree;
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
        admin.StatusRows.Add(new("Packets received", "2,156 (flood 1,946 · direct 210)"));
        admin.StatusRows.Add(new("Packets sent", "785 (flood 621 · direct 164)"));
        admin.TelemetryRows.Add(new("Temperature", "18.5 °C"));
        admin.Neighbours.Add(new("Pine Ridge", "3400", "2 minutes ago", 8.5, "8.5 dB", "#22A06B"));
        admin.Acl.Add(new("Maple Base", "A90F", "Admin"));
        admin.SettingsLoaded = admin.SetRepeat = true;
        admin.SetName = admin.Title;
        admin.SetLat = "43.4600";
        admin.SetLon = "-80.5100";
        admin.SetOwnerInfo = "Waterloo Region";
        admin.SetFrequency = "910.525";
        admin.SetBandwidth = "62.5";
        admin.SetSf = "7";
        admin.SetCr = "5";
        admin.SetTx = "20";
        admin.SetAdvertInterval = "60";
        admin.SetFloodAdvertInterval = "12";
        admin.SetFloodMax = "4";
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
                    var controls = view.GetVisualDescendants().OfType<Control>()
                        .Where(c => c.IsEffectivelyVisible && c is Button { Command: not null } or TextBox).ToArray();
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
}
