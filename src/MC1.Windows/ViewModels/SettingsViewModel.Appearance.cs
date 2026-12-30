using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MC1.Core.Services;
using MC1.Windows.Services;

namespace MC1.Windows.ViewModels;

public sealed partial class PaletteChoice(string id, string name, string primary, string secondary, bool light) : ObservableObject
{
    public string Id { get; } = id;
    public string Name { get; } = name;
    public Color Colour { get; } = Color.Parse(primary);
    public IBrush Primary { get; } = Brush.Parse(primary);
    public IBrush Secondary { get; } = Brush.Parse(secondary);
    public bool Light { get; } = light;
    [ObservableProperty] private bool _selected;
}

public sealed partial class SettingsViewModel
{
    // Keep the quick picks stable as the active palette changes. The full collection
    // lives on the same page for keyboard, touch and search navigation.
    private static readonly string[] Featured = ["aurora", "classic", "arctic", "radar", "signal-orange", "meshmapper_light"];
    private PaletteChoice[]? _paletteOptions;
    public IReadOnlyList<PaletteChoice> PaletteOptions => _paletteOptions ??= Appearance.Palettes
        .Select(p => new PaletteChoice(p.Id, p.Name, p.Primary, p.Secondary, p.IsLight))
        .OrderBy(p => FeaturedOrder(p.Id))
        .ToArray();

    private static int FeaturedOrder(string id)
    {
        var index = Array.IndexOf(Featured, id);
        return index < 0 ? Featured.Length : index;
    }

    public IEnumerable<PaletteChoice> VisiblePalettes => !IsAppearance ? [] :
        ShowAllPalettes ? PaletteOptions : PaletteOptions.Take(Featured.Length);
    [ObservableProperty, NotifyPropertyChangedFor(nameof(VisiblePalettes), nameof(PaletteToggleLabel))]
    private bool _showAllPalettes;
    public string PaletteToggleLabel => ShowAllPalettes ? "Quick picks" : $"All {PaletteOptions.Count} themes";
    [RelayCommand] private void TogglePalettes() => ShowAllPalettes = !ShowAllPalettes;
    public PaletteChoice SelectedPalette { get; private set; } = null!;

    [RelayCommand]
    private void ChoosePalette(PaletteChoice choice)
    {
        if (!PaletteOptions.Contains(choice)) return;
        // Apply palette and its matching light/dark mode in one settings update.
        // Choosing the same swatch again can restore its native mode after Auto.
        var mode = choice.Light ? "Light" : "Dark";
        if (choice == SelectedPalette && ThemeValue == mode) return;
        _loading = true;
        try
        {
            SetSelectedPalette(choice);
            Theme = ThemeLabel(mode);
        }
        finally { _loading = false; }
        Core.Settings.Update(settings =>
        {
            settings.PaletteId = choice.Id;
            settings.Theme = mode;
        });
    }

    private void SetSelectedPalette(PaletteChoice choice)
    {
        if (SelectedPalette != null) SelectedPalette.Selected = false;
        SelectedPalette = choice;
        choice.Selected = true;
        OnPropertyChanged(nameof(SelectedPalette));
        NotifyColours();
    }

    public bool AccentIsCustom => Core.Settings.Current.AccentHex is not null;
    public bool BubbleIsCustom => Core.Settings.Current.BubbleHex is not null;
    public Color AccentColour
    {
        get => Core.Settings.Current.AccentHex is string hex && Color.TryParse(hex, out var value) ? value :
            SelectedPalette.Id == "classic" ? Color.Parse(Accent.Hex) : SelectedPalette.Colour;
        set { if (!_loading && value != AccentColour) SetColour(false, Hex(value)); }
    }
    public Color BubbleColour
    {
        get => Core.Settings.Current.BubbleHex is string hex && Color.TryParse(hex, out var value) ? value : AccentColour;
        set { if (!_loading && value != BubbleColour) SetColour(true, Hex(value)); }
    }

    private static string Hex(Color c) => $"#{c.R:X2}{c.G:X2}{c.B:X2}";
    [RelayCommand] private void ResetAccent() => SetColour(false, null);
    [RelayCommand] private void ResetBubble() => SetColour(true, null);

    private void SetColour(bool bubble, string? hex)
    {
        Core.Settings.Update(s =>
        {
            if (bubble) s.BubbleHex = hex;
            else s.AccentHex = hex;
        });
        NotifyColours();
    }

    private void NotifyColours()
    {
        OnPropertyChanged(nameof(AccentColour));
        OnPropertyChanged(nameof(BubbleColour));
        OnPropertyChanged(nameof(AccentIsCustom));
        OnPropertyChanged(nameof(BubbleIsCustom));
    }

    public IReadOnlyList<string> IconStyles { get; } = ["Outline", "Duotone"];
    public int IconStyleIndex
    {
        get => DuotoneIcons ? 1 : 0;
        set { if (value is 0 or 1) DuotoneIcons = value == 1; }
    }

    [ObservableProperty, NotifyPropertyChangedFor(nameof(IconStyleIndex))]
    private bool _duotoneIcons;
    [ObservableProperty] private bool _oledBlack;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(GlassLabel))] private int _glassIntensity;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(BrightnessLabel))] private int _backgroundBrightness;
    public string GlassLabel => $"{GlassIntensity}%";
    public string BrightnessLabel => $"{BackgroundBrightness}%";
    [ObservableProperty, NotifyPropertyChangedFor(nameof(MotionEnabled))] private bool _reduceMotion;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(MotionEnabled))] private bool _lowPowerMode;
    [ObservableProperty] private bool _windowsHardwareAcceleration;
    public bool MotionEnabled => !ReduceMotion && !LowPowerMode;

    private void LoadAppearance(AppSettings s)
    {
        SetSelectedPalette(PaletteOptions.FirstOrDefault(p => p.Id == s.PaletteId) ?? PaletteOptions[0]);
        OledBlack = s.OledBlack;
        DuotoneIcons = s.DuotoneIcons;
        GlassIntensity = Math.Clamp(s.GlassIntensity, 0, 100);
        BackgroundBrightness = Math.Clamp(s.BackgroundBrightness, 0, 100);
        ReduceMotion = s.ReduceMotion;
        LowPowerMode = s.LowPowerMode;
        WindowsHardwareAcceleration = s.WindowsHardwareAcceleration;
    }
}
