using Avalonia;
using Avalonia.Controls;
using Avalonia.Animation;
using Avalonia.Controls.Documents;
using Avalonia.Markup.Xaml.Styling;
using Avalonia.Controls.Templates;
using Avalonia.Input.Platform;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using MC1.Core.Services;
using MC1.Windows.ViewModels;

namespace MC1.Windows.Services;

/// <summary>Stack phone dialogs in a single activity, including nested prompts and Android Back.</summary>
internal sealed class MobileDialogs : Grid, IDialogService
{
    private readonly List<Action> _back = [];
    private readonly Dictionary<string, IStorageFile> _exports = [];
    private readonly HashSet<string> _imports = [];
    private TopLevel? Host => TopLevel.GetTopLevel(this);
    private static Task<T> Ui<T>(Func<Task<T>> f) =>
        Dispatcher.UIThread.CheckAccess() ? f() : Dispatcher.UIThread.InvokeAsync(f);

    public MobileDialogs(Control content)
    {
        // The generic template can match null selections in unrelated ComboBoxes.
        DataTemplates.Add(new FuncDataTemplate(item => item is RegionPickerViewModel,
            (_, _) => new Views.Mobile.RegionPicker()));
        DataTemplates.Add(new FuncDataTemplate(item => item is ConnectViewModel,
            (_, _) => new Views.Mobile.Connect()));
        var styles = new Uri("avares://MeshCoreOne/Styles/Phone.axaml");
        Styles.Add(new StyleInclude(styles) { Source = styles });
        // Apply the bundled family only to the workspace. The Android compositor
        // still uses its platform default, including for early startup diagnostics.
        var face = new FontFamily("avares://Avalonia.Fonts.Inter/Assets#Inter");
        if (FontManager.Current.TryGetGlyphTypeface(new Typeface(face), out _))
            SetValue(TextElement.FontFamilyProperty, face);
        SetValue(TextElement.FontSizeProperty, 14d);
        Children.Add(content);
        this[!BackgroundProperty] = new Avalonia.Markup.Xaml.MarkupExtensions.DynamicResourceExtension("App.Background");
    }

    public bool DismissTop()
    {
        if (_back.Count == 0) return false;
        _back[^1]();
        return true;
    }

