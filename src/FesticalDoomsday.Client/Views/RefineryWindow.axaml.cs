using System.Globalization;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using FesticalDoomsday.Client.Models;
using FesticalDoomsday.Client.Services;

namespace FesticalDoomsday.Client.Views;

/// <summary>
/// The Refinery form of one account: choose the automation steps (refill the
/// empty vats, harvest the finished ones into the bag, level up when the
/// refinement experience allows it) and press Start. The backend loop then
/// keeps every vat busy, harvesting each one at its server ready time, and
/// reports every step back through <see cref="ApplyState"/>.
/// </summary>
public partial class RefineryWindow : Window
{
    private Func<string>? _statusText;
    private string _statusLevel = "info";
    private bool _running;
    private uint _level;
    private ulong _exp;
    private int _landsTotal;
    private int _landsEmpty;
    private int _landsGrowing;
    private int _landsReady;
    private long _nextReadyTime;

    public RefineryWindow() : this(null)
    {
    }

    public RefineryWindow(AccountSession? account)
    {
        Account = account;
        InitializeComponent();
        if (account is not null)
            DataContext = account;
        FlowDirection = Localizer.Instance.IsRightToLeft
            ? FlowDirection.RightToLeft
            : FlowDirection.LeftToRight;
        Localizer.Instance.LanguageChanged += LanguageChanged;
        Closed += (_, _) => Localizer.Instance.LanguageChanged -= LanguageChanged;
        // The form has no window border; it is moved by pressing it anywhere.
        WindowDrag.Attach(this);

        UpdateStartButton();
        if (account is { IsConnected: false })
            SetStatus(() => Localizer.Instance["RefineryConnectHint"], "error");
    }

    /// <summary>The account this form belongs to.</summary>
    public AccountSession? Account { get; }

    /// <summary>Raised by Start with the chosen steps encoded as a mode string.</summary>
    public event Action<AccountSession, string>? StartRequested;

    /// <summary>Raised by the same button while the automation is running.</summary>
    public event Action<AccountSession>? StopRequested;

    /// <summary>
    /// The backend's latest Refinery state for this account: running flag,
    /// status key, the human-readable message, and the vat counters with the
    /// next ready time (unix seconds, 0 when nothing is refining).
    /// </summary>
    public void ApplyState(
        bool enabled,
        string status,
        string message,
        uint level,
        ulong exp,
        int landsTotal,
        int landsEmpty,
        int landsGrowing,
        int landsReady,
        long nextReadyTime)
    {
        _running = enabled;
        _level = level;
        _exp = exp;
        _landsTotal = landsTotal;
        _landsEmpty = landsEmpty;
        _landsGrowing = landsGrowing;
        _landsReady = landsReady;
        _nextReadyTime = nextReadyTime;
        PlantCheck.IsEnabled = !enabled;
        HarvestCheck.IsEnabled = !enabled;
        LevelCheck.IsEnabled = !enabled;
        UpdateStartButton();
        SetStatus(() => message, status is "error" or "no_refinery" ? "error" : "info");
        UpdateDetails();
    }

    private void LanguageChanged(object? sender, EventArgs e)
    {
        FlowDirection = Localizer.Instance.IsRightToLeft
            ? FlowDirection.RightToLeft
            : FlowDirection.LeftToRight;
        UpdateStartButton();
        UpdateDetails();
        if (_statusText is not null)
            SetStatus(_statusText, _statusLevel);
    }

    private void UpdateDetails()
    {
        DetailsText.IsVisible = _landsTotal > 0;
        if (_landsTotal == 0)
            return;
        var nextReady = _nextReadyTime > 0
            ? Localizer.Instance.Format("RefineryNextReady",
                DateTimeOffset.FromUnixTimeSeconds(_nextReadyTime).ToLocalTime()
                    .ToString("HH:mm:ss", CultureInfo.InvariantCulture))
            : string.Empty;
        DetailsText.Text = Localizer.Instance.Format("RefineryDetails",
            _level,
            _exp.ToString("N0", CultureInfo.InvariantCulture),
            _landsTotal,
            _landsEmpty,
            _landsGrowing,
            _landsReady,
            nextReady);
    }

    private void UpdateStartButton()
    {
        var text = Localizer.Instance[_running ? "RefineryStop" : "RefineryStart"];
        StartButton.Content = text;
        AutomationProperties.SetName(StartButton, text);
        StartButton.IsEnabled = _running ||
            PlantCheck.IsChecked == true ||
            HarvestCheck.IsChecked == true ||
            LevelCheck.IsChecked == true;
    }

    private void SetStatus(Func<string> text, string level)
    {
        _statusText = text;
        _statusLevel = level;
        StatusText.Text = text();
        StatusText.Foreground = level switch
        {
            "success" => Brush("AccentLightTextBrush"),
            "error" => Brush("DangerTextBrush"),
            _ => Brush("MutedStrongBrush")
        };
    }

    private IBrush Brush(string key) =>
        this.TryFindResource(key, out var value) && value is IBrush brush ? brush : Brushes.Gray;

    // ---- events ------------------------------------------------------------

    private void Options_Changed(object? sender, RoutedEventArgs e) => UpdateStartButton();

    private void StartButton_Click(object? sender, RoutedEventArgs e)
    {
        if (Account is not { } account)
            return;
        if (_running)
        {
            StopRequested?.Invoke(account);
            return;
        }

        var mode =
            $"plant={(PlantCheck.IsChecked == true ? 1 : 0)};" +
            $"harvest={(HarvestCheck.IsChecked == true ? 1 : 0)};" +
            $"levelup={(LevelCheck.IsChecked == true ? 1 : 0)}";
        StartRequested?.Invoke(account, mode);
    }

    private void Close_Click(object? sender, RoutedEventArgs e) => Close();

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Key == Key.Escape)
            Close();
    }
}
