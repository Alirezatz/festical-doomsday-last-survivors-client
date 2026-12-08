using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace FesticalDoomsday.Client.Updates;

public sealed class ClientVersionDetector : IClientVersionDetector
{
    private static readonly Regex VersionToken = new(
        @"(?<![\d.])(?<version>\d+\.\d+\.\d+(?:[abfp]\d+)?)(?![\w.])",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    public async Task<OperationResult<ClientVersionInfo>> DetectAsync(
        GameClientArtifacts client,
        CancellationToken cancellationToken = default)
    {
        try
        {
            Exception? firstFailure = null;
            foreach (var sourcePath in client.VersionSourcePaths)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var name = Path.GetFileName(sourcePath);
                string? candidate;
                try
                {
                    candidate = name.Equals("version.json", StringComparison.OrdinalIgnoreCase)
                        ? await ReadJsonVersionAsync(sourcePath, cancellationToken)
                        : await ReadTextVersionAsync(sourcePath, cancellationToken);
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException
                                                  or JsonException or ArgumentException or NotSupportedException
                                                  or System.Security.SecurityException)
                {
                    // One broken source (corrupt placeholder version.json,
                    // locked app.info, ...) must not poison the fallbacks.
                    firstFailure ??= exception;
                    continue;
                }

                if (!string.IsNullOrWhiteSpace(candidate))
                {
                    if (!ClientVersionFormat.IsValid(candidate))
                    {
                        firstFailure ??= new FormatException(
                            $"Unsupported client version format in {name}: {candidate}");
                        continue;
                    }

                    var fingerprint = await FingerprintAsync(client.MetadataPath, cancellationToken);
                    return OperationResult<ClientVersionInfo>.Success(
                        new ClientVersionInfo(candidate, fingerprint, name));
                }
            }

            var fallbackFingerprint = await FingerprintAsync(client.MetadataPath, cancellationToken);
            return OperationResult<ClientVersionInfo>.Success(
                new ClientVersionInfo($"fingerprint:{fallbackFingerprint}", fallbackFingerprint, "global-metadata.dat SHA-256"));
        }
        catch (UnauthorizedAccessException)
        {
            return OperationResult<ClientVersionInfo>.Failure(
                "PermissionDenied", "Access to the game client version files was denied.");
        }
        catch (IOException)
        {
            return OperationResult<ClientVersionInfo>.Failure(
                "PermissionDenied", "The game client version files could not be read.");
        }
        catch (JsonException)
        {
            return OperationResult<ClientVersionInfo>.Failure(
                "VersionParseFailure", "The game client version file could not be parsed.");
        }
        catch (OperationCanceledException)
        {
            return OperationResult<ClientVersionInfo>.Failure(
                "Cancelled", "Version detection was cancelled.");
        }
    }

    private static async Task<string?> ReadJsonVersionAsync(string path, CancellationToken cancellationToken)
    {
        await using var stream = File.OpenRead(path);
        using var document = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);
        if (document.RootElement.ValueKind != JsonValueKind.Object)
            throw new JsonException("Version JSON root must be an object.");

        foreach (var propertyName in new[] { "clientVersion", "client_version", "bundleVersion", "version" })
        {
            if (document.RootElement.TryGetProperty(propertyName, out var value) &&
                value.ValueKind == JsonValueKind.String &&
                !string.IsNullOrWhiteSpace(value.GetString()))
            {
                return value.GetString()!.Trim();
            }
        }

        return null;
    }

    private static async Task<string?> ReadTextVersionAsync(string path, CancellationToken cancellationToken)
    {
        var bytes = await File.ReadAllBytesAsync(path, cancellationToken);
        var text = Encoding.ASCII.GetString(bytes);
        var versions = VersionToken.Matches(text)
            .Select(match => match.Groups["version"].Value)
            .Where(version => !IsUnityVersion(version))
            .Distinct(StringComparer.Ordinal)
            .ToArray();

        return versions.Length == 1 ? versions[0] : null;
    }

    private static bool IsUnityVersion(string version)
    {
        var firstDot = version.IndexOf('.');
        return firstDot > 0 &&
               int.TryParse(version.AsSpan(0, firstDot), out var major) &&
               major >= 2000;
    }

    private static async Task<string> FingerprintAsync(string metadataPath, CancellationToken cancellationToken)
    {
        await using var stream = File.OpenRead(metadataPath);
        var hash = await SHA256.HashDataAsync(stream, cancellationToken);
        return Convert.ToHexString(hash).ToLowerInvariant();
    }
}
