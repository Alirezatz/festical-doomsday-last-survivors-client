using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using FesticalDoomsday.Client.Models;
using FesticalDoomsday.Client.Services;

namespace FesticalDoomsday.Client.Wpf;

/// <summary>
/// WPF counterpart of the Avalonia Refinery form: choose the automation
/// steps (refill the empty vats, harvest the finished ones into the bag,
/// level up when the refinement experience allows it) and press Start. The
/// backend loop then keeps every Smelting Vat busy on the server's own
/// ready times, and reports every step back through <see cref="ApplyState"/>.
/// </summary>
public sealed class RefineryWindow : Window
{
    private readonly AccountSession _account;
    private readonly CheckBox _plantCheck = new() { IsChecked = true };
    private readonly CheckBox _harvestCheck = new() { IsChecked = true };
    private readonly CheckBox _levelCheck = new() { IsChecked = true };
    private readonly TextBlock _status = new() { TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _details = new() { TextWrapping = TextWrapping.Wrap, Visibility = Visibility.Collapsed };
    private readonly Button _start = new();
    private readonly TextBlock _heading = new();
    private readonly TextBlock _description = new();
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

    public RefineryWindow(AccountSession account)
    {
        _account = account;
        Width = 560;
        MinWidth = 480;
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
        _description.TextWrapping = TextWrapping.Wrap;
        root.Children.Add(_description);

        foreach (var check in new[] { _plantCheck, _harvestCheck, _levelCheck })
        {
            check.Checked += (_, _) => UpdateStartButton();
            check.Unchecked += (_, _) => UpdateStartButton();
            root.Children.Add(check);
        }

        _status.Margin = new Thickness(0, 14, 0, 0);
        root.Children.Add(_status);
        _details.Margin = new Thickness(0, 4, 0, 0);
        _details.Foreground = (Brush)Application.Current.FindResource("MutedBrush");
        root.Children.Add(_details);

        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 18, 0, 0)
        };
        _start.Padding = new Thickness(18, 7, 18, 7);
        _start.MinWidth = 130;
        _start.Style = (Style)Application.Current.FindResource("PrimaryButton");
        _start.Click += Start_Click;
        buttons.Children.Add(_start);
        root.Children.Add(buttons);
        Content = root;

        Localizer.Instance.LanguageChanged += LanguageChanged;
        ApplyLanguage();
        Closed += (_, _) => Localizer.Instance.LanguageChanged -= LanguageChanged;
        if (!account.IsConnected)
            SetStatus(() => Localizer.Instance["RefineryConnectHint"], "error");
    }

    /// <summary>The account this form belongs to.</summary>
    public AccountSession Account => _account;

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
        _plantCheck.IsEnabled = !enabled;
        _harvestCheck.IsEnabled = !enabled;
        _levelCheck.IsEnabled = !enabled;
        UpdateStartButton();
        SetStatus(() => message, status is "error" or "no_refinery" ? "error" : "info");
        UpdateDetails();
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
        Title = Text("RefineryTitle");
        _heading.Text = Title;
        _description.Text = Text("RefineryDescription");
        _plantCheck.Content = Text("RefineryPlant");
        _harvestCheck.Content = Text("RefineryHarvest");
        _levelCheck.Content = Text("RefineryLevelUp");
        UpdateStartButton();
        UpdateDetails();
        if (_statusText is not null)
            SetStatus(_statusText, _statusLevel);
    }

    private void UpdateDetails()
    {
        _details.Visibility = _landsTotal > 0 ? Visibility.Visible : Visibility.Collapsed;
        if (_landsTotal == 0)
            return;
        var nextReady = _nextReadyTime > 0
            ? Localizer.Instance.Format("RefineryNextReady",
                DateTimeOffset.FromUnixTimeSeconds(_nextReadyTime).ToLocalTime()
                    .ToString("HH:mm:ss", CultureInfo.InvariantCulture))
            : string.Empty;
        _details.Text = Localizer.Instance.Format("RefineryDetails",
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
        _start.Content = Text(_running ? "RefineryStop" : "RefineryStart");
        _start.IsEnabled = _running ||
            _plantCheck.IsChecked == true ||
            _harvestCheck.IsChecked == true ||
            _levelCheck.IsChecked == true;
    }

    private void SetStatus(Func<string> text, string level)
    {
        _statusText = text;
        _statusLevel = level;
        _status.Text = text();
        _status.Foreground = level switch
        {
            "success" => (Brush)Application.Current.FindResource("AccentLightTextBrush"),
            "error" => (Brush)Application.Current.FindResource("DangerTextBrush"),
            _ => (Brush)Application.Current.FindResource("MutedStrongBrush")
        };
    }

    private void Start_Click(object sender, RoutedEventArgs e)
    {
        if (_running)
        {
            StopRequested?.Invoke(_account);
            return;
        }

        var mode =
            $"plant={(_plantCheck.IsChecked == true ? 1 : 0)};" +
            $"harvest={(_harvestCheck.IsChecked == true ? 1 : 0)};" +
            $"levelup={(_levelCheck.IsChecked == true ? 1 : 0)}";
        StartRequested?.Invoke(_account, mode);
    }

    private static string Text(string key) => Localizer.Instance[key];
}
