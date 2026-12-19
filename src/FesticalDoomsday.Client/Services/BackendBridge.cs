using System.Text.Json;
using FesticalDoomsday.Client.Backend;

namespace FesticalDoomsday.Client.Services;

/// <summary>
/// The one shared backend that serves every account. Commands and events are
/// routed by an "account" id, so the window never starts a separate worker
/// process per account.
/// </summary>
public sealed class BackendBridge : IDisposable
{
    private readonly BackendService _service = new();
    /// <summary>One of this and <see cref="_onLine"/> is set, by the constructor that chose it.</summary>
    private readonly Action<JsonElement>? _onEvent;
    private readonly Action<string>? _onLine;
    private volatile bool _disposed;

    public BackendBridge(Action<JsonElement> onEvent)
    {
        _onEvent = onEvent;
        _service.Output += HandleOutput;
    }

    private BackendBridge(Action<string> onLine, bool rawLine)
    {
        _onLine = onLine;
        _service.Output += HandleLine;
    }

    /// <summary>
    /// A bridge for a subscriber that takes each event as its raw JSON line
    /// and parses it where it uses it (the interface thread). The backend
    /// threads then only serialize an event: they no longer parse and clone
    /// their own output too, inside the one lock every account of the fleet
    /// shares.
    /// </summary>
    public static BackendBridge CreateForLines(Action<string> onLine) => new(onLine, rawLine: true);

    public bool IsRunning => !_disposed && _service.IsRunning;

    public void Start() => _service.Start();

    public void Send(object command)
    {
        if (_disposed)
            throw new InvalidOperationException("The shared backend is not running.");
        _service.Send(JsonSerializer.Serialize(command));
    }

    private void HandleLine(string line)
    {
        if (!_disposed)
            _onLine?.Invoke(line);
    }

    private void HandleOutput(string line)
    {
        if (_disposed)
            return;
        try
        {
            using var document = JsonDocument.Parse(line);
            if (!_disposed)
                _onEvent?.Invoke(document.RootElement.Clone());
        }
        catch (JsonException)
        {
            if (_disposed)
                return;
            using var document = JsonDocument.Parse(JsonSerializer.Serialize(new
            {
                type = "log",
                message = line
            }));
            _onEvent?.Invoke(document.RootElement.Clone());
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, true))
            return;
        _service.Output -= HandleOutput;
        _service.Output -= HandleLine;
        _service.Dispose();
    }
}
