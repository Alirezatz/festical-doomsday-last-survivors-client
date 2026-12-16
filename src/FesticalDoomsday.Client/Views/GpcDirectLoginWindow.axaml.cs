using Avalonia.Controls;
using Avalonia.Platform;
using System.Net;
using System.Text.Json;
using FesticalDoomsday.Client.Backend;
using FesticalDoomsday.Client.Services;

namespace FesticalDoomsday.Client.Views;

public partial class GpcDirectLoginWindow : Window
{
    private readonly DirectLogin _loginService = new();
    private readonly DirectLoginContext _context;
    private readonly Action<string, string>? _report;
    private string _capturedEmail = string.Empty;
    private bool _exchanging;
    public GpcDirectLoginWindow() : this(DirectLogin.CreateContext())
    {
    }

    public GpcDirectLoginWindow(DirectLoginContext context,
        Action<string, string>? report = null)
    {
        InitializeComponent();
        _context = context;
        _capturedEmail = context.Email;
        _report = report;

        Program.WriteDiagnostic("DirectLogin", "Creating login window.");
        if (OperatingSystem.IsWindows() && !Program.IsWebView2RuntimeInstalled())
            Program.WriteDiagnostic("DirectLogin", "WebView2 runtime missing; native adapter cannot be created.");

        LoginWebView.EnvironmentRequested += OnEnvironmentRequested;
        LoginWebView.AdapterCreated += (_, _) =>
        {
            Program.WriteDiagnostic("DirectLogin", "Native WebView adapter created.");
            _ = RestoreCookieJarAsync();
        };
        LoginWebView.NavigationStarted += OnNavigationStarted;
        LoginWebView.NavigationCompleted += OnNavigationCompleted;
        Opened += (_, _) =>
        {
            if (OperatingSystem.IsWindows() && !Program.IsWebView2RuntimeInstalled())
            {
                Report("Microsoft Edge WebView2 Runtime is not installed.", "error");
                return;
            }
            NavigateToIgg();
        };
    }

    public DirectLoginResult? Result { get; private set; }

    private async Task RestoreCookieJarAsync()
    {
        if (string.IsNullOrWhiteSpace(_context.ExistingCapturePath))
            return;

        var cookieManager = LoginWebView.TryGetCookieManager();
        if (cookieManager is null)
            return;

        foreach (var cookie in DirectLogin.ReadCookieJar(_context.ExistingCapturePath))
            cookieManager.AddOrUpdateCookie(cookie);
        await Task.CompletedTask;
    }

    private async Task<IReadOnlyList<Cookie>> CaptureCookieJarAsync()
    {
        var cookieManager = LoginWebView.TryGetCookieManager();
        if (cookieManager is null)
            return Array.Empty<Cookie>();
        return await cookieManager.GetCookiesAsync();
    }

    private void OnEnvironmentRequested(object? sender, WebViewEnvironmentRequestedEventArgs e)
    {
        if (e is AppleWKWebViewEnvironmentRequestedEventArgs apple)
        {
            apple.EnableDevTools = true;
            apple.UpgradeKnownHostsToHTTPS = false;
            apple.LimitsNavigationsToAppBoundDomains = false;
            if (_context.AccountId > 0)
            {
                apple.NonPersistentDataStore = false;
            }
            else
            {
                apple.NonPersistentDataStore = true;
            }
        }
    }

    private void NavigateToIgg()
    {
        try
        {
            LoginWebView.UserAgent = GpcLogin.BuildEntryUserAgent(_context.GameId);
            var entryUrl = DirectLogin.BuildEntryUrl(_context.Udid, _context.Uiid, _context.GameId);
            var entryUri = new Uri(entryUrl);
            LoginWebView.Source = entryUri;
            LoginWebView.Navigate(entryUri);
        }
        catch (Exception ex)
        {
            Program.WriteDiagnostic("DirectLogin", "Navigation failed: " + ex);
            Report("Direct login navigation failed: " + ex.Message, "error");
        }
    }

    private void OnNavigationStarted(object? sender, WebViewNavigationEventArgs e)
    {
        var url = e.Request?.ToString() ?? string.Empty;
        Program.WriteDiagnostic("DirectLogin", "NavigationStarted: " + url);
        TryCaptureNavigationUrl(url);
    }

    private void OnNavigationCompleted(object? sender, WebViewNavigationCompletedEventArgs e)
    {
        var url = e.Request?.ToString() ?? string.Empty;
        Program.WriteDiagnostic("DirectLogin", "NavigationCompleted: " + url);
        TryCaptureNavigationUrl(url);
        PrefillScript();
    }

    private void PrefillScript()
    {
        if (string.IsNullOrWhiteSpace(_capturedEmail) && _context.AccountId <= 0)
            return;

        var email = JsonSerializer.Serialize(_capturedEmail);
        var accountSelector = JsonSerializer.Serialize($"[data-user-id='{_context.AccountId}']");

        var script = $$"""
            (() => {
                document.getElementById('festical-login-prefill-overlay')?.remove();

                const email = {{email}};
                const accountSelector = {{accountSelector}};
                let accountSelected = false;
                let hideTimer = null;

                const overlay = document.createElement('div');
                overlay.id = 'festical-login-prefill-overlay';
                overlay.style.position = 'fixed';
                overlay.style.inset = '0';
                overlay.style.zIndex = '2147483647';
                overlay.style.background = 'rgba(0,0,0,.5)';
                document.body.appendChild(overlay);

                const resetHideTimer = () => {
                    if (hideTimer) clearTimeout(hideTimer);
                    hideTimer = setTimeout(() => {
                        observer.disconnect();
                        overlay.remove();
                    }, 1000);
                };

                const applyPrefill = () => {
                    resetHideTimer();

                    const field = document.querySelector('#email_login');
                    if (field && field.value !== email) {
                        const valueSetter = Object.getOwnPropertyDescriptor(HTMLInputElement.prototype, 'value')?.set;
                        if (valueSetter) valueSetter.call(field, email);
                        else field.value = email;
                        field.dispatchEvent(new Event('input', { bubbles: true, composed: true }));
                        field.dispatchEvent(new Event('change', { bubbles: true, composed: true }));
                    }

                    if (!accountSelected && accountSelector) {
                        const item = document.querySelector(accountSelector);
                        if (item) {
                            item.click();
                            accountSelected = true;
                        }
                    }
                };

                const observer = new MutationObserver(applyPrefill);
                observer.observe(document.documentElement, { childList: true, subtree: true });
                applyPrefill();
            })();
            """;
        LoginWebView.InvokeScript(script);
    }

    private void TryCaptureNavigationUrl(string? url)
    {
        if (DirectLogin.TryExtractJwt(url ?? string.Empty, out var jwt))
        {
            if (DirectLogin.TryExtractEmail(jwt, out var email))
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
            var cookieJar = await CaptureCookieJarAsync();
            Result = await _loginService.ExchangeAndSaveAsync(jwt, _context.ExistingCapturePath,
                _context.Udid, _context.Uiid, _context.GameId, cancellationToken: default,
                email: _capturedEmail, cookieJar: cookieJar);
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
