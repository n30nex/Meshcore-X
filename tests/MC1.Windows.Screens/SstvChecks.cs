using System.Buffers.Binary;
using System.Diagnostics;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.VisualTree;
using MC1.Core.Services;
using MC1.Core.Simulation;
using MC1.Core.Sstv;
using MC1.Windows;
using MC1.Windows.Services;
using MC1.Windows.ViewModels;
using MC1.Windows.Views;

internal static class SstvChecks
{
    internal static void Run(string destination, string theme, Action<int> pump)
    {
        static void Require(bool ok, string message)
        {
            if (!ok) throw new InvalidOperationException(message);
        }

        void Until(Func<bool> ready, string message)
        {
            var timer = Stopwatch.StartNew();
            while (!ready() && timer.Elapsed.TotalSeconds < 45) pump(40);
            Require(ready(), message);
        }

        void Wait(Task task)
        {
            Until(() => task.IsCompleted, "Simulator timed out.");
            task.GetAwaiter().GetResult();
        }

        var app = AppHost.Core;
        app.SimulatorFactory = () => new SimulatedRadio(chatter: false);
        Wait(app.ConnectAsync(new ConnectionTarget(ConnectionKind.Simulator, "demo")));
        var session = app.Session!;
        Wait(app.Pictures.JoinAsync(session, default));
        var slot = app.Pictures.CurrentChannel()!.Index;
        var vm = new SstvViewModel();
        var view = new SstvView { DataContext = vm };
        var window = new Window { Width = 920, Height = 820, Content = view };
        void Capture(string name)
        {
            pump(310);
            var scroll = view.GetVisualDescendants().OfType<ScrollViewer>().First();
            Require(scroll.Extent.Width <= scroll.Viewport.Width + 1, "SSTV page is too wide.");
            using var image = window.CaptureRenderedFrame() ?? throw new InvalidOperationException("SSTV render failed.");
            image.Save(Path.Combine(destination, name + "-" + theme.ToLowerInvariant() + ".png"));
        }

        try
        {
            window.Show();
            pump(160);
            vm.Region = "ykf";
            Require(!vm.AutoRepair && vm.Regional && !vm.PrivateMode, "Public listener must start silent.");
            var pixel = Convert.FromBase64String("UklGRj4AAABXRUJQVlA4IDIAAADQAQCdASoQABAAAUAmJaACdLoB+AADsAD+8JCj/4cp8OU+HKf8OU/9QZ8tD5aH63AAAA==");
            var bytes = new byte[4096];
            pixel.CopyTo(bytes, 0);
            BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(4), bytes.Length - 8);
            "JUNK"u8.CopyTo(bytes.AsSpan(pixel.Length));
            BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(pixel.Length + 4), bytes.Length - pixel.Length - 8);
            var source = new SstvImage(bytes, 16, 16);
            var preview = SstvImages.Thumbnail(source) ?? throw new InvalidOperationException("Missing thumbnail.");
            Require(preview.Bytes.Length <= 216, "Preview exceeds the station protocol.");
            var picture = new SstvPicture(source, "Maple", false, preview);
            var missing = new List<byte[]>();
            void Receive(byte[] f) => session.HandleReceived([27, 28, 0, 0, slot, 3, 252, 255, (byte)f.Length, ..f]);
            foreach (var f in picture.ReserveBatch())
            {
                if (f[12] == 2 && f[13] is 2 or 10) continue;
                if (f[12] == 2 && f[13] is 16 or 17 or 23 or 26 or 29 or 31) missing.Add(f);
                else Receive(f);
            }
            Until(() => vm.Buffer != null && vm.CanRequestMissing && vm.Reception.Contains("26/32"), "Incomplete picture, preview or request missing.");
            Require(vm.PacketDetails.Contains("17–18") && vm.RequestCaption.Contains("#ykf"), "Repair details must be visible.");
            Require(!vm.HasReceived, "Never save a thumbnail as a verified picture.");
            Wait(vm.ImportSharedAsync(() => new MemoryStream(pixel)));
            Require(vm.CanSend && !vm.AutoRepair, "Import must preserve explicit consent.");
            Capture("public");
            window.Width = 360;
            window.Height = 780;
            Capture("public-compact");

            vm.UsePrivateCommand.Execute(null);
            pump(150);
            Require(vm.CanListenPrivately && vm.PacketMode == 0, "Short must be ready without choosing the advanced mode.");
            Require(vm.Buffer == null && !vm.CanRequestMissing, "Public controls in private inbox.");
            Require(!view.GetVisualDescendants().OfType<Button>().Any(b => b.IsEffectivelyVisible &&
                (b.Command == vm.SendCommand || b.Command == vm.RequestMissingCommand)), "Wrong send path is visible.");
            Wait(vm.SendCommand.ExecuteAsync(null));
            vm.PacketMode = 1;
            Require(vm.CanListenPrivately, "Binary mode is unavailable on a capable companion.");
            vm.Region = "";
            Require(!vm.CanListenPrivately && !vm.CanSend, "Empty scope must block sending.");
            vm.Region = "ykf";
            vm.PacketMode = 0;
            Capture("private-compact");
            window.Width = 920;
            Capture("private");
            window.Content = null;
            pump(80);
            window.Content = view;
            pump(120);
            Require(vm.PrivateMode && vm.CanSend && vm.Preview != null, "Returning to a private draft must keep it private.");
            Require(!view.GetVisualDescendants().OfType<Button>().Any(b => b.IsEffectivelyVisible &&
                b.Command == vm.SendCommand), "Private draft exposed a public Send button after returning.");
            vm.UsePublicCommand.Execute(null);
            foreach (var frame in missing) Receive(frame);
            Until(() => vm.HasReceived && vm.Buffer == null && !vm.CanRequestMissing, "Verified picture did not replace partial.");
            Capture("verified");
            vm.Route = 1;
            window.Content = null;
            pump(80);
            Require(vm.Route == 0, "Leaving the panel must reset Nearby.");
            Console.WriteLine("SSTV compact + desktop passed. 26/32, preview, scoped request, S4/S5 and verified gallery.");
        }
        finally { window.Close(); }
    }
}
