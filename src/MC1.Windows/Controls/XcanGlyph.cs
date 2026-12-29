using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace MC1.Windows.Controls;

/// <summary>PathIcon template shared by desktop and phone. Draws into a square on a
/// 24-unit grid so outlines stay centred even when the icon's margins are asymmetric.
/// Existing PathIcons, including bindings and automation peers, keep their identities.</summary>
public sealed class XcanGlyph : Control
{
    public static readonly StyledProperty<Geometry?> DataProperty =
        AvaloniaProperty.Register<XcanGlyph, Geometry?>(nameof(Data));
    public static readonly StyledProperty<IBrush?> InkProperty =
        AvaloniaProperty.Register<XcanGlyph, IBrush?>(nameof(Ink));
    public static readonly StyledProperty<bool> DuotoneProperty =
        AvaloniaProperty.Register<XcanGlyph, bool>(nameof(Duotone), true);

    public Geometry? Data { get => GetValue(DataProperty); set => SetValue(DataProperty, value); }
    public IBrush? Ink { get => GetValue(InkProperty); set => SetValue(InkProperty, value); }
    public bool Duotone { get => GetValue(DuotoneProperty); set => SetValue(DuotoneProperty, value); }

    static XcanGlyph() => AffectsRender<XcanGlyph>(DataProperty, InkProperty, DuotoneProperty);

    public XcanGlyph()
    {
        Focusable = false;
        IsHitTestVisible = false;
    }

    // Parse each symbol only on first use, then share it across all sizes and themes.
    // Outline and tint are separate so strokes never turn into accidental filled areas.
    private sealed class Symbol(string contour, string details, string solid, bool filled)
    {
        private Geometry? _stroke, _tone, _solid;

        public void Draw(DrawingContext context, Pen pen, IBrush ink, bool duotone)
        {
            if (contour.Length > 0 && (duotone || filled))
            {
                _tone ??= StreamGeometry.Parse(contour);
                using var opacity = context.PushOpacity(filled ? 1 : .22);
                context.DrawGeometry(ink, null, _tone);
            }
            if (contour.Length + details.Length > 0)
            {
                _stroke ??= StreamGeometry.Parse(contour + " " + details);
                context.DrawGeometry(null, pen, _stroke);
            }
            if (solid.Length > 0)
            {
                _solid ??= StreamGeometry.Parse(solid);
                context.DrawGeometry(ink, null, _solid);
            }
        }
    }

    private static Dictionary<Geometry, Symbol>? _icons;
    private Pen? _pen;

    public override void Render(DrawingContext context)
    {
        if (Data is not { } data || Ink is not { } ink || Bounds.Width <= 0 || Bounds.Height <= 0) return;
        if (_icons == null && Application.Current is { } app) _icons = BuildSymbols(app);
        if (_icons != null && _icons.TryGetValue(data, out var symbol))
        {
            var size = Math.Min(Bounds.Width, Bounds.Height);
            var scale = size / 24;
            using var transform = context.PushTransform(new Matrix(scale, 0, 0, scale,
                (Bounds.Width - size) / 2, (Bounds.Height - size) / 2));
            var weight = size < 16 ? 2.15 : 1.85;
            if (_pen == null || _pen.Brush != ink || _pen.Thickness != weight)
                _pen = new Pen(ink, weight, lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round);
            symbol.Draw(context, _pen, ink, Duotone);
        }
        else
        {
            // Retain authored artwork and arbitrary view boxes, e.g. QR, battery, map and tool icons.
            var rect = data.Bounds;
            if (rect.Width <= 0 || rect.Height <= 0) return;
            var scale = Math.Min(Bounds.Width / rect.Width, Bounds.Height / rect.Height);
            using var transform = context.PushTransform(new Matrix(scale, 0, 0, scale,
                Bounds.Width / 2 - rect.Center.X * scale, Bounds.Height / 2 - rect.Center.Y * scale));
            context.DrawGeometry(ink, null, data);
        }
    }

