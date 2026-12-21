using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace FesticalDoomsday.Server;

/// <summary>Raised when setting.json is missing required data, invalid, or unsafe.</summary>
public sealed class ServerConfigurationException : Exception
{
    public ServerConfigurationException(string message) : base(message) { }
    public ServerConfigurationException(string message, Exception inner) : base(message, inner) { }
}

/// <summary>The external server configuration read from setting.json.</summary>
public sealed class ServerSettings
{
    public const string DefaultHost = "127.0.0.1";
    public const int DefaultPort = 5000;

    public string Host { get; init; } = DefaultHost;
    public int Port { get; init; } = DefaultPort;
    public string ApiKey { get; init; } = string.Empty;

    [JsonIgnore]
    public bool ApiKeyRequired => !string.IsNullOrEmpty(ApiKey);

    public static ServerSettings Default => new();

    /// <summary>Never includes the API key value, so settings are safe to log.</summary>
    public override string ToString() =>
        $"Host={Host}, Port={Port}, ApiKey={(ApiKeyRequired ? "<set>" : "<none>")}";
}

public sealed record LoadedServerSettings(ServerSettings Settings, string Path, bool Created);

/// <summary>
/// Reads, validates and creates the external setting.json next to the executable.
/// An existing file is never overwritten, including when it is invalid.
/// </summary>
public static class ServerSettingsStore
{
    private static readonly JsonSerializerOptions WriteOptions = new()
    {
        WriteIndented = true
    };

