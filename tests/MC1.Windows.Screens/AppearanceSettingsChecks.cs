using Avalonia;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MC1.Core.Services;
using MC1.Windows;
using MC1.Windows.Controls;
using MC1.Windows.ViewModels;
using MC1.Windows.Views;

internal static class AppearanceSettingsChecks
{
    // Called only by the isolated demo workspace. No radio or live profile needed.
    public static void Run(MainWindowViewModel main, Action<bool, string> check)
    {
        var vm = main.Settings;
        var saved = AppHost.Core.Settings.Current;
        var original = new
        {
            vm.SelectedCategory, vm.SelectedPalette, vm.Theme, vm.ShowAllPalettes, vm.OledBlack,
            vm.GlassIntensity, vm.BackgroundBrightness, vm.IconStyleIndex, vm.DensityIndex,
            vm.ReduceMotion, vm.LowPowerMode, vm.StartupAnimation, vm.AccentIsCustom, vm.BubbleIsCustom,
            vm.AccentColour, vm.BubbleColour, vm.WindowsHardwareAcceleration
        };
        try
        {
            vm.SearchQuery = "meshmapper light";
            check(vm.SearchResults.Any(t => t.Id == "Palette"), "Find a theme by its colour name");
            vm.ShowSetting("Palette");
            check(vm.IsAppearance && vm.VisiblePalettes.Count() == 20 && vm.RequestedSettingId == "Palette",
                "Search opens the full appearance picker");
            vm.TogglePalettesCommand.Execute(null);
            check(vm.VisiblePalettes.Count() == 6 && vm.VisiblePalettes.Any(p => p.Light),
                "Quick picks contain light and dark options");
            vm.ChoosePaletteCommand.Execute(vm.PaletteOptions.Single(p => p.Light));
            check(saved.Theme == "Light" && saved.PaletteId == "meshmapper_light", "Light swatch and mode agree");
            vm.ChoosePaletteCommand.Execute(vm.PaletteOptions.Single(p => p.Id == "arctic"));
            check(saved.Theme == "Dark" && saved.PaletteId == "arctic" &&
                vm.PaletteOptions.Single(p => p.Selected) == vm.SelectedPalette, "A dark swatch restores dark mode");
            vm.Theme = vm.Themes[3];
            check(saved.Theme == "Auto" && saved.PaletteId == "arctic", "Scheduling keeps the selected palette");

            vm.ResetAccentCommand.Execute(null);
            vm.ResetBubbleCommand.Execute(null);
            vm.AccentColour = Color.Parse("#A51155");
            vm.BubbleColour = Color.Parse("#87CEEB");
            check(saved.AccentHex == "#A51155" && saved.BubbleHex == "#87CEEB", "Independent custom colours persist");
            vm.ResetAccentCommand.Execute(null);
            check(saved.AccentHex is null && vm.BubbleIsCustom, "Resetting the accent keeps the custom bubble");
            vm.ResetBubbleCommand.Execute(null);
            check(saved.BubbleHex is null && vm.BubbleColour == vm.AccentColour, "Reset restores the palette bubble");

            vm.IconStyleIndex = 0;
            vm.DensityIndex = 1;
            vm.GlassIntensity = 35;
            vm.BackgroundBrightness = 55;
            vm.OledBlack = true;
            check(!saved.DuotoneIcons && saved.CompactLayout && saved.GlassIntensity == 35 &&
                  saved.BackgroundBrightness == 55 && saved.OledBlack, "Style, density and surface controls save");
            CheckInlineChoices(vm, check);
            vm.SearchQuery = "hardware acceleration";
            check(vm.SearchResults.Any(t => t.Id == "WindowsHardwareAcceleration") == OperatingSystem.IsWindows(),
                "Only Windows offers the graphics setting");
            vm.SearchQuery = "";
            foreach (bool enabled in new[] { true, false })
            {
                vm.WindowsHardwareAcceleration = enabled;
                var startup = new SettingsStore(AppPaths.Settings);
                var options = MC1.Windows.Program.WindowsOptions(startup.Current.WindowsHardwareAcceleration);
                check(startup.Current.WindowsHardwareAcceleration == enabled && options.OverlayPopups &&
                    (enabled ? options.RenderingMode is [Win32RenderingMode.AngleEgl, .., Win32RenderingMode.Software]
                             : options.RenderingMode is [Win32RenderingMode.Software]),
                    "Saved renderer selection keeps overlays and software fallback");
            }
            vm.StartupAnimation = false;
            vm.ReduceMotion = true;
            vm.LowPowerMode = true;
            check(!saved.StartupAnimation && saved.ReduceMotion && saved.LowPowerMode && !vm.MotionEnabled,
                "Motion and power controls save independently");
        }
        finally
        {
            vm.ChoosePaletteCommand.Execute(original.SelectedPalette);
            vm.Theme = original.Theme;
            vm.ShowAllPalettes = original.ShowAllPalettes;
            vm.OledBlack = original.OledBlack;
            vm.GlassIntensity = original.GlassIntensity;
            vm.BackgroundBrightness = original.BackgroundBrightness;
            vm.IconStyleIndex = original.IconStyleIndex;
            vm.DensityIndex = original.DensityIndex;
            vm.ReduceMotion = original.ReduceMotion;
            vm.LowPowerMode = original.LowPowerMode;
            vm.WindowsHardwareAcceleration = original.WindowsHardwareAcceleration;
            vm.StartupAnimation = original.StartupAnimation;
            if (original.AccentIsCustom) vm.AccentColour = original.AccentColour;
            else vm.ResetAccentCommand.Execute(null);
            if (original.BubbleIsCustom) vm.BubbleColour = original.BubbleColour;
            else vm.ResetBubbleCommand.Execute(null);
            vm.ShowCategory(original.SelectedCategory.Id);
        }
    }

