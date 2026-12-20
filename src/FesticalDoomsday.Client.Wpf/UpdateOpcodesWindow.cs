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
                _status.Text = Localizer.Instance.Format("TextCancellingUpdateFirst");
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
                Localizer.Instance.Format("TextIl2CppDumperNotFound"),
                message,
                Localizer.Instance.Format("TextDownload"),
                Localizer.Instance.Format("DialogCancel"));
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

    private void ApplyLanguage()
    {
        var rightToLeft = Localizer.Instance.IsRightToLeft;
        FlowDirection = rightToLeft ? System.Windows.FlowDirection.RightToLeft : System.Windows.FlowDirection.LeftToRight;
        Title = Localizer.Instance.Format("UpdateOpcodes");
        _heading.Text = Title;
        _description.Text = Localizer.Instance.Format("TextUpdateClientDescription");
        _gamePathLabel.Text = Localizer.Instance.Format("TextGameClientFolder");
        _browse.Content = Localizer.Instance.Format("TextBrowse");
        _detectedLabel.Text = Localizer.Instance.Format("TextDetectedVersion");
        _cancel.Content = Localizer.Instance.Format("DialogCancel");
        _update.Content = _busy
            ? Localizer.Instance.Format("TextUpdating")
            : Localizer.Instance.Format("TextUpdate");
        if (_status.Text.Length == 0)
            _status.Text = Localizer.Instance.Format("TextChooseOriginalGameClient");
    }

    private void Browse_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var dialog = new OpenFolderDialog
            {
                Title = Localizer.Instance.Format("TextSelectGameClientFolder"),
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
            ShowError(Localizer.Instance.Format("TextFolderPickerFailed", exception.GetType().Name));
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
        _status.Text = Localizer.Instance.Format("TextValidatingGameClientFolder");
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
                    _status.Text = Localizer.Instance.Format("TextUpToDateClient", FormatClientVersion(result.Client?.Version ?? Localizer.Instance["UnknownValue"]));
                    break;
                case OpcodeUpdateStatus.Updated:
                    _status.Text = Localizer.Instance.Format("TextDoneAddedRemovedRenamed", result.Added, result.Removed, result.Renamed, result.LayoutMessageCount);
                    if (!string.IsNullOrWhiteSpace(result.CatalogRefresh))
                        _status.Text += " " + result.CatalogRefresh;
                    if (!string.IsNullOrWhiteSpace(result.GpcLoginRefresh))
                        _status.Text += " " + result.GpcLoginRefresh;
                    break;
                case OpcodeUpdateStatus.ExtractionNotImplemented:
                    _status.Text = Localizer.Instance.Format("TextExtractionNotImplemented");
                    ShowError(result.Error?.Message);
                    break;
                case OpcodeUpdateStatus.OutOfDate:
                    _status.Text = Localizer.Instance.Format("TextOpcodeTableOutOfDate");
                    ShowError(result.Error?.Message);
                    break;
                case OpcodeUpdateStatus.Cancelled:
                    _status.Text = Localizer.Instance.Format("TextUpdateCancelled");
                    break;
                case OpcodeUpdateStatus.Preview:
                    _status.Text = Localizer.Instance.Format("TextDryRunCompleteFiles");
                    if (!string.IsNullOrWhiteSpace(result.GpcLoginRefresh))
                        _status.Text += " " + result.GpcLoginRefresh;
                    break;
                default:
                    _status.Text = Localizer.Instance.Format("TextUpdateFailed");
                    ShowError(result.Error?.Message);
                    break;
            }
        }
        catch (OperationCanceledException)
        {
            Volatile.Write(ref _progressClosed, 1);
            _status.Text = Localizer.Instance.Format("TextUpdateCancelled");
        }
        catch (Exception exception)
        {
            Volatile.Write(ref _progressClosed, 1);
            _status.Text = Localizer.Instance.Format("TextUpdateFailed");
            ShowError(Localizer.Instance.Format("TextUnexpectedUpdateError", exception.GetType().Name));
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
                _status.Text = Localizer.Instance.Format("TextCancelling");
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
        _error.Text = message ?? Localizer.Instance.Format("TextNoAdditionalDetails");
        _error.Visibility = Visibility.Visible;
    }

    private static string FormatClientVersion(string version) =>
        version.StartsWith("fingerprint:", StringComparison.Ordinal)
            ? Localizer.Instance.Format("TextFingerprint", version["fingerprint:".Length..])
            : $"v{version}";
}
