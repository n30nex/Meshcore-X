using Avalonia;
using Avalonia.Media;
using Avalonia.Styling;
using MC1.Windows;
using MC1.Windows.Services;
using MC1.Windows.ViewModels;

internal static class AppearanceChecks
{
    public static void Run(MainWindowViewModel main, Action<string> capture)
    {
        static void Check(bool value, string label)
        {
            if (!value) throw new InvalidOperationException(label);
            Console.WriteLine("PASS " + label);
        }
        var app = Application.Current!;
        var store = AppHost.Core.Settings;
        Color Read(string key)
        {
            if (app.Resources.TryGetResource(key, app.ActualThemeVariant, out var value) && value is SolidColorBrush b) return b.Color;
            throw new InvalidOperationException("No brush for " + key);
        }
        AppearanceSettingsChecks.Run(main, Check);
        Check(Appearance.Variant("Auto", DateTime.Today.AddHours(7)) == ThemeVariant.Light &&
              Appearance.Variant("Auto", DateTime.Today.AddHours(18.99)) == ThemeVariant.Light &&
              Appearance.Variant("Auto", DateTime.Today.AddHours(19)) == ThemeVariant.Dark &&
              Appearance.Variant("Auto", DateTime.Today.AddHours(6.99)) == ThemeVariant.Dark, "Local schedule boundaries");
        foreach (var p in Appearance.Palettes)
        {
            store.Update(s => { s.PaletteId = p.Id; s.Theme = p.IsLight ? "Light" : "Dark"; });
            Check(Read("App.Background") == Color.Parse(p.Background) &&
                  Appearance.Contrast(Read("App.Text"), Read("App.Surface")) >= 4.5 &&
                  Appearance.Contrast(Read("App.BubbleOut"), Read("App.BubbleOutText")) >= 4.5 &&
                  Appearance.Contrast(Read("Xcan.Cyan"), Read("Xcan.OnCyan")) >= 4.5,
                  "Surface and caption contrast · " + p.Name);
        }
        store.Update(s => { s.PaletteId = "radar"; s.Theme = "Dark"; s.OledBlack = true; s.LowPowerMode = true;
            s.AccentHex = "#00A7D0"; s.BubbleHex = "#FFFFDD"; s.DuotoneIcons = false; });
        Check(!Appearance.MotionEnabled && !Appearance.DuotoneIcons && Appearance.Brightness == 0 &&
            Read("App.Background") == Colors.Black && Appearance.Primary == Color.Parse("#00A7D0") &&
            Read("App.BubbleOut") == Color.Parse("#FFFFDD") && Read("App.BubbleOutText") == Colors.Black,
            "OLED, low power, accent, bubble and outline icons");
        store.Update(s => { s.PaletteId = "aurora"; s.LowPowerMode = false; s.OledBlack = false;
            s.DuotoneIcons = true; s.AccentHex = null; s.BubbleHex = null; });
        capture("aurora-home");
        main.Navigate(Page.Settings);
        main.Settings.ShowCategory("appearance");
        capture("appearance");
        main.Settings.ChoosePaletteCommand.Execute(main.Settings.PaletteOptions.Single(c => c.Id == "meshmapper_light"));
        capture("appearance-light");
    }
}
