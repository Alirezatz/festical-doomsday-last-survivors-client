using System.Text.Json;
using FesticalDoomsday.Server.Events;

namespace FesticalDoomsday.Server.Backend;

public sealed class BackendUnavailableException : InvalidOperationException
{
    public BackendUnavailableException() : base("The shared backend is not running.") { }
}

public sealed record AccountConnectionState(bool Connected, bool Connecting);

public sealed record BackendStatus(
    bool Running,
    DateTimeOffset StartedAtUtc,
    long EventCount,
    DateTimeOffset? LastEventAtUtc,
    IReadOnlyDictionary<string, AccountConnectionState> Accounts);

/// <summary>
/// Owns the one in-process backend session and tracks connection state from
/// its events. Every event is also published to the <see cref="EventHub"/>.
/// </summary>
public sealed class BackendHost : IDisposable
{
    private readonly IBackendSession _session;
    private readonly EventHub _events;
    private readonly object _stateLock = new();
    private readonly Dictionary<string, AccountConnectionState> _accounts = new(StringComparer.Ordinal);
    private bool _disposed;

    public BackendHost(IBackendSession session, EventHub events)
    {
        _session = session;
        _events = events;
        _session.EventReceived += OnEventReceived;
    }

    public DateTimeOffset StartedAtUtc { get; } = DateTimeOffset.UtcNow;

    public bool IsRunning => !_disposed && _session.IsRunning;

    public void Start()
    {
        if (_disposed)
            throw new ObjectDisposedException(nameof(BackendHost));
        _session.Start();
    }

    /// <summary>Queues one backend command. Returns false when the backend is not running.</summary>
    public bool TrySend(object command)
    {
        if (!IsRunning)
            return false;

        try
        {
            _session.Send(command);
            return true;
        }
        catch (InvalidOperationException)
        {
            // Covers ObjectDisposedException and the disposed queue in the bridge.
            return false;
        }
    }

    public void Send(object command)
    {
        if (!TrySend(command))
            throw new BackendUnavailableException();
    }

    public void ForgetAccount(string account)
    {
        lock (_stateLock)
            _accounts.Remove(account);
    }

    public BackendStatus GetStatus()
    {
        Dictionary<string, AccountConnectionState> accounts;
        lock (_stateLock)
            accounts = new Dictionary<string, AccountConnectionState>(_accounts, StringComparer.Ordinal);

        return new BackendStatus(
            IsRunning,
            StartedAtUtc,
            _events.EventCount,
            _events.LastEventAtUtc,
            accounts);
    }

    private void OnEventReceived(string line)
    {
        UpdateConnectionState(line);
        _events.Publish(line);
    }

    private void UpdateConnectionState(string line)
    {
        try
        {
            using var document = JsonDocument.Parse(line);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object ||
                !root.TryGetProperty("type", out var typeElement) ||
                typeElement.GetString() != "connection" ||
                !root.TryGetProperty("account", out var accountElement) ||
                accountElement.ValueKind != JsonValueKind.String)
            {
                return;
            }

            var account = accountElement.GetString();
            if (string.IsNullOrEmpty(account))
                return;

            var connecting = root.TryGetProperty("connecting", out var connectingElement) &&
                             connectingElement.ValueKind == JsonValueKind.True;
            var connected = root.TryGetProperty("connected", out var connectedElement) &&
                            connectedElement.ValueKind == JsonValueKind.True;

            lock (_stateLock)
                _accounts[account] = new AccountConnectionState(connected, connecting && !connected);
        }
        catch (JsonException)
        {
            // A non-JSON line is still forwarded to subscribers.
        }
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        _session.EventReceived -= OnEventReceived;
        _session.Dispose();
    }
}
