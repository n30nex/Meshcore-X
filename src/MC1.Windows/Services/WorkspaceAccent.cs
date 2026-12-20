using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Themes.Fluent;
using Avalonia.Threading;
using MC1.Core.Services;

namespace MC1.Windows.Services;

/// <summary>Coordinated background and foreground colours for white text on buttons and links on each surface.</summary>
public sealed record AccentChoice(string Name, string Hex, string LightLink, string DarkLink,
    string LightSelection, string DarkSelection, string LightHover, string DarkHover)
{
    public IBrush Swatch { get; } = Brush.Parse(Hex);
}

public static class WorkspaceAccent
{
    public static IReadOnlyList<AccentChoice> Choices { get; } =
    [
        new("Lake",    "#0561D9", "#004CA8", "#9BCCFF", "#BBD9FF", "#24497A", "#DCEEFF", "#334C70"),
        new("Glacier", "#06788B", "#006579", "#53E1CE", "#D0EFEC", "#173C42", "#E7F4F3", "#1A2D3D"),
        new("Maple",   "#B33448", "#A52B3E", "#FF98A5", "#FFDCE1", "#512632", "#FCEEF0", "#3E242D"),
        new("Spruce",  "#15714E", "#126242", "#7AE4B1", "#CBEFDD", "#164336", "#E5F6EF", "#17372F"),
        new("Pacific", "#2462AD", "#245A9A", "#91C3FF", "#D6E7FF", "#1D395D", "#ECF3FE", "#1B304A"),
        new("Aurora",  "#6750AF", "#5A429F", "#CFB6FF", "#E8DFFF", "#3D3057", "#F4EFFE", "#302844"),
        new("Autumn",  "#A05314", "#894405", "#FFBC80", "#FFE3C6", "#51351F", "#FFF2E5", "#3C2C21"),
    ];

    public static AccentChoice Resolve(string? hex) =>
        Choices.FirstOrDefault(c => string.Equals(c.Hex, hex, StringComparison.OrdinalIgnoreCase)) ?? Choices[0];

    /// <summary>Attach once at startup. Apply only on a colour change, including a settings import.</summary>
    public static void Attach(SettingsStore store)
    {
        AccentChoice? current = null;
        void Refresh()
        {
            if (!Dispatcher.UIThread.CheckAccess())
            {
                Dispatcher.UIThread.Post(Refresh);
                return;
            }
            var choice = Resolve(store.Current.AccentColor);
            if (choice == current || Application.Current is not { } app) return;
            current = choice;
            var resources = app.Resources;
            Set(resources, "App.Accent", choice.Hex);
            Set(resources, "App.Companion", choice.Hex);
            ApplyVariant(ThemeVariant.Light, choice.LightLink, choice.LightSelection, choice.LightHover);
            ApplyVariant(ThemeVariant.Dark, choice.DarkLink, choice.DarkSelection, choice.DarkHover);

            void ApplyVariant(ThemeVariant variant, string link, string selection, string hover)
            {
                if (resources.ThemeDictionaries.TryGetValue(variant, out var group) && group is IResourceDictionary theme)
                {
                    Set(theme, "Xcan.Cyan", link);
                    Set(theme, "App.Selection", selection);
                    Set(theme, "App.Hover", hover);
                    Set(theme, "App.BubbleOut", choice.Hex);
                }
                foreach (var fluent in app.Styles.OfType<FluentTheme>())
                    if (fluent.Palettes.TryGetValue(variant, out var palette))
                        palette.Accent = Color.Parse(choice.Hex);
            }
        }
        store.Changed += Refresh;
        Refresh();
    }

    // Existing controls and theme previews may hold the original brush.
    private static void Set(IResourceDictionary resources, string key, string hex)
    {
        if (resources.TryGetValue(key, out var value) && value is SolidColorBrush brush)
            brush.Color = Color.Parse(hex);
        else
            resources[key] = Brush.Parse(hex);
    }
}