    private Task<bool> Present(object model, string title, Control body, bool sheet, Action? onBack = null)
    {
        var done = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var layer = new Border { Background = new SolidColorBrush(Color.Parse("#96040B15")) };
        var card = new Border
        {
            CornerRadius = sheet ? new CornerRadius(24, 24, 0, 0) : new CornerRadius(0), MaxWidth = sheet ? 520 : 760,
            Margin = new Thickness(0), VerticalAlignment = sheet ? VerticalAlignment.Bottom : VerticalAlignment.Stretch,
        };
        if (model is NodeManagementViewModel node)
        {
            title = L.F("Manage {0}", node.Admin.TypeText);
            // Leave room above the sheet and give the tab scroller a finite viewport,
            // including after rotation or when the keyboard changes the usable area.
            card.MaxWidth = 760;
            card.ClipToBounds = true;
            void ResizeSheet() => card.Height = Math.Max(1, Bounds.Height - Math.Min(26, Bounds.Height * .06));
            ResizeSheet();
            layer.SizeChanged += (_, _) => ResizeSheet();
        }
        var background = model is NodeManagementViewModel or LoginViewModel ? "Glass.Sky" : "App.Surface";
        card[!Border.BackgroundProperty] = new Avalonia.Markup.Xaml.MarkupExtensions.DynamicResourceExtension(background);
        var area = new Grid { RowDefinitions = new RowDefinitions("Auto,*") };
        var header = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), Margin = new Thickness(18,8,12,8) };
        header.Children.Add(new TextBlock { Text = title, TextWrapping = TextWrapping.Wrap, FontSize = 20, FontWeight = FontWeight.Bold, LetterSpacing = -0.3, VerticalAlignment = VerticalAlignment.Center });
        var close = new Button { Content = "×", FontSize = 24, MinHeight = 48, MinWidth = 48, HorizontalContentAlignment = HorizontalAlignment.Center };
        Avalonia.Automation.AutomationProperties.SetName(close, L.T("Close"));
        close.Classes.Add("phoneDismiss");
        SetColumn(close, 1);
        header.Children.Add(close);
        area.Children.Add(header);
        SetRow(body, 1);
        area.Children.Add(body);
        card.Child = area;
        layer.Child = card;
        var prop = model.GetType().GetProperty("Close");
        var canClose = prop?.PropertyType == typeof(Action) && prop.CanWrite;
        void Finish()
        {
            if (!Dispatcher.UIThread.CheckAccess()) { Dispatcher.UIThread.Post(Finish); return; }
            if (done.Task.IsCompleted) return;
            if (canClose) prop!.SetValue(model, null);
            _back.Remove(Back);
            Children.Remove(layer);
            done.TrySetResult(true);
        }
        void Back()
        {
            if (model is ConnectViewModel link)
            {
                link.StopScanCommand.Execute(null);
                if (link.IsConnecting) link.CancelConnectCommand.Execute(null);
            }
            onBack?.Invoke();
            Finish();
        }
        close.Click += (_, _) => Back();
        if (canClose) prop!.SetValue(model, new Action(Finish));
        _back.Add(Back);
        if (AppHost.SystemAnimationsEnabled?.Invoke() == true)
        {
            card.Opacity = 0.4;
            card.Transitions = new Transitions
            {
                new DoubleTransition { Property = OpacityProperty, Duration = TimeSpan.FromMilliseconds(145) }
            };
        }
        Children.Add(layer);
        card.Opacity = 1;
        close.Focus();
        return done.Task;
    }

    public Task ShowDialog(object viewModel, string title, double width = 520, double height = 600) =>
        Ui(() => Present(viewModel, title, new ContentControl
        {
            Content = viewModel, HorizontalContentAlignment = HorizontalAlignment.Stretch,
            VerticalContentAlignment = VerticalAlignment.Stretch,
        }, viewModel is NodeManagementViewModel or LoginViewModel));

    private Task<string?> Message(string title, string message, string? input = null, string? watermark = null,
        bool password = false, bool cancel = false, string? accept = null, bool destructive = false) =>
        Ui<string?>(async () =>
        {
            var content = new StackPanel { Spacing = 16, Margin = new Thickness(18,8,18,18) };
            if (message.Length > 0) content.Children.Add(new SelectableTextBlock { Text = message, TextWrapping = TextWrapping.Wrap });
            TextBox? field = null;
            if (input is not null)
            {
                field = new TextBox { Text = input, Watermark = watermark, MinHeight = 48 };
                if (password) field.PasswordChar = '•';
                content.Children.Add(field);
            }
            string? answer = null;
            var buttons = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Right };
            if (cancel)
            {
                var back = new Button { Content = L.T("Cancel"), Margin = new Thickness(0,0,8,0), MinHeight = 48 };
                back.Click += (_, _) => DismissTop();
                buttons.Children.Add(back);
            }
            var ok = new Button { Content = accept ?? L.T("OK"), MinHeight = 48 };
            ok.Classes.Add(destructive ? "danger" : "accent");
            ok.Click += (_, _) => { answer = field?.Text ?? "ok"; DismissTop(); };
            buttons.Children.Add(ok);
            content.Children.Add(buttons);
            var shown = Present(content, title, new ScrollViewer { Content = content }, true);
            field?.Focus();
            await shown;
            return answer;
        });

    public Task ShowError(string title, string message) => Message(title, message);
    public Task ShowInfo(string title, string message) => Message(title, message);
    public async Task<bool> Confirm(string title, string message, string? confirmText = null, bool destructive = false) =>
        await Message(title, message, cancel: true, accept: confirmText, destructive: destructive) != null;
    public Task<string?> Prompt(string title, string message, string initial = "", string? watermark = null, bool password = false) =>
        Message(title, message, initial, watermark, password, true);

    public Task CopyToClipboard(string text) => Ui(async () =>
    {
        if (Host?.Clipboard is { } clip) await clip.SetTextAsync(text);
        return true;
    });

    public Task<string?> ReadClipboard() => Ui<string?>(async () =>
        Host?.Clipboard is { } clip ? await ClipboardExtensions.TryGetTextAsync(clip) : null);

    public void OpenUrl(string url)
    {
        if (Host is { } host && Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Scheme is "https" or "http" or "mailto")
            _ = host.Launcher.LaunchUriAsync(uri);
    }

    public Task<string?> PickSaveFile(string title, string suggestedName, string extension, string description, string? startFolder = null) =>
        Ui<string?>(async () =>
        {
            if (Host is not { } host) return null;
            var result = await host.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                Title = title, SuggestedFileName = Path.GetFileName(suggestedName), DefaultExtension = extension,
                FileTypeChoices = [new FilePickerFileType(description) { Patterns = ["*." + extension], MimeTypes = [Mime(extension)] }]
            });
            if (result is null) return null;
            // A document URI is not a path. Retain the grant only until its corresponding writer runs.
            var key = Path.Combine(Guid.NewGuid().ToString("N"), Path.GetFileName(result.Name));
            _exports.Add(key, result);
            return key;
        });

    private static string Mime(string ext) => ext switch
    {
        "png" => "image/png", "json" => "application/json", "csv" => "text/csv",
        "txt" => "text/plain", "apk" => "application/vnd.android.package-archive", _ => "application/octet-stream",
    };

    public void ReleaseExport(string path)
    {
        if (_exports.Remove(path, out var file)) file.Dispose();
    }

    public Task WriteText(string path, string text) => WriteDocument(path, async output =>
    {
        await using var writer = new StreamWriter(output, new System.Text.UTF8Encoding(false), 32768, leaveOpen: true);
        await writer.WriteAsync(text);
    });

    public Task WriteBytes(string path, byte[] bytes) => WriteDocument(path, output => output.WriteAsync(bytes, 0, bytes.Length));

    internal async Task<bool> SaveUpdateAsync(string package)
    {
        var destination = await PickSaveFile("Save update", Path.GetFileName(package), "apk", "Android app");
        if (destination == null) return false;
        await WriteDocument(destination, async output =>
        {
            await using var input = File.OpenRead(package);
            await input.CopyToAsync(output);
        });
        return true;
    }

    private async Task WriteDocument(string path, Func<Stream, Task> write)
    {
        if (!_exports.Remove(path, out var file)) throw new IOException("Choose a document to save.");
        using (file)
        {
            // Some providers perform synchronous binder and disk work even on OpenWriteAsync.
            await Task.Run(async () =>
            {
                await using var output = await file.OpenWriteAsync();
                if (output.CanSeek) output.SetLength(0);
                await write(output);
            });
        }
    }

    public void ReleaseImport(string path)
    {
        if (!_imports.Remove(path)) return;
        DeleteTemporary(path);
    }

    private static void DeleteTemporary(string path)
    {
        try { File.Delete(path); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* Private cache. */ }
    }

    public async Task<string?> PickOpenFile(string title, string[] extensions, string description)
    {
        try { return await ChooseFile(title, extensions, description); }
        catch (OperationCanceledException) { return null; }
        catch (Exception ex)
        {
            await ShowError(title, ex is InvalidDataException ? ex.Message : L.T("Couldn't read the file"));
            return null;
        }
    }

    private Task<string?> ChooseFile(string title, string[] extensions, string description) =>
        Ui<string?>(async () =>
        {
            if (Host is not { } host) return null;
            var files = await host.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = title, AllowMultiple = false, FileTypeFilter = [new FilePickerFileType(description)
                { Patterns = extensions.Select(x => "*." + x).ToList(), MimeTypes = ["*/*"] }]
            });
            if (files.Count == 0) return null;
            using var item = files[0];
            var ext = Path.GetExtension(item.Name).TrimStart('.');
            if (!extensions.Contains(ext, StringComparer.OrdinalIgnoreCase)) { await ShowError(title, description); return null; }
            var path = Path.Combine(Path.GetTempPath(), "xcan-import-" + Guid.NewGuid().ToString("N") + "." + ext);
            try
            {
                await Task.Run(async () =>
                {
                    await using var input = await item.OpenReadAsync();
                    await using var output = File.Open(path, FileMode.CreateNew, FileAccess.Write);
                    await CopyImport(input, output);
                });
                _imports.Add(path);
                return path;
            }
            catch { DeleteTemporary(path); throw; }
        });

    internal static async Task CopyImport(Stream input, Stream output, long limit = 128L * 1024 * 1024)
    {
        var buffer = new byte[65536];
        long total = 0;
        int count;
        while ((count = await input.ReadAsync(buffer).ConfigureAwait(false)) != 0)
        {
            total += count;
            if (total > limit) throw new InvalidDataException("File exceeds 128 MB.");
            await output.WriteAsync(buffer.AsMemory(0, count)).ConfigureAwait(false);
        }
    }
}
