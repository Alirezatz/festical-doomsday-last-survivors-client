using Avalonia.Controls;
using Avalonia.Platform;
using Avalonia.Threading;
using System.Text.Json;
using FesticalDoomsday.Client.Services;

namespace FesticalDoomsday.Client.Views;

public partial class GpcDirectLoginWindow : Window
{
    private readonly GpcDirectLoginService _loginService = new();
    private readonly GpcDirectLoginContext _context;
    private readonly Action<string, string>? _report;
    private string _capturedEmail = string.Empty;
    private bool _exchanging;
    private int _prefillAttempt;
    public GpcDirectLoginWindow() : this(GpcDirectLoginService.CreateContext())
    {
    }

    public GpcDirectLoginWindow(GpcDirectLoginContext context,
        Action<string, string>? report = null)
    {
        InitializeComponent();
        _context = context;
        _capturedEmail = context.Email;
        _report = report;

        LoginWebView.EnvironmentRequested += OnEnvironmentRequested;
        LoginWebView.NavigationStarted += OnNavigationStarted;
        LoginWebView.NavigationCompleted += OnNavigationCompleted;
        Opened += (_, _) => NavigateToIgg();
    }

    public GpcLoginResult? Result { get; private set; }

    private void OnEnvironmentRequested(object? sender, WebViewEnvironmentRequestedEventArgs e)
    {
        if (e is AppleWKWebViewEnvironmentRequestedEventArgs apple)
        {
            apple.EnableDevTools = true;
            apple.UpgradeKnownHostsToHTTPS = false;
            apple.LimitsNavigationsToAppBoundDomains = false;
            apple.NonPersistentDataStore = false;
        }
    }

    private void NavigateToIgg()
    {
        try
        {
            var entryUrl = GpcDirectLoginService.BuildEntryUrl(_context.Udid, _context.Uiid, _context.GameId);
            var entryUri = new Uri(entryUrl);
            LoginWebView.Source = entryUri;
            LoginWebView.Navigate(entryUri);
        }
        catch (Exception ex)
        {
            Report("Direct login navigation failed: " + ex.Message, "error");
        }
    }

    private void OnNavigationStarted(object? sender, WebViewNavigationEventArgs e)
    {
        var url = e.Request?.ToString() ?? string.Empty;
        TryCaptureNavigationUrl(url);
    }

    private void OnNavigationCompleted(object? sender, WebViewNavigationCompletedEventArgs e)
    {
        var url = e.Request?.ToString() ?? string.Empty;
        TryCaptureNavigationUrl(url);
        ScheduleEmailPrefill();
    }

    private void ScheduleEmailPrefill()
    {
        if (string.IsNullOrWhiteSpace(_capturedEmail))
            return;

        _prefillAttempt = 0;
        PrefillEmailAfterDelay(400);
    }

    private void PrefillEmailAfterDelay(int delayMs)
    {
        DispatcherTimer.RunOnce(() =>
        {
            if (!IsLoaded || _exchanging)
                return;

            _prefillAttempt++;
            PrefillEmail();

            if (_prefillAttempt < 8)
                PrefillEmailAfterDelay(delayMs * 2);
        }, TimeSpan.FromMilliseconds(delayMs));
    }

    private void PrefillEmail()
    {
        if (string.IsNullOrWhiteSpace(_capturedEmail))
            return;

        var encodedEmail = JsonSerializer.Serialize(_capturedEmail);
        var script = "(() => {" +
                     "const email = " + encodedEmail + ";" +
                     "const inputs = Array.from(document.querySelectorAll('input:not([type=hidden]):not([type=password]):not([type=checkbox]):not([type=radio])'));" +
                     "const field = inputs.find(input => input.type === 'email' || /email|mail|username|account|user/i.test(input.name || '') || /email|mail|username|account|user/i.test(input.id || '') || /email|mail|username|account|user/i.test(input.placeholder || '')) || inputs.find(input => input.type === 'text');" +
                     "if (field) {" +
                     "const valueSetter = Object.getOwnPropertyDescriptor(HTMLInputElement.prototype, 'value')?.set;" +
                     "if (valueSetter) valueSetter.call(field, email); else field.value = email;" +
                     "field.dispatchEvent(new Event('input', { bubbles: true, composed: true }));" +
                     "field.dispatchEvent(new Event('change', { bubbles: true, composed: true }));" +
                     "field.dispatchEvent(new KeyboardEvent('keyup', { bubbles: true, composed: true }));" +
                     "}" +
                     "})();";
        LoginWebView.InvokeScript(script);
    }

    private void TryCaptureNavigationUrl(string? url)
    {
        if (GpcDirectLoginService.TryExtractJwt(url ?? string.Empty, out var jwt))
        {
            if (GpcDirectLoginService.TryExtractEmail(jwt, out var email))
                _capturedEmail = email;
            _ = ExchangeCapturedJwtAsync(jwt);
        }
    }

    private async Task ExchangeCapturedJwtAsync(string jwt)
    {
        if (_exchanging)
            return;
        _exchanging = true;
        Report("IGG login captured. Exchanging GPC access token...", "info");
        try
        {
            Result = await _loginService.ExchangeAndSaveAsync(jwt, _context.ExistingCapturePath,
                _context.Udid, _context.Uiid, _context.GameId, cancellationToken: default,
                email: _capturedEmail);
            Close();
        }
        catch (Exception ex)
        {
            Report(ex.Message, "error");
            _exchanging = false;
        }
    }

    private void Report(string message, string level)
    {
        if (_report is not null)
            _report(message, level);
    }

}
