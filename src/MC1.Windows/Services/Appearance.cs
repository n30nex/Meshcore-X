using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Themes.Fluent;
using Avalonia.Threading;
using MC1.Core.Services;
using MC1.Windows.ViewModels;

namespace MC1.Windows.Services;

public static partial class Appearance
{
    private readonly record struct Options(string? Id, string? Accent, string? Bubble, string Classic,
        int Glass, int Brightness, bool Light, bool Oled, bool Duo, bool Reduced, bool Saver, bool Startup);
    private static Options? _applied;
    private static AppSettings? _settings;
    private static Application? _app;
    private static DispatcherTimer? _clock;
    private static bool _applying;
    private static readonly Dictionary<IBrush, Color[]> Originals = new(ReferenceEqualityComparer.Instance);
    public static bool DuotoneIcons => _applied?.Duo ?? true;
    public static bool IsOled => _applied?.Oled == true;
    public static bool LowPower => _applied?.Saver == true;
    public static bool AllowMotion => _applied is not { Reduced: true } && !LowPower;
    public static bool MotionEnabled => AllowMotion && (AppHost.SystemAnimationsEnabled?.Invoke() ?? true);
    public static bool StartupEnabled => _applied?.Startup != false && MotionEnabled;
    public static double Brightness => IsOled ? 0 : (_applied?.Brightness ?? 80) / 100d;
    public static Color Primary { get; private set; } = Color.Parse("#65EACF");
    public static Color Secondary { get; private set; } = Color.Parse("#BBFA79");
    public static Color Background { get; private set; } = Color.Parse("#061314");
    public static Color OnPrimary { get; private set; } = Colors.Black;
    public static event Action? Changed;
    public static event Action? ReplayRequested;
    public static void ReplayStartup() => ReplayRequested?.Invoke();

    internal static ThemeVariant Variant(string? theme, DateTime local) => theme switch
    {
        "Light" => ThemeVariant.Light,
        "Dark" => ThemeVariant.Dark,
        "Auto" => local.Hour is >= 7 and < 19 ? ThemeVariant.Light : ThemeVariant.Dark,
        _ => ThemeVariant.Default
    };
    public static void Initialize(AppSettings settings) => Apply(settings);
    private static void FollowSystem(object? sender, EventArgs args)
    {
        if (!_applying && _settings != null) Apply(_settings);
    }

    public static void Apply(AppSettings settings)
    {
        if (_applying || Application.Current is not { } app) return;
        if (_app != app)
        {
            if (_app != null) _app.ActualThemeVariantChanged -= FollowSystem;
            _app = app;
            _applied = null;
            Originals.Clear();
            app.ActualThemeVariantChanged += FollowSystem;
        }
        _settings = settings;
        if (settings.Theme == "Auto")
        {
            if (_clock == null)
            {
                _clock = new DispatcherTimer { Interval = TimeSpan.FromMinutes(1) };
                _clock.Tick += FollowSystem;
            }
            if (!_clock.IsEnabled) _clock.Start();
        }
        else if (_clock?.IsEnabled == true) _clock.Stop();
        _applying = true;
        try
        {
            var requested = Variant(settings.Theme, DateTime.Now);
            if (app.RequestedThemeVariant != requested) app.RequestedThemeVariant = requested;
            bool light = app.ActualThemeVariant == ThemeVariant.Light;
            var opts = new Options(settings.PaletteId, settings.AccentHex, settings.BubbleHex,
                settings.AccentColor, Math.Clamp(settings.GlassIntensity, 0, 100),
                Math.Clamp(settings.BackgroundBrightness, 0, 100), light,
                settings.OledBlack && !light, settings.DuotoneIcons, settings.ReduceMotion,
                settings.LowPowerMode, settings.StartupAnimation);
            if (opts == _applied) return;
            var prior = _applied;
            _applied = opts;
            if (prior?.Duo != opts.Duo) app.Resources["Xcan.Duotone"] = opts.Duo;
            if (prior == null || (prior.Value with { Brightness = opts.Brightness, Duo = opts.Duo,
                Reduced = opts.Reduced, Saver = opts.Saver, Startup = opts.Startup }) != opts)
                Paint(app, opts);
        }
        finally { _applying = false; }
        Changed?.Invoke();
    }
    private static double Luminance(Color c)
    {
        static double Linear(byte v) => v <= 10 ? v / 3294.6 : Math.Pow((v / 255d + .055) / 1.055, 2.4);
        return .2126 * Linear(c.R) + .7152 * Linear(c.G) + .0722 * Linear(c.B);
    }
    internal static double Contrast(Color a, Color b)
    {
        var x = Luminance(a) + .05;
        var y = Luminance(b) + .05;
        return Math.Max(x, y) / Math.Min(x, y);
    }
    private static Color Ink(Color c) => Luminance(c) > .179 ? Colors.Black : Colors.White;
    private static Color Mix(Color a, Color b, double amount)
    {
        byte Blend(byte x, byte y) => (byte)Math.Round(x + (y - x) * amount);
        return Color.FromRgb(Blend(a.R, b.R), Blend(a.G, b.G), Blend(a.B, b.B));
    }
    private static Color Legible(Color c, Color surface, double target = 4.6)
    {
        if (Contrast(c, surface) >= target) return c;
        var ink = Ink(surface);
        for (int i = 1; i < 20; i++)
        {
            var adjusted = Mix(c, ink, i / 20d);
            if (Contrast(adjusted, surface) >= target) return adjusted;
        }
        return ink;
    }
    public static bool ValidHex(string? value) =>
        value is { Length: 7 } && value[0] == '#' && value.AsSpan(1).IndexOfAnyExcept("0123456789abcdefABCDEF") < 0;
    private static Color Parse(string? value, Color fallback) => ValidHex(value) ? Color.Parse(value!) : fallback;

