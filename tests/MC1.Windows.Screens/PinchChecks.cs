using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using MC1.Windows.Controls;

internal static class PinchChecks
{
    public static void Run(Action<bool, string> check)
    {
        var marker = new MapMarker { Id = "a", Label = "A", Latitude = 43.46, Longitude = -80.51 };
        var map = new MapControl
        {
            CenterLatitude = marker.Latitude, CenterLongitude = marker.Longitude,
            Zoom = 8, Markers = new[] { marker }, SelectedMarker = marker
        };
        var host = new Window { Width = 400, Height = 300, Content = map };
        host.Show();
        try
        {
            // Headless 11.3 exposes mouse helpers only. Use distinct touch pointers
            // and routed events so capture, release and loss exercise the real control.
            using var a = new Pointer(Pointer.GetNextFreeId(), PointerType.Touch, true);
            using var b = new Pointer(Pointer.GetNextFreeId(), PointerType.Touch, false);
            using var c = new Pointer(Pointer.GetNextFreeId(), PointerType.Touch, false);
            ulong time = 0;
            void Down(Pointer finger, Point p, int clicks = 1) =>
                map.RaiseEvent(new PointerPressedEventArgs(map, finger, map, p, ++time,
                    new(RawInputModifiers.LeftMouseButton, PointerUpdateKind.LeftButtonPressed), KeyModifiers.None, clicks));
            void Move(Pointer finger, Point p) =>
                map.RaiseEvent(new PointerEventArgs(InputElement.PointerMovedEvent, map, finger, map, p, ++time,
                    new(RawInputModifiers.LeftMouseButton, PointerUpdateKind.Other), KeyModifiers.None));
            void Up(Pointer finger, Point p) =>
                map.RaiseEvent(new PointerReleasedEventArgs(map, finger, map, p, ++time,
                    new(RawInputModifiers.None, PointerUpdateKind.LeftButtonReleased), KeyModifiers.None, MouseButton.Left));

            var anchor = map.FromScreen(new(150, 100));
            bool Anchored(Point p) => Point.Distance(map.ToScreen(anchor.Lat, anchor.Lon), p) < 0.001;
            Down(a, new(100, 100));
            Down(b, new(200, 100), 2);
            Move(a, new(80, 130));
            Move(b, new(280, 130));
            check(a.Captured == map && b.Captured == map && Math.Abs(map.Zoom - 9) < 1e-8 && Anchored(new(180, 130)),
                "Spreading two fingers doubles map scale and carries the original midpoint through a pan");
            Down(c, new(20, 10));
            Move(c, new(80, 100));
            Up(c, new(80, 100));
            Move(a, new(155, 130));
            Move(b, new(205, 130));
            check(Math.Abs(map.Zoom - 7) < 1e-8 && Anchored(new(180, 130)),
                "A third touch cannot interrupt a pinch, and bringing the fingers together zooms out");
            Up(a, new(155, 130));
            Move(b, new(225, 140));
            Up(b, new(225, 140));
            check(Anchored(new(200, 140)) && map.SelectedMarker == marker && a.Captured is null && b.Captured is null,
                "The remaining touch pans without jumping or changing marker selection on release");

            Down(a, new(50, 50));
            Down(b, new(250, 50));
            b.Capture(null);
            Move(a, new(70, 80));
            Up(a, new(70, 80));
            check(Anchored(new(220, 170)) && map.SelectedMarker == marker,
                "Losing secondary capture returns to a single pan without a phantom tap");
            Down(a, new(120, 120));
            Down(b, new(240, 120));
            map.IsInteractive = false;
            Move(a, new(40, 100));
            Up(a, new(40, 100));
            Up(b, new(240, 120));
            Down(a, new(10, 10));
            Down(b, new(210, 10));
            Move(b, new(310, 10));
            check(Anchored(new(220, 170)) && a.Captured is null && b.Captured is null,
                "Disabling a map releases both touches, and a static map ignores new touches");
            Up(a, new(10, 10));
            Up(b, new(310, 10));
            map.IsInteractive = true;
            map.SelectedMarker = null;
            var hit = map.ToScreen(marker.Latitude, marker.Longitude);
            Down(a, hit);
            Up(a, hit);
            Down(a, hit, 2);
            Up(a, hit);
            check(map.SelectedMarker == marker && Math.Abs(map.Zoom - 8) < 1e-8 &&
                  Point.Distance(hit, map.ToScreen(marker.Latitude, marker.Longitude)) < 0.001,
                "Tapping selects a marker and a double tap zooms around it after cancellation");

            using var mouse = new Pointer(Pointer.GetNextFreeId(), PointerType.Mouse, true);
            var target = new Point(165, 155);
            Down(mouse, hit);
            Move(mouse, target);
            Up(mouse, target);
            Down(mouse, target, 2);
            Up(mouse, target);
            check(Math.Abs(map.Zoom - 9) < 1e-8 &&
                  Point.Distance(target, map.ToScreen(marker.Latitude, marker.Longitude)) < 0.001,
                "Mouse dragging and double-click zoom retain the marker under the pointer");

            map.Zoom = 2;
            Down(a, new(100, 150));
            Down(b, new(300, 150));
            Move(a, new(300, 150));
            check(map.Zoom == 1 && double.IsFinite(map.CenterLongitude) && double.IsFinite(map.CenterLatitude),
                "Coincident fingers stop at minimum zoom with a valid map centre");
            Move(a, new(100, 150));
            Up(b, new(300, 150));
            Up(a, new(100, 150));
            check(map.Zoom == 2, "Reopening a clamped pinch restores the initial scale without drift");
        }
        finally { host.Close(); }
    }
}
