using Avalonia.Controls;
using Avalonia.Platform;
using FesticalDoomsday.Client.Services;

namespace FesticalDoomsday.Client.Views;

public partial class GpcDirectLoginWindow : Window
{
    private readonly GpcDirectLoginService _loginService = new();
    private readonly string _existingCapturePath;
    private readonly string _udid;
    private readonly string _uiid;
    private readonly string _gameId;
    private bool _exchanging;
    public GpcDirectLoginWindow() : this(string.Empty)
    {
    }

    public GpcDirectLoginWindow(string existingCapturePath = "",
        string udid = GpcDirectLoginService.DefaultUdid,
        string uiid = GpcDirectLoginService.DefaultUiid,
        string gameId = GpcDirectLoginService.GameId)
    {
        InitializeComponent();
        _existingCapturePath = existingCapturePath;
        _udid = udid;
        _uiid = uiid;
        _gameId = gameId;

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
    }

    private void TryCaptureNavigationUrl(string? url)
    {
        if (TryExtractJwt(url ?? string.Empty, out var jwt))
            _ = ExchangeCapturedJwtAsync(jwt);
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
                _udid, _uiid, _gameId);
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
}
