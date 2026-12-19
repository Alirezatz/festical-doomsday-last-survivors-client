using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using FesticalDoomsday.Client.Services;
using FesticalDoomsday.Client.Updates;
using Microsoft.Win32;

namespace FesticalDoomsday.Client.Wpf;

/// <summary>
/// WPF counterpart of the Avalonia opcode updater: locate the game client,
/// detect its version, and refresh the runtime opcode table through the
/// shared Core service.
/// </summary>
public sealed class UpdateOpcodesWindow : Window
{
    private readonly OpcodeUpdateSettingsStore _settingsStore;
    private readonly OpcodesUpdateService _updateService;
    private readonly TextBox _gamePath = new() { MinWidth = 340 };
    private readonly TextBlock _detected = new();
    private readonly TextBlock _status = new() { TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _error = new() { TextWrapping = TextWrapping.Wrap };
    private readonly Button _browse = new();
    private readonly Button _update = new();
    private readonly Button _cancel = new();
    private readonly ProgressBar _progress = new()
    {
        IsIndeterminate = true,
        Height = 6,
        Visibility = Visibility.Collapsed,
        Margin = new Thickness(0, 10, 0, 0)
    };
    private readonly TextBlock _heading = new();
    private readonly TextBlock _description = new();
    private readonly TextBlock _gamePathLabel = new();
    private readonly TextBlock _detectedLabel = new();
    private CancellationTokenSource? _cancellation;
    private OpcodeUpdateStage? _currentStage;
    private bool _busy;

    // Ordering guard for progress reports: a report queued on the dispatcher
    // just before the service returned must never overwrite the final status
    // written by Update_Click after the update has completed. The reporter
    // checks this flag again when each queued report finally runs.
    private int _progressClosed;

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

    internal UpdateOpcodesWindow(OpcodeUpdateSettingsStore settingsStore, OpcodesUpdateService updateService)
    {
        _settingsStore = settingsStore;
        _updateService = updateService;
        InitializeUi();
    }

    private void InitializeUi()
    {
        Width = 560;
        MinWidth = 460;
        SizeToContent = SizeToContent.Height;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Background = (Brush)Application.Current.FindResource("WindowBackgroundBrush");
        Foreground = (Brush)Application.Current.FindResource("InkBrush");

        var root = new StackPanel { Margin = new Thickness(22) };
        _heading.FontSize = 19;
        _heading.FontWeight = FontWeights.Bold;
        _heading.Margin = new Thickness(0, 0, 0, 6);
        root.Children.Add(_heading);
        _description.Margin = new Thickness(0, 0, 0, 14);
        root.Children.Add(_description);

        _gamePathLabel.Margin = new Thickness(0, 0, 0, 5);
        root.Children.Add(_gamePathLabel);
        var pathRow = new StackPanel { Orientation = Orientation.Horizontal };
        pathRow.Children.Add(_gamePath);
        _browse.Margin = new Thickness(8, 0, 0, 0);
        _browse.Padding = new Thickness(12, 5, 12, 5);
        _browse.Click += Browse_Click;
        pathRow.Children.Add(_browse);
        root.Children.Add(pathRow);
        _gamePath.LostFocus += (_, _) => SaveSettings();

        var detectedRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 12, 0, 0) };
        detectedRow.Children.Add(_detectedLabel);
        _detected.Margin = new Thickness(8, 0, 0, 0);
        detectedRow.Children.Add(_detected);
        root.Children.Add(detectedRow);

