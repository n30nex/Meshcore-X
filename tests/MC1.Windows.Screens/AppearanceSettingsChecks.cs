using Avalonia.Media;
using MC1.Windows;
using MC1.Windows.ViewModels;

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
            vm.AccentColour, vm.BubbleColour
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
            vm.StartupAnimation = original.StartupAnimation;
            if (original.AccentIsCustom) vm.AccentColour = original.AccentColour;
            else vm.ResetAccentCommand.Execute(null);
            if (original.BubbleIsCustom) vm.BubbleColour = original.BubbleColour;
            else vm.ResetBubbleCommand.Execute(null);
            vm.ShowCategory(original.SelectedCategory.Id);
        }
    }
}
