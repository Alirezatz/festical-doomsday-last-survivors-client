using System.Text;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using FesticalDoomsday.Client.Services;
using FesticalDoomsday.Client.Updates;

namespace FesticalDoomsday.Client.Views;

public partial class UpdateOpcodesWindow : Window
{
    private readonly OpcodeUpdateSettingsStore _settingsStore;
    private readonly OpcodesUpdateService _updateService;
    private CancellationTokenSource? _cancellation;
    private OpcodeUpdateStage? _currentStage;
    private bool _busy;
    private bool _restartRequired;

    // Ordering guard for progress reports: Avalonia does not guarantee that a
    // Progress<T> callback queued just before the service returned runs before
    // the continuation of Update_Click, so a late "Comparing..."/"Extracting..."
    // report used to overwrite the final status after the update had finished.
    // The reporter closes this flag as soon as the awaited update completes
    // (success, failure or cancellation) and every queued report checks it
    // again when it finally runs on the UI thread.
    private int _progressClosed;

    public UpdateOpcodesWindow()
        : this(new OpcodeUpdateSettingsStore())
    {
    }

    public UpdateOpcodesWindow(OpcodeUpdateSettingsStore settingsStore)
    {
        _settingsStore = settingsStore;
        _updateService = new OpcodesUpdateService(
            new GameClientLocator(),
            new ClientVersionDetector(),
            new Il2CppDumperOpcodeSource(),
            new OpcodeJsonWriter(),
            OpcodeTable.DefaultDataPath,
            OpcodeTable.CurrentSnapshot,
            new Il2CppDumperRunner(ConfirmDumperDownloadAsync));
        InitializeUi();
    }

    internal UpdateOpcodesWindow(
        OpcodeUpdateSettingsStore settingsStore,
        OpcodesUpdateService updateService)
    {
        _settingsStore = settingsStore;
        _updateService = updateService;
        InitializeUi();
    }

    private void InitializeUi()
    {
        InitializeComponent();

        var saved = _settingsStore.Load();
        GamePathTextBox.Text = saved.GamePath;
        GamePathTextBox.LostFocus += (_, _) => SaveSettings();

        Localizer.Instance.LanguageChanged += OnLanguageChanged;
        ApplyLanguage();
        CancelButton.Click += Cancel_Click;
        UpdateButton.Click += Update_Click;
        BrowseGameButton.Click += BrowseGame_Click;
        Closing += (_, args) =>
        {
            if (_busy)
            {
                // Never trap the user in a modal dialog: explain, don't swallow.
                StatusText.Text = Text("Cancelling the update first…", "ابتدا به‌روزرسانی را لغو کن…");
                args.Cancel = true;
                return;
            }

            // Saving the path is best-effort on close: a persistence failure
            // must never make the window unclosable.
            SaveSettings();
        };
        Closed += (_, _) =>
        {
            Localizer.Instance.LanguageChanged -= OnLanguageChanged;
            _cancellation?.Dispose();
            _cancellation = null;
        };
    }

    /// <summary>
    /// Asked by the dumper runner only when no Il2CppDumper exists next to
    /// the app (App Data folder) or in the local cache: whether the official
    /// release may be downloaded from GitHub. Runs on the UI thread.
    /// </summary>
    private async Task<bool> ConfirmDumperDownloadAsync(string message, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var confirmed = false;
        await Dispatcher.UIThread.InvokeAsync(async () =>
        {
            confirmed = await Dialogs.ConfirmAsync(
                this,
                Text("Il2CppDumper not found", "Il2CppDumper پیدا نشد"),
                message,
                Text("Download", "دانلود"),
                Text("Cancel", "انصراف"));
        });
        cancellationToken.ThrowIfCancellationRequested();
        return confirmed;
    }

    private void OnLanguageChanged(object? sender, EventArgs e) => ApplyLanguage();

    private void ApplyLanguage()
    {
        Title = Text("Update Client", "به‌روزرسانی کلاینت");
        DialogHeading.Text = Title;
        DialogDescription.Text = Text(
            "Compare this game client with the opcode table. The selected game folder is read-only.",
            "نسخهٔ بازی را با جدول کدهای پیام مقایسه کن. پوشهٔ بازی فقط خواندنی است.");
        GamePathLabel.Text = Text("Game client folder", "پوشهٔ کلاینت بازی");
        BrowseGameButton.Content = Text("Browse…", "انتخاب پوشه…");
        DetectedVersionLabel.Text = Text("Game version", "نسخهٔ بازی");
        CurrentVersionLabel.Text = Text("Client data version", "نسخهٔ داده‌های کلاینت");
        ChangesLabel.Text = Text("Show changed opcodes", "نمایش کدهای پیام تغییر‌یافته");
        CancelButton.Content = _restartRequired ? Text("Close", "بستن") : Text("Cancel", "لغو");
        UpdateButton.Content = _restartRequired
            ? Text("Restart required", "نیاز به راه‌اندازی مجدد")
            : _busy ? Text("Updating…", "در حال به‌روزرسانی…") : Text("Update", "به‌روزرسانی");
        if (string.IsNullOrEmpty(StatusText.Text))
            StatusText.Text = Text("Choose the original game client folder.", "پوشهٔ اصلی کلاینت بازی را انتخاب کن.");
    }