        _status.Margin = new Thickness(0, 12, 0, 0);
        root.Children.Add(_status);
        _error.Foreground = (Brush)Application.Current.FindResource("DangerTextBrush");
        _error.Visibility = Visibility.Collapsed;
        root.Children.Add(_error);
        root.Children.Add(_progress);

        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 18, 0, 0)
        };
        _cancel.Padding = new Thickness(14, 6, 14, 6);
        _cancel.Margin = new Thickness(0, 0, 8, 0);
        _cancel.Click += Cancel_Click;
        buttons.Children.Add(_cancel);
        _update.Padding = new Thickness(14, 6, 14, 6);
        _update.Style = (Style)Application.Current.FindResource("PrimaryButton");
        _update.Click += Update_Click;
        buttons.Children.Add(_update);
        root.Children.Add(buttons);
        Content = root;

        _gamePath.Text = _settingsStore.Load().GamePath;
        Localizer.Instance.LanguageChanged += LanguageChanged;
        ApplyLanguage();
        Closing += (_, args) =>
        {
            if (_busy)
            {
                _status.Text = Text("Cancelling the update first…", "ابتدا به‌روزرسانی را لغو کن…");
                args.Cancel = true;
                return;
            }

            SaveSettings();
        };
        Closed += (_, _) =>
        {
            Localizer.Instance.LanguageChanged -= LanguageChanged;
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
        var answer = false;
        await Dispatcher.InvokeAsync(() =>
        {
            // Localized confirm dialog (the OS MessageBox buttons are always
            // English Yes/No, which breaks the Persian UI).
            answer = ConfirmDialog.Show(
                this,
                Text("Il2CppDumper not found", "Il2CppDumper پیدا نشد"),
                message,
                Text("Download", "دانلود"),
                Text("Cancel", "لغو"));
        });
        cancellationToken.ThrowIfCancellationRequested();
        return answer;
    }

    private void LanguageChanged(object? sender, EventArgs e)
    {
        if (!Dispatcher.CheckAccess())
        {
            if (!Dispatcher.HasShutdownStarted)
                Dispatcher.BeginInvoke(new Action(ApplyLanguage));
            return;
        }
        ApplyLanguage();
    }

    private static string Text(string english, string persian) =>
        Localizer.Instance.IsPersian ? persian : english;

    private void ApplyLanguage()
    {
        var persian = Localizer.Instance.IsPersian;
        FlowDirection = persian ? System.Windows.FlowDirection.RightToLeft : System.Windows.FlowDirection.LeftToRight;
        Title = Text("Update Client", "به‌روزرسانی کلاینت");
        _heading.Text = Title;
        _description.Text = Text(
            "Compare this game client with the opcode table. The selected game folder is read-only.",
            "نسخهٔ بازی را با جدول کدهای پیام مقایسه کن. پوشهٔ بازی فقط خواندنی است.");
        _gamePathLabel.Text = Text("Game client folder", "پوشهٔ کلاینت بازی");
        _browse.Content = Text("Browse…", "انتخاب پوشه…");
        _detectedLabel.Text = Text("Detected version", "نسخهٔ شناسایی‌شده");
        _cancel.Content = Text("Cancel", "لغو");
        _update.Content = _busy
            ? Text("Updating…", "در حال به‌روزرسانی…")
            : Text("Update", "به‌روزرسانی");
        if (_status.Text.Length == 0)
            _status.Text = Text("Choose the original game client folder.", "پوشهٔ اصلی کلاینت بازی را انتخاب کن.");
    }

    private void Browse_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var dialog = new OpenFolderDialog
            {
                Title = Text("Select game client folder", "انتخاب پوشهٔ کلاینت بازی"),
                Multiselect = false
            };
            if (dialog.ShowDialog(this) == true && !string.IsNullOrWhiteSpace(dialog.FolderName))
            {
                _gamePath.Text = dialog.FolderName;
                SaveSettings();
            }
        }
        catch (Exception exception)
        {
            ShowError(Text(
                $"The folder picker failed ({exception.GetType().Name}).",
                $"انتخاب پوشه ناموفق بود ({exception.GetType().Name})."));
        }
    }

    private async void Update_Click(object sender, RoutedEventArgs e)
    {
        if (_busy || !SaveSettings())
            return;
        _error.Visibility = Visibility.Collapsed;
        _detected.Text = "—";
        _currentStage = null;
        Volatile.Write(ref _progressClosed, 0);
        _cancellation = new CancellationTokenSource();
        SetBusy(true);
        _status.Text = Text("Validating game client folder…", "در حال بررسی پوشهٔ کلاینت بازی…");
        try
        {
            var progress = new UiProgressReporter(
                Dispatcher,
                ApplyProgress,
                () => Volatile.Read(ref _progressClosed) != 0);
            var result = await _updateService.UpdateAsync(
                new OpcodeUpdateRequest(_gamePath.Text ?? string.Empty),
                progress,
                _cancellation.Token);
            // Close progress before writing the final status: any progress
            // report still queued on the dispatcher must not overwrite it.
            Volatile.Write(ref _progressClosed, 1);
            if (result.Client is not null)
                _detected.Text = FormatClientVersion(result.Client.Version);
            switch (result.Status)
            {
                case OpcodeUpdateStatus.UpToDate:
                    _status.Text = Text(
                        $"Already up to date (client {FormatClientVersion(result.Client?.Version ?? "unknown")})",
                        $"به‌روز است (کلاینت {FormatClientVersion(result.Client?.Version ?? "نامشخص")})");
                    break;
                case OpcodeUpdateStatus.Updated:
                    _status.Text = Text(
                        $"Done: {result.Added} added, {result.Removed} removed, {result.Renamed} renamed; protocol layout ({result.LayoutMessageCount} messages) refreshed. Restart the app to use the updated data.",
                        $"تمام شد: {result.Added} افزوده، {result.Removed} حذف، {result.Renamed} تغییر نام؛ ساختار پروتکل ({result.LayoutMessageCount} پیام) تازه شد. برای استفاده از داده‌های جدید برنامه را دوباره اجرا کن.");
                    if (!string.IsNullOrWhiteSpace(result.CatalogRefresh))
                        _status.Text += " " + result.CatalogRefresh;
                    if (!string.IsNullOrWhiteSpace(result.GpcLoginRefresh))
                        _status.Text += " " + result.GpcLoginRefresh;
                    break;
                case OpcodeUpdateStatus.ExtractionNotImplemented:
                    _status.Text = Text("Extraction not implemented yet.", "استخراج هنوز پیاده‌سازی نشده است.");
                    ShowError(result.Error?.Message);
                    break;
                case OpcodeUpdateStatus.OutOfDate:
                    _status.Text = Text("The opcode table is out of date.", "جدول کدهای پیام قدیمی است.");
                    ShowError(result.Error?.Message);
                    break;
                case OpcodeUpdateStatus.Cancelled:
                    _status.Text = Text("Update cancelled.", "به‌روزرسانی لغو شد.");
                    break;
                case OpcodeUpdateStatus.Preview:
                    _status.Text = Text("Dry run complete; no files were written.", "پیش‌نمایش تمام شد؛ فایلی نوشته نشد.");
                    if (!string.IsNullOrWhiteSpace(result.GpcLoginRefresh))
                        _status.Text += " " + result.GpcLoginRefresh;
                    break;
                default:
                    _status.Text = Text("Update failed.", "به‌روزرسانی ناموفق بود.");
                    ShowError(result.Error?.Message);
                    break;
            }
        }
        catch (OperationCanceledException)
        {
            Volatile.Write(ref _progressClosed, 1);
            _status.Text = Text("Update cancelled.", "به‌روزرسانی لغو شد.");
        }
        catch (Exception exception)
        {
            Volatile.Write(ref _progressClosed, 1);
            _status.Text = Text("Update failed.", "به‌روزرسانی ناموفق بود.");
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

    private void Cancel_Click(object sender, RoutedEventArgs e)
    {
        if (_busy)
        {
            if (_currentStage != OpcodeUpdateStage.Writing)
            {
                _status.Text = Text("Cancelling…", "در حال لغو…");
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
        _status.Text = progress.Message;
        _cancel.IsEnabled = progress.Stage != OpcodeUpdateStage.Writing;
    }

    /// <summary>
    /// Reports service progress on the WPF UI thread and drops reports that
    /// are delivered after the update has completed, so the final status
    /// written by Update_Click can never be overwritten by a queued report.
    /// </summary>
    private sealed class UiProgressReporter(
        Dispatcher dispatcher,
        Action<OpcodeUpdateProgress> applyProgress,
        Func<bool> isClosed) : IProgress<OpcodeUpdateProgress>
    {
        public void Report(OpcodeUpdateProgress value) =>
            _ = dispatcher.InvokeAsync(() =>
            {
                if (!isClosed())
                    applyProgress(value);
            });
    }

    private void SetBusy(bool busy)
    {
        _busy = busy;
        _gamePath.IsEnabled = !busy;
        _browse.IsEnabled = !busy;
        _update.IsEnabled = !busy;
        _cancel.IsEnabled = busy ? _currentStage != OpcodeUpdateStage.Writing : true;
        _progress.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
        ApplyLanguage();
    }

    private bool SaveSettings()
    {
        var result = _settingsStore.Save(new OpcodeUpdateSettings(_gamePath.Text ?? string.Empty));
        if (result.Succeeded)
            return true;
        ShowError(result.Error?.Message);
        return false;
    }

    private void ShowError(string? message)
    {
        _error.Text = message ?? Text("No additional details are available.", "جزئیات بیشتری در دسترس نیست.");
        _error.Visibility = Visibility.Visible;
    }

    private static string FormatClientVersion(string version) =>
        version.StartsWith("fingerprint:", StringComparison.Ordinal)
            ? Text($"fingerprint {version["fingerprint:".Length..]}",
                $"اثر انگشت {version["fingerprint:".Length..]}")
            : $"v{version}";
}