    private static readonly Regex Ipv4Pattern = new(
        @"^(?:25[0-5]|2[0-4][0-9]|1[0-9]{2}|[1-9]?[0-9])(?:\.(?:25[0-5]|2[0-4][0-9]|1[0-9]{2}|[1-9]?[0-9])){3}$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex HostnameLabelPattern = new(
        @"^[A-Za-z0-9](?:[A-Za-z0-9-]{0,61}[A-Za-z0-9])?$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    /// <summary>setting.json sits next to the executable, never in the current directory.</summary>
    public static string DefaultPath => Path.Combine(AppContext.BaseDirectory, "setting.json");

    /// <summary>
    /// Loads setting.json. If it does not exist, a default file with loopback
    /// host, port 5000 and an empty API key is created. Existing files are only
    /// read, never rewritten.
    /// </summary>
    public static LoadedServerSettings LoadOrCreate(string? settingsPath = null)
    {
        var path = settingsPath ?? DefaultPath;
        var created = false;
        if (!File.Exists(path))
        {
            CreateDefaultFile(path);
            created = true;
        }

        ServerSettings settings;
        try
        {
            var text = File.ReadAllText(path, Encoding.UTF8);
            settings = Parse(text);
        }
        catch (ServerConfigurationException)
        {
            throw;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException)
        {
            throw new ServerConfigurationException(
                $"Could not read configuration file '{path}': {exception.Message}", exception);
        }

        ValidateForBind(settings);
        return new LoadedServerSettings(settings, path, created);
    }

    private static void CreateDefaultFile(string path)
    {
        var directory = Path.GetDirectoryName(Path.GetFullPath(path));
        if (!string.IsNullOrEmpty(directory))
            Directory.CreateDirectory(directory);

        var json = JsonSerializer.Serialize(ServerSettings.Default, WriteOptions) + Environment.NewLine;
        try
        {
            // CreateNew guarantees an existing user configuration is never overwritten.
            using var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            using var writer = new StreamWriter(stream, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            writer.Write(json);
            writer.Flush();
            stream.Flush(flushToDisk: true);
        }
        catch (IOException) when (File.Exists(path))
        {
            // Another process created it at the same moment; use that file.
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            throw new ServerConfigurationException(
                $"Could not create default configuration file '{path}': {exception.Message}", exception);
        }
    }

    public static ServerSettings Parse(string json)
    {
        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(json);
        }
        catch (JsonException exception)
        {
            throw new ServerConfigurationException(
                $"setting.json is not valid JSON: {exception.Message}", exception);
        }

        using (document)
        {
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
                throw new ServerConfigurationException("setting.json must contain a JSON object.");

            string host = ServerSettings.DefaultHost;
            if (!root.TryGetProperty("Host", out var hostElement) ||
                hostElement.ValueKind != JsonValueKind.String)
            {
                throw new ServerConfigurationException(
                    "setting.json must define \"Host\" as a string (IP address or hostname).");
            }

            host = (hostElement.GetString() ?? string.Empty).Trim();

            if (!root.TryGetProperty("Port", out var portElement) ||
                portElement.ValueKind != JsonValueKind.Number ||
                !portElement.TryGetInt32(out var port))
            {
                throw new ServerConfigurationException(
                    "setting.json must define \"Port\" as an integer between 1 and 65535.");
            }

            var apiKey = string.Empty;
            if (root.TryGetProperty("ApiKey", out var apiKeyElement) &&
                apiKeyElement.ValueKind != JsonValueKind.Null)
            {
                if (apiKeyElement.ValueKind != JsonValueKind.String)
                    throw new ServerConfigurationException("setting.json \"ApiKey\" must be a string.");
                var raw = apiKeyElement.GetString() ?? string.Empty;
                apiKey = string.IsNullOrWhiteSpace(raw) ? string.Empty : raw;
            }

            var settings = new ServerSettings { Host = host, Port = port, ApiKey = apiKey };
            ValidateBasic(settings);
            return settings;
        }
    }

    /// <summary>Validates host, port and the authentication requirement before any socket is opened.</summary>
    public static void ValidateForBind(ServerSettings settings)
    {
        ValidateBasic(settings);
        var loopback = IsLoopbackHost(settings.Host);
        if (!loopback && !settings.ApiKeyRequired)
        {
            throw new ServerConfigurationException(
                $"Host '{settings.Host}' is not a loopback address, so \"ApiKey\" in setting.json must be set to a non-empty secret. " +
                $"Use 127.0.0.1 (or ::1 / localhost) for a local-only server.");
        }

        // Resolve now so an unknown hostname is reported as a configuration error
        // before the server attempts to bind.
        ResolveBindAddress(settings);
    }

    private static void ValidateBasic(ServerSettings settings)
    {
        if (string.IsNullOrWhiteSpace(settings.Host))
            throw new ServerConfigurationException("Host in setting.json must not be empty.");
        if (!IsValidHost(settings.Host))
        {
            throw new ServerConfigurationException(
                $"Host '{settings.Host}' in setting.json is not a valid IP address or hostname.");
        }

        if (settings.Port is < 1 or > 65535)
        {
            throw new ServerConfigurationException(
                $"Port {settings.Port} in setting.json is invalid. Use a TCP port between 1 and 65535.");
        }
    }

    public static bool IsValidHost(string host)
    {
        if (string.IsNullOrWhiteSpace(host))
            return false;

        host = host.Trim();
        if (IPAddress.TryParse(host, out var address))
        {
            if (address.AddressFamily == AddressFamily.InterNetwork)
                return Ipv4Pattern.IsMatch(host);
            return address.AddressFamily == AddressFamily.InterNetworkV6 && host.Contains(':');
        }

        var hostname = host.EndsWith('.') ? host[..^1] : host;
        if (hostname.Length is 0 or > 253)
            return false;
        var labels = hostname.Split('.');
        if (labels.Any(label => !HostnameLabelPattern.IsMatch(label)))
            return false;
        if (hostname.Equals("localhost", StringComparison.OrdinalIgnoreCase))
            return true;

        var finalLabel = labels[^1];
        return labels.Length >= 2 &&
               finalLabel.Length >= 2 &&
               Regex.IsMatch(finalLabel, @"^(?:[A-Za-z]{2,63}|xn--[A-Za-z0-9-]+)$");
    }

    /// <summary>True for localhost, any loopback IP, or a hostname that resolves only to loopback.</summary>
    public static bool IsLoopbackHost(string host)
    {
        host = host.Trim();
        var trimmed = host.EndsWith('.') ? host[..^1] : host;
        if (trimmed.Equals("localhost", StringComparison.OrdinalIgnoreCase))
            return true;
        if (IPAddress.TryParse(trimmed, out var address))
            return IPAddress.IsLoopback(address);

        try
        {
            var addresses = Dns.GetHostAddresses(trimmed);
            return addresses.Length > 0 && addresses.All(IPAddress.IsLoopback);
        }
        catch (Exception exception) when (exception is SocketException or ArgumentException)
        {
            throw new ServerConfigurationException(
                $"Host '{host}' in setting.json could not be resolved: {exception.Message}", exception);
        }
    }

    /// <summary>The IP address Kestrel binds to. Hostnames bind to their first resolved address.</summary>
    public static IPAddress ResolveBindAddress(ServerSettings settings)
    {
        var host = settings.Host.Trim();
        var trimmed = host.EndsWith('.') ? host[..^1] : host;
        if (trimmed.Equals("localhost", StringComparison.OrdinalIgnoreCase))
            return IPAddress.Loopback;
        if (IPAddress.TryParse(trimmed, out var parsed))
            return parsed;

        try
        {
            var addresses = Dns.GetHostAddresses(trimmed);
            if (addresses.Length == 0)
                throw new ServerConfigurationException(
                    $"Host '{host}' in setting.json did not resolve to any address.");
            return addresses.FirstOrDefault(address => address.AddressFamily == AddressFamily.InterNetwork)
                   ?? addresses[0];
        }
        catch (ServerConfigurationException)
        {
            throw;
        }
        catch (Exception exception) when (exception is SocketException or ArgumentException)
        {
            throw new ServerConfigurationException(
                $"Host '{host}' in setting.json could not be resolved: {exception.Message}", exception);
        }
    }
}