    private static void Paint(Application app, Options o)
    {
        var theme = o.Light ? ThemeVariant.Light : ThemeVariant.Dark;
        var palette = Palettes.FirstOrDefault(x => x.Id == o.Id) ?? Palettes[0];
        bool classic = palette.Id == "classic";
        var legacy = WorkspaceAccent.Resolve(o.Classic);
        var colours = palette.IsLight == o.Light ? palette :
            (o.Light ? Palettes.First(x => x.IsLight) : Palettes[0]);
        var primary = Parse(o.Accent, Color.Parse(classic ? o.Light ? legacy.LightLink : legacy.DarkLink : palette.Primary));
        var secondary = Color.Parse(classic && o.Light ? "#4059AB" : palette.Secondary);
        var bg = o.Oled ? Colors.Black : Color.Parse(colours.Background);
        var surface = o.Oled ? Mix(bg, primary, .035) : Color.Parse(colours.Surface);
        var raised = o.Oled ? Mix(bg, primary, .08) : Color.Parse(colours.Raised);
        var text = Color.Parse(colours.Text);
        var normal = Legible(Color.Parse(colours.Normal), raised);
        var link = Legible(primary, raised);
        var beacon = Legible(secondary, raised);
        // Older Fluent button templates use white captions. Keep bright colours
        // intact for strokes, selected text, glyphs and custom chat bubble fills.
        var solid = Legible(classic && !ValidHex(o.Accent) ? Color.Parse(legacy.Hex) : primary, Colors.White);
        var bubble = Parse(o.Bubble, classic ? solid : Mix(primary, surface, o.Light ? .08 : .21));
        var glass = o.Oled ? 0 : o.Glass / 100d;
        Primary = primary;
        Secondary = secondary;
        Background = bg;
        OnPrimary = Ink(primary);
        Color Pane(Color colour, double strength) => Color.FromArgb((byte)Math.Round(255 * (1 - strength * glass)), colour.R, colour.G, colour.B);

        // Reuse existing brush references in cached chats and remember each
        // theme's original stops so switching back to Classic is lossless.
        void Set(string key, Color value, bool original = true)
        {
            if (!app.Resources.TryGetResource(key, theme, out var found) || found is not SolidColorBrush brush) return;
            if (!Originals.TryGetValue(brush, out var initial)) Originals[brush] = initial = [brush.Color];
            brush.Color = classic && original && !o.Oled ? initial[0] : value;
        }
        void Gradient(string key, params Color[] stops)
        {
            if (!app.Resources.TryGetResource(key, theme, out var found) || found is not GradientBrush g) return;
            if (!Originals.TryGetValue(g, out var init)) Originals[g] = init = g.GradientStops.Select(x => x.Color).ToArray();
            for (int i = 0; i < g.GradientStops.Count; i++)
            {
                var stop = g.GradientStops[i];
                if (classic && !o.Oled)
                {
                    var c = init[i];
                    stop.Color = o.Glass == 65 || key is not ("Glass.Panel" or "Glass.Chrome" or "Glass.Thread")
                        ? c : Pane(c, Math.Min(.84, (255 - c.A) / 165.75));
                }
                else stop.Color = stops[Math.Min(i, stops.Length - 1)];
            }
        }

        Set("App.Background", bg);
        Set("App.Surface", surface);
        Set("App.Sidebar", surface);
        Set("App.SurfaceAlt", raised);
        Set("App.Border", Color.Parse(colours.Border));
        Set("App.Text", text);
        Set("App.TextSecondary", normal);
        Set("App.TextTertiary", Legible(normal, raised, 5.0));
        Set("App.BubbleIn", Pane(raised, .12));
        Set("App.BubbleInBorder", Mix(raised, primary, .22));
        Set("App.BubbleOut", bubble, false);
        Set("App.BubbleOutText", Ink(bubble), false);
        Set("App.Selection", classic && !ValidHex(o.Accent) ? Color.Parse(o.Light ? legacy.LightSelection : legacy.DarkSelection) : Mix(surface, primary, .18), false);
        Set("App.Hover", classic && !ValidHex(o.Accent) ? Color.Parse(o.Light ? legacy.LightHover : legacy.DarkHover) : Mix(surface, primary, .105), false);
        Set("App.Chip", Mix(raised, primary, .08));
        Set("App.Mention", Mix(raised, Color.Parse(colours.Warning), .18));
        Set("App.Accent", solid, false);
        Set("App.Companion", solid, false);
        Set("App.Local", link);
        Set("App.Beacon", beacon);
        Set("App.LocalTint", Mix(surface, primary, .12));
        Set("App.BeaconTint", Mix(surface, secondary, .12));
        Set("App.Success", Legible(Color.Parse(colours.Success), raised));
        Set("App.StatusAlert", Legible(Color.Parse(colours.Warning), raised));
        Set("App.Danger", Legible(Color.Parse(colours.Danger), raised));
        Set("App.Warning", Legible(Color.Parse(colours.Warning), raised));
        Set("Xcan.Cyan", link, false);
        Set("Xcan.OnCyan", Ink(link), false);
        Set("Glass.Field", Pane(raised, .29));
        Set("Glass.Selection", Mix(raised, primary, .2));
        Set("Glass.Ink", link, !ValidHex(o.Accent));
        Set("Glass.Blue", solid, !ValidHex(o.Accent));
        Set("Glass.Hairline", Mix(surface, text, .18));
        Gradient("Glass.MapPanel", raised, surface);
        Gradient("Glass.Thread", Pane(surface, .21), Pane(bg, .25), Pane(bg, .31));
        Gradient("Glass.Tab", Mix(raised, primary, .25), Mix(raised, primary, .15), Mix(raised, primary, .1));
        Gradient("Glass.Panel", Pane(raised, .26), Pane(surface, .29), Pane(surface,.33));
        Gradient("Glass.Chrome", Pane(raised, .085), Pane(surface, .115), Pane(surface,.12));
        Gradient("Glass.Rim", Mix(raised, primary,.44), Mix(raised, primary,.17), Mix(raised, secondary,.09), Mix(raised, primary,.22));
        Gradient("Glass.Sky", Mix(bg, primary,.12), Mix(bg, primary,.055), bg, Mix(bg, secondary,.045), Mix(bg, secondary,.13));
        Gradient("Glass.Light", Mix(bg, primary,.22), Colors.Transparent);
        Gradient("Glass.Tide", Mix(bg, primary,.24), Mix(bg, primary,.14), Mix(bg, secondary,.065), bg);
        Gradient("Glass.Swell", Mix(surface, secondary,.06), Mix(bg, secondary,.09), Mix(surface, secondary,.18));
        foreach (var fluent in app.Styles.OfType<FluentTheme>())
            if (fluent.Palettes.TryGetValue(theme, out var variant)) variant.Accent = solid;
    }
}
