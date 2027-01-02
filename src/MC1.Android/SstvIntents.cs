using Android.App;
using Android.Content;
using Android.OS;
using Android.Provider;
using MC1.Windows.ViewModels;

namespace Xcan.Mobile;

public sealed partial class MainActivity
{
    private const int PictureRequest = 711;
    private TaskCompletionSource<byte[]?>? _camera;
    private int _shares;

    private static Task<byte[]?> TakePhoto()
    {
        var activity = _current;
        if (activity == null || !activity._resumed || activity._camera != null)
            return Task.FromResult<byte[]?>(null);
        var pending = new TaskCompletionSource<byte[]?>(TaskCreationOptions.RunContinuationsAsynchronously);
        activity._camera = pending;
        try
        {
            // Use the camera's small returned bitmap. No camera permission or public photo file.
            activity.StartActivityForResult(new Intent(MediaStore.ActionImageCapture), PictureRequest);
        }
        catch (Exception)
        {
            activity._camera = null;
            pending.TrySetException(new InvalidOperationException(MC1.Core.Localization.L.T("Camera unavailable. Choose a picture instead.")));
        }
        return pending.Task;
    }

    protected override void OnActivityResult(int requestCode, Result resultCode, Intent? data)
    {
        base.OnActivityResult(requestCode, resultCode, data);
        if (requestCode != PictureRequest || _camera is not { } pending) return;
        _camera = null;
        if (resultCode != Result.Ok) { pending.TrySetResult(null); return; }
        try
        {
            using var photo = data?.Extras?.Get("data") as Android.Graphics.Bitmap;
            if (photo == null || (long)photo.Width * photo.Height > 4_000_000) throw new InvalidDataException();
            using var memory = new MemoryStream();
            if (!photo.Compress(Android.Graphics.Bitmap.CompressFormat.Png!, 100, memory)) throw new InvalidDataException();
            pending.TrySetResult(memory.ToArray());
        }
        catch (Exception)
        {
            pending.TrySetException(new InvalidOperationException(MC1.Core.Localization.L.T("Camera unavailable. Choose a picture instead.")));
        }
    }

    private async void HandleSharedImage(Intent? incoming)
    {
        if (incoming?.Action != Intent.ActionSend || incoming.Type?.StartsWith("image/", StringComparison.OrdinalIgnoreCase) != true) return;
        int version = ++_shares;
        try
        {
            if (incoming.GetParcelableExtra(Intent.ExtraStream!) is not Android.Net.Uri uri ||
                uri.Scheme != "content" || string.IsNullOrEmpty(uri.Authority) || uri.Authority == PackageName) return;
            var resolver = ContentResolver!;
            for (int i = 0; i < 60 && (!_resumed || AppHost.Main == null); i++) await Task.Delay(100);
            if (_current != this || !_resumed || version != _shares || AppHost.Main is not { } main ||
                AppHost.Core.Messages.ScreenLocked || main.Tools.Sstv.Busy) return;
            // Read only a single granted image URI, never accept a path, URL, recipient or send instruction.
            if (resolver.GetType(uri)?.StartsWith("image/", StringComparison.OrdinalIgnoreCase) != true) return;
            main.Tools.OpenSstv();
            await main.Tools.Sstv.ImportSharedAsync(() => resolver.OpenInputStream(uri) ?? throw new IOException());
        }
        catch (Exception)
        {
            if (_current == this && _resumed) AppHost.Main?.ShowToast("SSTV", MC1.Core.Localization.L.T("Could not open the shared picture."));
        }
    }
}