    private async void BrowseGame_Click(object? sender, RoutedEventArgs e)
    {
        try
        {
            var folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
            {
                Title = Text("Select game client folder", "انتخاب پوشهٔ کلاینت بازی"),
                AllowMultiple = false
            });
            if (folders.Count == 0)
                return;

            var path = folders[0].TryGetLocalPath();
            if (string.IsNullOrWhiteSpace(path))
                return;
            GamePathTextBox.Text = path;
            SaveSettings();
        }
        catch (Exception exception)
        {
            ShowError(Text(
                $"The folder picker failed ({exception.GetType().Name}).",
                $"انتخاب پوشه ناموفق بود ({exception.GetType().Name})."));
        }
    }

    private async void Update_Click(object? sender, RoutedEventArgs e)
    {
        if (_busy)
            return;

        if (!SaveSettings())
            return;

        ErrorText.IsVisible = false;
        ErrorText.Text = string.Empty;
        ChangesExpander.IsVisible = false;
        ChangesText.Text = string.Empty;
        DetectedVersionText.Text = "—";
        CurrentVersionText.Text = "—";
        StatusText.Foreground = this.FindResource("MutedStrongBrush") as IBrush;
        StatusText.FontWeight = FontWeight.Normal;
        _currentStage = null;
        Volatile.Write(ref _progressClosed, 0);
        _cancellation = new CancellationTokenSource();
        SetBusy(true);
        StatusText.Text = Text("Validating game client folder…", "در حال بررسی پوشهٔ کلاینت بازی…");

        try
        {
            var progress = new UiProgressReporter(
                ApplyProgress,
                () => Volatile.Read(ref _progressClosed) != 0);
            var result = await _updateService.UpdateAsync(
                new OpcodeUpdateRequest(GamePathTextBox.Text ?? string.Empty),
                progress,
                _cancellation.Token);

            // Close progress before writing the final status: any progress
            // report still queued on the dispatcher must not overwrite it.
            Volatile.Write(ref _progressClosed, 1);
            ApplyUpdateResult(result);
        }
        catch (OperationCanceledException)
        {
            Volatile.Write(ref _progressClosed, 1);
            StatusText.Text = Text("Update cancelled.", "به‌روزرسانی لغو شد.");
        }
        catch (Exception exception)
        {
            Volatile.Write(ref _progressClosed, 1);
            StatusText.Text = Text("Update failed.", "به‌روزرسانی ناموفق بود.");
            ShowError(Text(
                $"Unexpected update error ({exception.GetType().Name}).",
                $"خطای غیرمنتظره در به‌روزرسانی ({exception.GetType().Name})."));
        }
        finally
        {
            Volatile.Write(ref _progressClosed, 1);
            _currentStage = null;
            SetBusy(false);
            _cancellation?.Dispose();
            _cancellation = null;
        }
    }

    private void Cancel_Click(object? sender, RoutedEventArgs e)
    {
        if (_busy)
        {
            if (_currentStage != OpcodeUpdateStage.Writing)
            {
                StatusText.Text = Text("Cancelling…", "در حال لغو…");
                _cancellation?.Cancel();
            }

            return;
        }

        SaveSettings();
        Close();
    }

    private void ApplyProgress(OpcodeUpdateProgress progress)
    {
        _currentStage = progress.Stage;
        StatusText.Text = progress.Message;
        CancelButton.IsEnabled = progress.Stage != OpcodeUpdateStage.Writing;
    }

    /// <summary>
    /// Reports service progress on the Avalonia UI thread and drops reports
    /// that are delivered after the update has completed, so the final status
    /// written by Update_Click can never be overwritten by a queued report.
    /// </summary>
    private sealed class UiProgressReporter(
        Action<OpcodeUpdateProgress> applyProgress,
        Func<bool> isClosed) : IProgress<OpcodeUpdateProgress>
    {
        public void Report(OpcodeUpdateProgress value) =>
            Dispatcher.UIThread.Post(() =>
            {
                if (!isClosed())
                    applyProgress(value);
            });
    }

    private void SetBusy(bool busy)
    {
        _busy = busy;
        GamePathTextBox.IsEnabled = !busy;
        BrowseGameButton.IsEnabled = !busy;
        UpdateButton.IsEnabled = !busy && !_restartRequired;
        // Cancel stays available while busy (except during the brief Writing
        // stage, where ApplyProgress disables it) so there is always an escape.
        CancelButton.IsEnabled = busy ? _currentStage != OpcodeUpdateStage.Writing : true;
        ProgressIndicator.IsVisible = busy;
        ApplyLanguage();
    }

    private bool SaveSettings()
    {
        var result = _settingsStore.Save(new OpcodeUpdateSettings(GamePathTextBox.Text ?? string.Empty));
        if (result.Succeeded)
            return true;

        ShowError(result.Error?.Message);
        return false;
    }

    private void ShowError(string? message)
    {
        ErrorText.Text = message ?? Text("No additional details are available.", "جزئیات بیشتری در دسترس نیست.");
        ErrorText.IsVisible = true;
    }

    private void ShowChanges(IReadOnlyList<OpcodeChange>? changes)
    {
        if (changes is null || changes.Count == 0)
            return;

        var text = new StringBuilder();
        foreach (var change in changes)
        {
            text.Append("0x")
                .Append(change.Opcode.ToString("x4"))
                .Append(": ")
                .Append(change.PreviousName ?? "∅")
                .Append(" → ")
                .AppendLine(change.CurrentName ?? "∅");
        }

        ChangesText.Text = text.ToString();
        ChangesExpander.IsVisible = true;
        ChangesExpander.IsExpanded = true;
    }

    internal void ApplyUpdateResult(OpcodeUpdateResult result)
    {
        if (result.Client is not null)
            DetectedVersionText.Text = FormatClientVersion(result.Client.Version);

        var clientDataVersion = result.Status == OpcodeUpdateStatus.Updated
            ? result.Client?.Version
            : result.CurrentVersion;
        if (!string.IsNullOrWhiteSpace(clientDataVersion))
            CurrentVersionText.Text = FormatClientVersion(clientDataVersion);

        switch (result.Status)
        {
            case OpcodeUpdateStatus.UpToDate:
                StatusText.Text = Text(
                    $"Already up to date (game {FormatClientVersion(result.Client?.Version ?? "unknown")})",
                    $"به‌روز است (بازی {FormatClientVersion(result.Client?.Version ?? "نامشخص")})");
                break;
            case OpcodeUpdateStatus.Updated:
                _restartRequired = true;
                StatusText.Text = Text(
                    $"Update completed successfully. Restart the app to load the updated data. {result.Added} added, {result.Removed} removed, {result.Renamed} renamed; protocol layout ({result.LayoutMessageCount} messages) refreshed.",
                    $"به‌روزرسانی با موفقیت انجام شد. برای بارگذاری داده‌های جدید، برنامه را ببند و دوباره اجرا کن. {result.Added} مورد افزوده، {result.Removed} مورد حذف و {result.Renamed} مورد تغییر نام یافت؛ ساختار پروتکل ({result.LayoutMessageCount} پیام) تازه شد.");
                StatusText.Foreground = this.FindResource("AccentLightTextBrush") as IBrush;
                StatusText.FontWeight = FontWeight.SemiBold;
                UpdateButton.IsEnabled = false;
                if (!string.IsNullOrWhiteSpace(result.CatalogRefresh))
                    StatusText.Text += " " + result.CatalogRefresh;
                if (!string.IsNullOrWhiteSpace(result.GpcLoginRefresh))
                    StatusText.Text += " " + result.GpcLoginRefresh;
                ShowChanges(result.Changes);
                break;
            case OpcodeUpdateStatus.ExtractionNotImplemented:
                StatusText.Text = Text("Extraction not implemented yet.", "استخراج هنوز پیاده‌سازی نشده است.");
                ShowError(result.Error?.Message);
                break;
            case OpcodeUpdateStatus.OutOfDate:
                StatusText.Text = Text("The opcode table is out of date.", "جدول کدهای پیام قدیمی است.");
                ShowError(result.Error?.Message);
                break;
            case OpcodeUpdateStatus.Cancelled:
                StatusText.Text = Text("Update cancelled.", "به‌روزرسانی لغو شد.");
                break;
            case OpcodeUpdateStatus.Preview:
                StatusText.Text = Text("Dry run complete; no files were written.", "پیش‌نمایش تمام شد؛ فایلی نوشته نشد.");
                if (!string.IsNullOrWhiteSpace(result.GpcLoginRefresh))
                    StatusText.Text += " " + result.GpcLoginRefresh;
                ShowChanges(result.Changes);
                break;
            default:
                StatusText.Text = Text("Update failed.", "به‌روزرسانی ناموفق بود.");
                ShowError(result.Error?.Message);
                break;
        }

        ApplyLanguage();
    }

    private string FormatClientVersion(string version) =>
        version.StartsWith("fingerprint:", StringComparison.Ordinal)
            ? Text($"fingerprint {version["fingerprint:".Length..]}",
                $"اثر انگشت {version["fingerprint:".Length..]}")
            : $"v{version}";

    private static string Text(string english, string persian) =>
        Localizer.Instance.IsPersian ? persian : english;
}
