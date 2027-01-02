using Android.App;
using Android.Content;
using Android.Content.PM;
using Android.OS;
using Android.Views;
using System.Reflection;
using Avalonia.Android;
using MC1.Windows;
using MC1.Windows.Services;
using Xcan.Mobile.Bluetooth;
using Permission = Android.Content.PM.Permission;
using Permissions = Android.Manifest.Permission;

namespace Xcan.Mobile;

#if XCAN_PATCH_PREVIEW && XCAN_FDROID
[Activity(Label = MC1.Core.Services.XcanBuild.FdroidLauncher, Theme = "@style/XcanTheme", MainLauncher = true, Exported = true,
#elif XCAN_PATCH_PREVIEW
[Activity(Label = MC1.Core.Services.XcanBuild.Launcher, Theme = "@style/XcanTheme", MainLauncher = true, Exported = true,
#elif XCAN_PERFORMANCE_PREVIEW && XCAN_FDROID
[Activity(Label = "XCAN F-Droid test", Theme = "@style/XcanTheme", MainLauncher = true, Exported = true,
#elif XCAN_PERFORMANCE_PREVIEW
[Activity(Label = "XCAN Perf 8", Theme = "@style/XcanTheme", MainLauncher = true, Exported = true,
#elif XCAN_16_PREVIEW
[Activity(Label = "XCAN 1.6 Preview", Theme = "@style/XcanTheme", MainLauncher = true, Exported = true,
#else
[Activity(Label = "MeshCore-XCAN", Theme = "@style/XcanTheme", MainLauncher = true, Exported = true,
#endif
    LaunchMode = LaunchMode.SingleTop, WindowSoftInputMode = SoftInput.AdjustResize,
    ConfigurationChanges = ConfigChanges.Orientation | ConfigChanges.ScreenSize | ConfigChanges.ScreenLayout |
                           ConfigChanges.SmallestScreenSize | ConfigChanges.KeyboardHidden | ConfigChanges.UiMode |
                           ConfigChanges.Density)]
[IntentFilter(new[] { Intent.ActionSend }, Categories = new[] { Intent.CategoryDefault }, DataMimeType = "image/*")]
public sealed partial class MainActivity : AvaloniaMainActivity<App>
{
    private const int RadioRequest = 702;
    private const int AlertsRequest = 703;
    private const string Asked = "askedForMessageAlerts";
    private bool _resumed;
    private SurveyGps? _surveyGps;
    private TaskCompletionSource<bool>? _permission;
    private static MainActivity? _current;

    protected override void OnCreate(Bundle? state)
    {
        _current = this;
        MC1.Windows.ViewModels.AppHost.TakeSstvPhoto = TakePhoto;
        SurveyLocation.Phone = _surveyGps = new SurveyGps(this);
        FieldChime.PlayMobilePcm = AndroidFieldChime.Play;
        FieldChime.PlayMobileAlert = AndroidFieldChime.Alert;
        // A notification can create a fresh process. Resolve it only after the
        // saved radio is available, before restoring the previously open chat.
        var token = state == null ? Intent?.Action : null;
        App.MobileLaunchChat = token is { Length: 32 }
            ? core => (core.Notifier as AndroidAlerts)?.Destination(token) : null;
        App.ConfigureMobile = core =>
        {
            var context = Android.App.Application.Context;
            core.Secrets.UseProtection(new KeystorePasswordProtection());
            MC1.Windows.ViewModels.AppHost.MobileVersion = typeof(MainActivity).Assembly
                .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+')[0];
            AndroidBluetooth.Initialize(core, context, AskForBluetoothAsync);
            core.Notifier = new AndroidAlerts(core);
            RadioService.Attach(core);
            MC1.Windows.ViewModels.AppHost.SystemAnimationsEnabled = () =>
                core.Settings.Current.AndroidHorizonMotion || Android.Animation.ValueAnimator.AreAnimatorsEnabled();
        };
        base.OnCreate(state);
        if (state == null) HandleSharedImage(Intent);

        // Android 15 enforces edge-to-edge. Keep the Avalonia surface inside the
        // cutout, navigation area and keyboard, including after a rotation.
        if (OperatingSystem.IsAndroidVersionAtLeast(35) && FindViewById(Android.Resource.Id.Content) is { } content)
        {
            content.SetBackgroundColor(Android.Graphics.Color.Rgb(11, 25, 38));
            content.SetOnApplyWindowInsetsListener(new ContentInsets());
            content.RequestApplyInsets();
        }
    }

    private sealed class ContentInsets : Java.Lang.Object, View.IOnApplyWindowInsetsListener
    {
        public WindowInsets OnApplyWindowInsets(View? view, WindowInsets? insets)
        {
            if (view is null || insets is null) return insets!;
            var safe = insets.GetInsets(WindowInsets.Type.SystemBars() |
                WindowInsets.Type.DisplayCutout() | WindowInsets.Type.Ime());
            view.SetPadding(safe.Left, safe.Top, safe.Right, safe.Bottom);
            return insets;
        }
    }

    private static string[] RadioPermissions => OperatingSystem.IsAndroidVersionAtLeast(31)
        ? [Permissions.BluetoothScan, Permissions.BluetoothConnect] : [Permissions.AccessFineLocation];

    // A second scan or reconnect can arrive while Android still owns the first prompt.
    private static Task<bool> AskForBluetoothAsync()
    {
        // Reconnect attempts with existing permission do not need a visible activity.
        if (RadioPermissions.All(p => Application.Context.CheckSelfPermission(p) == Permission.Granted))
            return Task.FromResult(true);
        var activity = _current;
        if (activity is not { _resumed: true } || activity.IsDestroyed || activity.IsFinishing) return Task.FromResult(false);
        return activity.RequestOnMainThread();
    }

    // First successful Bluetooth link is the first time a background alert is useful.
    // Denial never blocks the radio. Users can change their choice under Notifications.
    internal static void OfferNotifications()
    {
        if (!OperatingSystem.IsAndroidVersionAtLeast(33) || _current is not { _resumed: true } activity ||
            activity._permission != null || activity.IsFinishing || activity.IsDestroyed ||
            activity.CheckSelfPermission(Permissions.PostNotifications) == Permission.Granted) return;
        var prefs = activity.GetPreferences(FileCreationMode.Private)!;
        if (prefs.GetBoolean(Asked, false)) return;
        try
        {
            activity.RequestPermissions([Permissions.PostNotifications], AlertsRequest);
            prefs.Edit()!.PutBoolean(Asked, true)!.Apply();
        }
        catch (Java.Lang.SecurityException) { /* The Android settings link is still available. */ }
    }

    private async Task<bool> RequestOnMainThread()
    {
        var reply = new TaskCompletionSource<Task<bool>>(TaskCreationOptions.RunContinuationsAsynchronously);
        RunOnUiThread(() =>
        {
            if (this != _current || !_resumed || IsFinishing || IsDestroyed) { reply.TrySetResult(Task.FromResult(false)); return; }
            var missing = RadioPermissions.Where(p => CheckSelfPermission(p) != Permission.Granted).ToArray();
            if (missing.Length == 0) { reply.TrySetResult(Task.FromResult(true)); return; }
            if (_permission is not null) { reply.TrySetResult(_permission.Task); return; }
            _permission = new(TaskCreationOptions.RunContinuationsAsynchronously);
            reply.TrySetResult(_permission.Task);
            try { RequestPermissions(missing, RadioRequest); }
            catch (Java.Lang.SecurityException) { _permission.TrySetResult(false); _permission = null; }
        });
        return await reply.Task.Unwrap();
    }

    public override void OnRequestPermissionsResult(int requestCode, string[] permissions, Permission[] grants)
    {
        base.OnRequestPermissionsResult(requestCode, permissions, grants);
        if (requestCode == SurveyGps.Request) { _surveyGps?.PermissionResult(); return; }
        if (requestCode == AlertsRequest)
        {
            if (grants.Length == 0 || grants[0] != Permission.Granted)
                MC1.Windows.ViewModels.AppHost.Main?.ShowToast("Alerts are off", "Your radio stays connected. Enable alerts in Settings → Notifications.");
            else if (_resumed) RadioService.OnVisibilityChanged(true);
            return;
        }
        if (requestCode != RadioRequest) return;
        var pending = _permission;
        _permission = null;
        pending?.TrySetResult(grants.Length > 0 && RadioPermissions.All(p => CheckSelfPermission(p) == Permission.Granted));
    }

    protected override void OnResume()
    {
        base.OnResume();
        _resumed = true;
        RadioService.OnVisibilityChanged(true);
        _surveyGps?.Visibility(true);
        if (Avalonia.Application.Current is App app) app.SetMobileForeground(true);
    }

    protected override void OnNewIntent(Intent? intent)
    {
        base.OnNewIntent(intent);
        if (intent?.Action == Intent.ActionSend) { HandleSharedImage(intent); return; }
        if (MC1.Windows.ViewModels.AppHost.Core?.Notifier is AndroidAlerts alerts)
            alerts.Open(intent?.Action);
    }

    protected override void OnPause()
    {
        _resumed = false;
        _surveyGps?.Visibility(false);
        RadioService.OnVisibilityChanged(false);
        if (Avalonia.Application.Current is App app) app.SetMobileForeground(false);
        base.OnPause();
    }

    protected override void OnDestroy()
    {
        _surveyGps?.Interrupt("GPS stopped when XCAN closed.");
        if (SurveyLocation.Phone == _surveyGps) SurveyLocation.Phone = null;
        _permission?.TrySetResult(false);
        _permission = null;
        _camera?.TrySetResult(null);
        _camera = null;
        if (_current == this)
        {
            _current = null;
            if (IsFinishing && !IsChangingConfigurations && MC1.Windows.ViewModels.AppHost.Core is { } core)
                _ = core.DisconnectAsync();
        }
        base.OnDestroy();
    }
}
