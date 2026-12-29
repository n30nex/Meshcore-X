using Avalonia;
using Avalonia.Media;
using MC1.Core.Services;
using MC1.Windows.Services;
using System.Diagnostics;

namespace MC1.Windows;

public static class Program
{
    private static Mutex? _singleInstance;

    [STAThread]
    public static int Main(string[] args)
    {
        _singleInstance = new Mutex(true, AppPaths.ActiveProfile + ".SingleInstance", out var isFirst);
        if (!isFirst && !args.Contains("--allow-multiple"))
        {
            SingleInstance.SignalExistingInstance(args);
            return 0;
        }
        try
        {
            var settings = OperatingSystem.IsWindows() ? new SettingsStore(AppPaths.Settings) : null;
            var exit = ConfigureDesktop(settings).StartWithClassicDesktopLifetime(args, Avalonia.Controls.ShutdownMode.OnExplicitShutdown);
            if (exit == 0 && isFirst && OperatingSystem.IsWindows() && App.PendingUpdate is { } update)
                RestartWithUpdate(update.Path, update.Package);
            return exit;
        }
        catch (Exception ex)
        {
            try
            {
                var dir = AppPaths.Logs;
                Directory.CreateDirectory(dir);
                File.AppendAllText(Path.Combine(dir, "crash.log"), $"{DateTime.Now:O} {ex}\n");
            }
            catch { /* ignore */ }
            throw;
        }
    }

    private static void RestartWithUpdate(string path, ReleasePackage package)
    {
        var executable = Environment.ProcessPath!;
        string? backup = null;
        try
        {
            backup = WindowsPackageUpdate.Apply(path, package.Sha256, ReleaseUpdates.ParseTag(package.Tag)!, package.Size);
        }
        catch (Exception ex)
        {
            LogUpdateFailure(ex);
        }
        // The successor must acquire a new instance mutex, not signal the just-closed window.
        _singleInstance!.ReleaseMutex();
        _singleInstance.Dispose();
        if (backup != null)
        {
            try
            {
                using var started = Process.Start(new ProcessStartInfo(executable) { UseShellExecute = false });
                if (started != null && (!started.WaitForExit(10000) || started.ExitCode == 0)) return;
            }
            catch (Exception ex) { LogUpdateFailure(ex); }
            WindowsPackageUpdate.Rollback(backup);
        }
        using var restored = Process.Start(new ProcessStartInfo(executable, "--update-failed") { UseShellExecute = false });
    }

    private static void LogUpdateFailure(Exception ex)
    {
        try { File.AppendAllText(Path.Combine(AppPaths.Logs, "update.log"), $"{DateTime.Now:O} {ex.GetType().Name} (0x{ex.HResult:X8}){Environment.NewLine}"); }
        catch { /* A read-only install may also have restricted logging. */ }
    }

    public static AppBuilder BuildAvaloniaApp() => ConfigureDesktop(null);

    // The Windows GPU driver and swap chain outlive the mini map. Prefer
    // software rendering and retain Avalonia's automatic fallback when opted in.
    internal static Win32PlatformOptions WindowsOptions(bool accelerated) => accelerated
        ? new() { OverlayPopups = true }
        : new() { OverlayPopups = true, RenderingMode = [Win32RenderingMode.Software] };

    internal static AppBuilder ConfigureDesktop(SettingsStore? settings) =>
        AppBuilder.Configure(() => new App { StartupSettings = settings })
            .UsePlatformDetect()
            .WithInterFont()
            .With(FontOptions)
            .With(WindowsOptions(settings?.Current.WindowsHardwareAcceleration == true))
            .LogToTrace();

    /// <summary>Emoji in names and messages come from the colour emoji font rather than a monochrome symbol font.</summary>
    public static FontManagerOptions FontOptions => new()
    {
        DefaultFamilyName = "fonts:Inter#Inter",
        FontFallbacks =
        [
            new FontFallback { FontFamily = new FontFamily("Segoe UI Emoji") },
            new FontFallback { FontFamily = new FontFamily("Noto Color Emoji") },
            new FontFallback { FontFamily = new FontFamily("Apple Color Emoji") },
            new FontFallback { FontFamily = new FontFamily("Segoe UI Symbol") },
        ],
    };
}

/// <summary>Brings the running instance to the front when the app is launched a second time.</summary>
internal static class SingleInstance
{
    private static readonly string PipeName = AppPaths.ActiveProfile + ".Activate";
    public static event Action<string[]>? ActivationRequested;

    public static void SignalExistingInstance(string[] args)
    {
        try
        {
            using var client = new System.IO.Pipes.NamedPipeClientStream(".", PipeName, System.IO.Pipes.PipeDirection.Out);
            client.Connect(1000);
            var bytes = System.Text.Encoding.UTF8.GetBytes(string.Join("\n", args));
            client.Write(bytes.Length == 0 ? [0] : bytes);
        }
        catch { /* the other instance may be starting up */ }
    }

    public static void Listen()
    {
        _ = Task.Run(async () =>
        {
            while (true)
            {
                try
                {
                    using var server = new System.IO.Pipes.NamedPipeServerStream(PipeName, System.IO.Pipes.PipeDirection.In, 1,
                        System.IO.Pipes.PipeTransmissionMode.Byte, System.IO.Pipes.PipeOptions.Asynchronous);
                    await server.WaitForConnectionAsync().ConfigureAwait(false);
                    using var ms = new MemoryStream();
                    await server.CopyToAsync(ms).ConfigureAwait(false);
                    var text = System.Text.Encoding.UTF8.GetString(ms.ToArray()).Trim('\0');
                    ActivationRequested?.Invoke(text.Split('\n', StringSplitOptions.RemoveEmptyEntries));
                }
                catch { await Task.Delay(1000).ConfigureAwait(false); }
            }
        });
    }
}
