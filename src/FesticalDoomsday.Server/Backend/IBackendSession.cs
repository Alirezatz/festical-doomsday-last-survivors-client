using FesticalDoomsday.Client.Services;

namespace FesticalDoomsday.Server.Backend;

/// <summary>
/// The backend boundary the API server uses. Production wraps the shared
/// <see cref="BackendBridge"/>; tests can supply a fake session.
/// </summary>
public interface IBackendSession : IDisposable
{
    bool IsRunning { get; }
    void Start();
    void Send(object command);
    event Action<string>? EventReceived;
}

/// <summary>Adapts the shared Core <see cref="BackendBridge"/> to the server boundary.</summary>
public sealed class BackendBridgeSession : IBackendSession
{
    private readonly BackendBridge _bridge;

    public BackendBridgeSession()
    {
        _bridge = BackendBridge.CreateForLines(line => EventReceived?.Invoke(line));
    }

    public event Action<string>? EventReceived;

    public bool IsRunning => _bridge.IsRunning;

    public void Start() => _bridge.Start();

    public void Send(object command) => _bridge.Send(command);

    public void Dispose() => _bridge.Dispose();
}
