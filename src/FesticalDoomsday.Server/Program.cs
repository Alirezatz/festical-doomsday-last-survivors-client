using FesticalDoomsday.Server;
using FesticalDoomsday.Server.Api;

try
{
    var loaded = ServerSettingsStore.LoadOrCreate();
    var settings = loaded.Settings;

    await using var server = await ApiServer.StartAsync(settings);
    Console.WriteLine($"{ApiServer.ServiceName} {ApiServer.Version}");
    Console.WriteLine($"Listening on http://{settings.Host}:{settings.Port}");
    Console.WriteLine(loaded.Created
        ? $"Created default configuration at {loaded.Path}"
        : $"Configuration loaded from {loaded.Path}");
    if (!settings.ApiKeyRequired)
        Console.WriteLine("API key disabled (loopback binding only).");
    Console.WriteLine("Press Ctrl+C to stop.");

    await server.WaitForShutdownAsync();
    return 0;
}
catch (ServerConfigurationException exception)
{
    Console.Error.WriteLine($"Configuration error: {exception.Message}");
    return 1;
}
catch (Exception exception)
{
    Console.Error.WriteLine($"Server failed to start: {exception.Message}");
    return 1;
}
