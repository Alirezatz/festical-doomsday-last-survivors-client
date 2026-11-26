using Avalonia.Controls;
using Avalonia.Platform;
using Avalonia.Threading;
using System.Text.Json;
using FesticalDoomsday.Client.Backend;
using FesticalDoomsday.Client.Services;

namespace FesticalDoomsday.Client.Views;

public partial class GpcDirectLoginWindow : Window
{
    private readonly GpcDirectLoginService _loginService = new();
    private readonly string _existingCapturePath;
    private readonly string _udid;
    private readonly string _uiid;
    private readonly string _gameId;
    private string _capturedEmail = string.Empty;
    private bool _exchanging;
    private int _prefillAttempt;
    public GpcDirectLoginWindow() : this(string.Empty)
    {
    }

    public GpcDirectLoginWindow(string existingCapturePath = "",
        string? udid = null,
        string? uiid = null,
        string gameId = Protocol.DefaultGameId,
        string email = "")
    {
        InitializeComponent();
        _existingCapturePath = existingCapturePath;
        _udid = string.IsNullOrWhiteSpace(udid) ? GpcDirectLoginService.GenerateUdid() : udid;
        _uiid = string.IsNullOrWhiteSpace(uiid) ? GpcDirectLoginService.GenerateUiid() : uiid;
        _gameId = gameId;
        _capturedEmail = email;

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
            apple.NonPersistentDataStore = true;
            apple.DataStoreIdentifier = Guid.NewGuid().ToString("N");
        }
    }

    private void NavigateToIgg()
    {
        try
        {
            var entryUri = new Uri(BuildEntryUrl());
            LoginWebView.Source = entryUri;
            LoginWebView.Navigate(entryUri);
        }
        catch (Exception ex)
        {
            StatusText.Text = "Embedded browser could not navigate: " + ex.Message;
        }
    }

    private void OnNavigationStarted(object? sender, WebViewNavigationEventArgs e)
    {
        TryCaptureNavigationUrl(e.Request?.ToString());
    }

    private void OnNavigationCompleted(object? sender, WebViewNavigationCompletedEventArgs e)
    {
        TryCaptureNavigationUrl(e.Request?.ToString());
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
        if (TryExtractJwt(url ?? string.Empty, out var jwt))
        {
            if (TryExtractEmail(jwt, out var email))
                _capturedEmail = email;
            _ = ExchangeCapturedJwtAsync(jwt);
        }
    }

    private async Task ExchangeCapturedJwtAsync(string jwt)
    {
        if (_exchanging)
            return;
        _exchanging = true;
        StatusText.Text = "IGG login captured. Exchanging GPC access token...";
        try
        {
            Result = await _loginService.ExchangeAndSaveAsync(jwt, _existingCapturePath,
                _udid, _uiid, _gameId, cancellationToken: default,
                email: _capturedEmail);
            Close();
        }
        catch (Exception ex)
        {
            StatusText.Text = ex.Message;
            _exchanging = false;
        }
    }

    private string BuildEntryUrl()
    {
        var query = string.Join("&", new[]
        {
            "scenario=sign_in",
            "for_audting=0",
            "gpc_game_id=" + Uri.EscapeDataString(_gameId),
            "gpc_nonce=1790001296",
            "gpc_udid=" + Uri.EscapeDataString(_udid),
            "gpc_uiid=" + Uri.EscapeDataString(_uiid),
            "gpc_sign=6fc8e9374d91f163b89b705ed8c19013",
            "gpc_ver=3.0"
        });
        return "https://accounts.igg.com/embed/entry?" + query;
    }

    private static bool TryExtractJwt(string url, out string jwt)
    {
        jwt = string.Empty;
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri))
            return false;

        var query = uri.Query.TrimStart('?');
        foreach (var part in query.Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var pair = part.Split('=', 2);
            if (pair.Length == 2 && pair[0] == "token")
            {
                jwt = Uri.UnescapeDataString(pair[1]);
                return !string.IsNullOrEmpty(jwt);
            }
        }

        return false;
    }

    private static bool TryExtractEmail(string jwt, out string email)
    {
        email = string.Empty;
        var parts = jwt.Split('.');
        if (parts.Length < 2)
            return false;

        try
        {
            var payload = parts[1].Replace('-', '+').Replace('_', '/');
            payload = payload.PadRight(payload.Length + (4 - payload.Length % 4) % 4, '=');
            using var document = JsonDocument.Parse(Convert.FromBase64String(payload));
            FindEmail(document.RootElement, out email);
            return !string.IsNullOrWhiteSpace(email);
        }
        catch
        {
            return false;
        }
    }

    private static void FindEmail(JsonElement element, out string email)
    {
        email = string.Empty;
        if (element.ValueKind == JsonValueKind.Object)
        {
            foreach (var property in element.EnumerateObject())
            {
                if (property.Value.ValueKind == JsonValueKind.String &&
                    (property.Name.Contains("email", StringComparison.OrdinalIgnoreCase) ||
                     property.Name.Contains("mail", StringComparison.OrdinalIgnoreCase)))
                {
                    var candidate = property.Value.GetString()?.Trim() ?? string.Empty;
                    if (candidate.Contains('@'))
                    {
                        email = candidate;
                        return;
                    }
                }

                FindEmail(property.Value, out email);
                if (!string.IsNullOrEmpty(email))
                    return;
            }
        }
        else if (element.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in element.EnumerateArray())
            {
                FindEmail(item, out email);
                if (!string.IsNullOrEmpty(email))
                    return;
            }
        }
    }
}
