using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace FesticalDoomsday.Client.Updates;

/// <summary>
/// Writes the Direct Login (GPC) settings read from the game client next to
/// the opcode table (<c>gpc-login.json</c> in the same folder), with the same
/// header-version line. The runtime loader only trusts the file when its
/// client version is not older than the compiled defaults, and fills every
/// value the file lacks with the compiled copy.
/// </summary>
public sealed class GpcLoginJsonWriter
{
    public const string FileName = "gpc-login.json";
    private const int CurrentSchemaVersion = 1;

    public static string DataPathFor(string opcodeDataPath) => Path.Combine(
        Path.GetDirectoryName(Path.GetFullPath(opcodeDataPath)) ?? string.Empty,
        FileName);

    /// <summary>The values that can be written; null when there is nothing
    /// to store (every member of <paramref name="snapshot"/> is null).</summary>
    public static GpcLoginSnapshot? Writable(GpcLoginSnapshot snapshot) =>
        snapshot.SdkVersion is null &&
        snapshot.UnityVersion is null &&
        snapshot.Family is null &&
        snapshot.WebDomain is null &&
        (snapshot.ApiPrefixes is null || snapshot.ApiPrefixes.Count == 0) &&
        snapshot.WindowsApiSecretKey is null &&
        snapshot.Evolution is null &&
        snapshot.ApiVersion is null &&
        snapshot.EntryVersion is null &&
        snapshot.Scenario is null
            ? null
            : snapshot;

    public async Task<OperationResult<ProtocolLayoutWriteResult>> WriteAsync(
        string destinationPath,
        string clientVersion,
        GpcLoginSnapshot snapshot,
        CancellationToken cancellationToken = default)
    {
        var writable = Writable(snapshot);
        if (writable is null)
        {
            return OperationResult<ProtocolLayoutWriteResult>.Failure(
                "NothingToWrite", "No Direct Login settings were read from this game client.");
        }

        if (!ClientVersionFormat.IsValid(clientVersion))
        {
            return OperationResult<ProtocolLayoutWriteResult>.Failure(
                "InvalidClientVersion", "A client version is required to write Direct Login settings.");
        }

        string path;
        byte[] content;
        try
        {
            path = Path.GetFullPath(destinationPath);
            content = Serialize(clientVersion, writable);
        }
        catch (Exception exception) when (exception is ArgumentException or
                                          NotSupportedException or
                                          PathTooLongException)
        {
            return OperationResult<ProtocolLayoutWriteResult>.Failure(
                "BadOutputPath", "The Direct Login settings destination is not valid.");
        }

        string? temporaryPath = null;
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            var directory = Path.GetDirectoryName(path);
            if (string.IsNullOrEmpty(directory))
            {
                return OperationResult<ProtocolLayoutWriteResult>.Failure(
                    "BadOutputPath", "The Direct Login settings destination has no parent directory.");
            }

            // Replace in one step: a half-written file must never be read.
            Directory.CreateDirectory(directory);
            temporaryPath = Path.Combine(directory, $".{Path.GetFileName(path)}.{Guid.NewGuid():N}.tmp");
            await File.WriteAllBytesAsync(temporaryPath, content, cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            File.Move(temporaryPath, path, overwrite: true);
            temporaryPath = null;
            return OperationResult<ProtocolLayoutWriteResult>.Success(new ProtocolLayoutWriteResult(null));
        }
        catch (OperationCanceledException)
        {
            return OperationResult<ProtocolLayoutWriteResult>.Failure(
                "Cancelled", "Writing Direct Login settings was cancelled.");
        }
        catch (UnauthorizedAccessException)
        {
            return OperationResult<ProtocolLayoutWriteResult>.Failure(
                "PermissionDenied", "Permission was denied while writing Direct Login settings.");
        }
        catch (Exception exception) when (exception is IOException or ArgumentException or NotSupportedException)
        {
            return OperationResult<ProtocolLayoutWriteResult>.Failure(
                "WriteFailure", "Direct Login settings could not be written.");
        }
        finally
        {
            try
            {
                if (temporaryPath is not null && File.Exists(temporaryPath))
                    File.Delete(temporaryPath);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
            }
        }
    }

    internal static byte[] Serialize(string clientVersion, GpcLoginSnapshot snapshot)
    {
        var document = new GpcLoginDocument(
            CurrentSchemaVersion,
            clientVersion,
            snapshot.SdkVersion,
            snapshot.UnityVersion,
            snapshot.Family,
            snapshot.WebDomain,
            snapshot.ApiPrefixes,
            snapshot.WindowsApiSecretKey,
            snapshot.Evolution,
            snapshot.ApiVersion,
            snapshot.EntryVersion,
            snapshot.Scenario);
        var json = JsonSerializer.Serialize(document, new JsonSerializerOptions
        {
            WriteIndented = true,
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
        });
        return new UTF8Encoding(encoderShouldEmitUTF8Identifier: false).GetBytes($"// client-version: {clientVersion}\n{json}\n");
    }

    private sealed record GpcLoginDocument(
        int SchemaVersion,
        string ClientVersion,
        string? SdkVersion,
        string? UnityVersion,
        string? Family,
        string? WebDomain,
        IReadOnlyList<string>? ApiPrefixes,
        string? WindowsApiSecretKey,
        string? Evolution,
        string? ApiVersion,
        string? EntryVersion,
        string? Scenario);
}