    private static Dictionary<Geometry, Symbol> BuildSymbols(Application app)
    {
        // Resource identities, not path strings or VM names, determine which icons
        // to replace. Never hold references to user content or ad hoc geometries.
        var icons = new Dictionary<Geometry, Symbol>(ReferenceEqualityComparer.Instance);
        void Add(string keys, string contour = "", string detail = "", string solid = "", bool filled = false)
        {
            var art = new Symbol(contour, detail, solid, filled);
            foreach (var key in keys.Split(' '))
                if (app.TryGetResource("Icon." + key, null, out var value) && value is Geometry geometry)
                    icons[geometry] = art;
        }

        // Workspace
        Add("HomeOutline Home", "M3 10 L12 2.7 L21 10 V19 Q21 21 19 21 H14 V14 H10 V21 H5 Q3 21 3 19 Z");
        Add("ChatOutline Chat MessageTextOutline MessageText",
            "M21.5 11.4 C21.5 16.4 17.5 19.6 12 19.6 Q9.8 19.6 8 18.9 L3 21 L4.4 16.5 Q2.5 14.4 2.5 11.4 C2.5 6.6 6.7 3 12 3 S21.5 6.6 21.5 11.4 Z",
            "M8 10 H16 M8 14 H13");
        Add("AccountMultipleOutline AccountMultiple",
            "M7 3 H17 Q20 3 20 6 V18 Q20 21 17 21 H7 Q4 21 4 18 V6 Q4 3 7 3 Z",
            "M2 8 H5 M2 16 H5 M8 17 C8 13 16 13 16 17 M9.5 9 A2.5 2.5 0 1 0 14.5 9 A2.5 2.5 0 1 0 9.5 9 Z");
        Add("MapOutline Map", "M3 5 L9 3 L15 5 L21 3 V19 L15 21 L9 19 L3 21 Z", "M9 3 V19 M15 5 V21");
        Add("ToolboxOutline Toolbox", "M4 7 H20 Q22 7 22 9 V18 Q22 20 20 20 H4 Q2 20 2 18 V9 Q2 7 4 7 Z",
            "M8 7 V5 Q8 3 10 3 H14 Q16 3 16 5 V7 M2 12 H22 M8 11 V14 M16 11 V14");
        Add("RadioTower Antenna", "M12 11 L8 21 H16 Z",
            "M7.8 5 A6 6 0 0 0 7.8 13 M16.2 5 A6 6 0 0 1 16.2 13 M5 2 A10 10 0 0 0 5 16 M19 2 A10 10 0 0 1 19 16 M12 9 V12 M10 17 H14",
            "M10 9 A2 2 0 1 0 14 9 A2 2 0 1 0 10 9 Z");
        Add("CogOutline Cog",
            "M10 2 H14 L14.7 4.6 L17 5.9 L19.6 5.3 L21.6 8.8 L19.8 10.7 V13.3 L21.6 15.2 L19.6 18.7 L17 18.1 L14.7 19.4 L14 22 H10 L9.3 19.4 L7 18.1 L4.4 18.7 L2.4 15.2 L4.2 13.3 V10.7 L2.4 8.8 L4.4 5.3 L7 5.9 L9.3 4.6 Z",
            "M8.5 12 A3.5 3.5 0 1 0 15.5 12 A3.5 3.5 0 1 0 8.5 12 Z");
        Add("MonitorDashboard", "M4 3 H20 Q22 3 22 5 V15 Q22 17 20 17 H4 Q2 17 2 15 V5 Q2 3 4 3 Z",
            "M9 21 H15 M12 17 V21 M6 11 H8 L10 7 L13 13 L15 9 L17 11 H18");
        Add("Menu", detail: "M3 5 H21 M3 12 H21 M3 19 H21");
        Add("DotsHorizontal", solid: "M3 12 A2 2 0 1 0 7 12 A2 2 0 1 0 3 12 Z M10 12 A2 2 0 1 0 14 12 A2 2 0 1 0 10 12 Z M17 12 A2 2 0 1 0 21 12 A2 2 0 1 0 17 12 Z");
        Add("DotsVertical", solid: "M12 3 A2 2 0 1 0 12 7 A2 2 0 1 0 12 3 Z M12 10 A2 2 0 1 0 12 14 A2 2 0 1 0 12 10 Z M12 17 A2 2 0 1 0 12 21 A2 2 0 1 0 12 17 Z");

        // Radio and telemetry
        const string circle = "M2.5 12 A9.5 9.5 0 1 0 21.5 12 A9.5 9.5 0 1 0 2.5 12 Z";
        const string centre = "M10 12 A2 2 0 1 0 14 12 A2 2 0 1 0 10 12 Z";
        Add("XcanBeacon Broadcast AccessPoint", "M8 8 A5.7 5.7 0 0 0 8 16 M16 8 A5.7 5.7 0 0 1 16 16",
            "M5 5 A10 10 0 0 0 5 19 M19 5 A10 10 0 0 1 19 19 M12 12 V21", centre);
        Add("XcanRadio", "M5 7 H15 Q17 7 17 9 V19 Q17 21 15 21 H5 Q3 21 3 19 V9 Q3 7 5 7 Z",
            "M6 7 V2 M12 7 V5 H14 V7 M7 11 H13 M7 15 H10 M7 18 H10 M19 3 Q23 7 20 11");
        Add("XcanBluetooth Bluetooth", "M10 2 L17 7 L10 12 L17 17 L10 22 Z", "M5 7 L10 12 L5 17");
        Add("Wifi", detail: "M2 8 Q12 -1 22 8 M5.5 12 Q12 6 18.5 12 M9 16 Q12 13 15 16", solid: "M10.5 20 A1.5 1.5 0 1 0 13.5 20 A1.5 1.5 0 1 0 10.5 20Z");
        Add("Waveform XcanLive", detail: "M2 13 H6 L9 3 L14 21 L17 9 L19 13 H22");
        Add("Radar XcanCoverage", circle, "M12 12 L19 5 M17 11 A5 5 0 1 1 13 7", centre);
        Add("Routes XcanPaths", "M2 18 A3 3 0 1 0 8 18 A3 3 0 1 0 2 18 Z M16 6 A3 3 0 1 0 22 6 A3 3 0 1 0 16 6 Z",
            "M8 18 H18 A3 3 0 0 0 18 12 H6 A3 3 0 0 1 6 6 H16");
        Add("Heart XcanStatus", "M12 21 S2 14.5 2 8.5 C2 3 8 1 12 6 C16 1 22 3 22 8.5 S12 21 12 21 Z",
            "M3 12 H8 L10 9 L13 15 L15 12 H21");
        Add("Target CrosshairsGps", "M5 12 A7 7 0 1 0 19 12 A7 7 0 1 0 5 12 Z", "M2 12 H6 M18 12 H22 M12 2 V6 M12 18 V22", centre);
        Add("Earth", circle, "M2.5 12 H21.5 M12 2.5 Q3.5 12 12 21.5 Q20.5 12 12 2.5 Z");
        Add("XcanTerrain Terrain", "M2 20 L10 5 L14 12 L17 8 L23 20 Z", "M7 11 L10 13 L13 11 M14 12 L16 16");
        Add("MapMarkerOutline MapMarker", "M12 22 C9 19 4 14 4 10 A8 8 0 1 1 20 10 C20 14 15 19 12 22 Z",
            "M9 10 A3 3 0 1 0 15 10 A3 3 0 1 0 9 10 Z");
        Add("ClockOutline XcanClock", circle, "M12 6 V12 L16 14");
        Add("InformationOutline", circle, "M12 11 V17 M12 7 V7.2");
        Add("CheckCircle", circle, "M7.5 12 L10.5 15 L16.5 9");
        Add("AlertCircleOutline AlertCircle", circle, "M12 7 V13 M12 17 V17.2");
        Add("Refresh XcanRefresh Reload", detail: "M4 10 A8.5 8.5 0 1 1 5.6 17 M4 4 V10 H10");
        Add("Sync", detail: "M3 10 A9 9 0 0 1 18 5 L21 8 M21 3 V8 H16 M21 14 A9 9 0 0 1 6 19 L3 16 M3 21 V16 H8");
        Add("Tune", "M6 6 A2.5 2.5 0 1 0 11 6 A2.5 2.5 0 1 0 6 6 Z M13 17 A2.5 2.5 0 1 0 18 17 A2.5 2.5 0 1 0 13 17 Z",
            "M2 6 H6 M11 6 H22 M2 17 H13 M18 17 H22");

        // Chat and packet actions
        Add("Magnify", "M3 10.5 A7.5 7.5 0 1 0 18 10.5 A7.5 7.5 0 1 0 3 10.5 Z", "M16 16 L21 21");
        Add("Send", "M3 3 L22 12 L3 21 L6 12 Z", "M6 12 H15");
        Add("Reply", "M10 4 L2 11 L10 18 V14 Q17 14 22 20 Q21 9 10 8 Z");
        Add("Pound", detail: "M10 3 L6 21 M18 3 L14 21 M4 9 H21 M3 15 H20");
        Add("Check", detail: "M4 12 L10 18 L21 6");
        Add("CheckAll", detail: "M1.5 12 L7 17.5 L8 16.5 M7 12 L12.5 17.5 L23 6.5 M11 10.5 L15 6.5");
        Add("EmoticonOutline EmoticonHappyOutline", circle, "M8 14 Q12 19 16 14 M9 9 V10 M15 9 V10");
        Add("DeleteOutline TrashCanOutline", "M5 7 L6 20 Q6 21 8 21 H16 Q18 21 18 20 L19 7 Z",
            "M3 6 H21 M9 5 V3 H15 V5 M10 11 V17 M14 11 V17");
        Add("Play", "M6 3 L21 12 L6 21 Z");
        Add("Pause", "M5 4 H9 V20 H5 Z M15 4 H19 V20 H15 Z");
        Add("XcanReplay", detail: "M4 11 A8.6 8.6 0 1 1 6 18 M4 5 V11 H9", solid: "M10 8 L16 12 L10 16 Z");
        const string star = "M12 2 L15 8 L22 9 L17 14 L18 21 L12 17.5 L6 21 L7 14 L2 9 L9 8 Z";
        Add("Star", star, filled: true);
        Add("StarOutline", star);
        Add("PinOutline", "M9 3 H15 L14.5 10 L18 14 V15 H6 V14 L9.5 10 Z", "M12 15 V22 M8 3 H16");
        Add("ChevronLeft", detail: "M15 5 L8 12 L15 19");
        Add("ChevronRight", detail: "M9 5 L16 12 L9 19");
        Add("ChevronUp", detail: "M5 15 L12 8 L19 15");
        Add("ChevronDown", detail: "M5 9 L12 16 L19 9");
        Add("ArrowLeft", detail: "M4 12 H21 M11 5 L4 12 L11 19");
        Add("ArrowRight", detail: "M20 12 H3 M13 5 L20 12 L13 19");
        Add("ArrowUp", detail: "M12 20 V4 M5 11 L12 4 L19 11");
        Add("ArrowDown", detail: "M12 4 V20 M5 13 L12 20 L19 13");
        Add("Plus", detail: "M12 3 V21 M3 12 H21");
        Add("Minus", detail: "M3 12 H21");
        Add("Close", detail: "M5 5 L19 19 M5 19 L19 5");
        return icons;
    }
}