    private static void CheckInlineChoices(SettingsViewModel settings, Action<bool, string> check)
    {
        settings.ShowCategory("appearance");
        var view = new SettingsView { DataContext = settings };
        var host = new Window { Width = 1024, Height = 640, Content = view };
        host.Show();
        void Layout()
        {
            Dispatcher.UIThread.RunJobs();
            host.UpdateLayout();
        }
        try
        {
            Layout();
            var prior = settings.SelectedPalette;
            var priorTheme = settings.Theme;
            settings.ShowAllPalettes = true;
            Layout();
            var swatches = view.GetVisualDescendants().OfType<SummaryButton>()
                .Where(button => button.DataContext is PaletteChoice).ToArray();
            check(swatches.Length == settings.PaletteOptions.Count && swatches.All(button =>
                    ControlAutomationPeer.CreatePeerForElement(button).GetName() == ((PaletteChoice)button.DataContext!).Name),
                "Every swatch exposes its theme name");
            foreach (var id in new[] { "meshmapper_light", "aurora" })
            {
                var tile = swatches.Single(b => ((PaletteChoice)b.DataContext!).Id == id);
                tile.Focus();
                host.KeyPress(Key.Space, RawInputModifiers.None, PhysicalKey.None, null);
                host.KeyRelease(Key.Space, RawInputModifiers.None, PhysicalKey.None, null);
                Layout();
                check(settings.SelectedPalette.Id == id && tile.Classes.Contains("selected") && tile.Bounds.Height >= 48,
                    "Keyboard activates the styled swatch for " + id);
                SummaryChecks.Run(host, check);
            }
            settings.ChoosePaletteCommand.Execute(prior);
            settings.Theme = priorTheme;
            settings.ShowAllPalettes = false;
            Layout();
            var scroll = view.FindControl<ScrollViewer>("PageScroller")!;
            var graphics = view.FindControl<SettingRow>("Setting_WindowsHardwareAcceleration")!;
            check(graphics.IsVisible == OperatingSystem.IsWindows(), "Hardware acceleration row follows the platform");
            var icons = (ListBox)view.FindControl<SettingRow>("Setting_DuotoneIcons")!.Content!;
            var density = (ListBox)view.FindControl<SettingRow>("Setting_CompactLayout")!.Content!;
            foreach (var width in new[] { 1024, 320 })
            {
                host.Width = width;
                Layout();
                var y = icons.TranslatePoint(default, scroll)!.Value.Y;
                scroll.Offset = new Vector(0, scroll.Offset.Y + y - 110);
                Layout();
                var before = icons.TranslatePoint(default, host)!.Value.Y;
                var second = icons.ContainerFromIndex(1)!;
                var point = second.TranslatePoint(new Point(second.Bounds.Width / 2, second.Bounds.Height / 2), host)!.Value;
                host.MouseMove(point);
                host.MouseDown(point, MouseButton.Left);
                host.MouseUp(point, MouseButton.Left);
                Layout();
                check(scroll.Offset.Y > 0 && settings.DuotoneIcons && icons.SelectedIndex == 1 &&
                      Math.Abs(icons.TranslatePoint(default, host)!.Value.Y - before) < 2,
                    $"Choosing Duotone keeps the scrolled row in place at {width}");
                second.Focus();
                host.KeyPress(Key.Left, RawInputModifiers.None, PhysicalKey.None, null);
                host.KeyRelease(Key.Left, RawInputModifiers.None, PhysicalKey.None, null);
                Layout();
                check(!settings.DuotoneIcons && icons.SelectedIndex == 0 && density.SelectedIndex == 1,
                    "Left arrow selects Outline without changing density");
                foreach (var list in new[] { icons, density })
                {
                    var items = list.GetVisualDescendants().OfType<ListBoxItem>().ToArray();
                    check(items.Length == 2 && !list.AutoScrollToSelectedItem && items.All(item =>
                        item.Bounds.Height >= 48 && item.TranslatePoint(default, host) is { } p &&
                        p.X >= 0 && p.X + item.Bounds.Width <= host.ClientSize.Width + 1),
                        $"Both inline choices fit at {width}");
                }
            }
        }
        finally { host.Close(); }
    }
}
