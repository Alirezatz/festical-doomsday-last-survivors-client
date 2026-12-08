using System.Globalization;
using System.Security;
using System.Text;
using System.Text.Json;

namespace FesticalDoomsday.Client.Updates;

/// <summary>
/// Writes the extracted protocol layout next to the opcode table
/// (<c>protocol-layout.json</c> in the same folder), with the same
/// header-version line, atomic replace and pruned backups as the opcode
/// writer. The runtime loader only trusts the file when its version matches
/// the active opcode client version.
/// </summary>
public sealed class ProtocolLayoutJsonWriter : IProtocolLayoutWriter
{
    public static string LayoutPathFor(string opcodeDataPath) => Path.Combine(
        Path.GetDirectoryName(Path.GetFullPath(opcodeDataPath)) ?? string.Empty,
        "protocol-layout.json");

    public async Task<OperationResult<ProtocolLayoutWriteResult>> WriteAsync(
        string destinationPath,
        string clientVersion,
        ProtocolLayoutSnapshot layout,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(destinationPath))
        {
            return OperationResult<ProtocolLayoutWriteResult>.Failure(
                "BadOutputPath", "The protocol layout destination is not configured.");
        }

        if (!ClientVersionFormat.IsValid(clientVersion))
        {
            return OperationResult<ProtocolLayoutWriteResult>.Failure(
                "InvalidClientVersion", "A client version is required to write protocol layout data.");
        }

        if (layout is null ||
            layout.Messages is null ||
            layout.Enums is null ||
            layout.Messages.Count == 0 ||
            layout.Messages.Any(pair =>
                string.IsNullOrWhiteSpace(pair.Key) ||
                pair.Value is null ||
                pair.Value.Any(field =>
                    string.IsNullOrWhiteSpace(field.Key) || field.Value <= 0)) ||
            layout.Enums.Any(pair =>
                string.IsNullOrWhiteSpace(pair.Key) ||
                pair.Value is null ||
                pair.Value.Any(member => string.IsNullOrWhiteSpace(member.Key))))
        {
            return OperationResult<ProtocolLayoutWriteResult>.Failure(
                "InvalidLayoutData", "The extracted protocol layout is empty or contains invalid entries.");
        }

        string path;
        byte[] content;
        try
        {
            path = Path.GetFullPath(destinationPath);
            content = Serialize(clientVersion, layout);
        }
        catch (Exception exception) when (exception is ArgumentException or
                                          NotSupportedException or
                                          PathTooLongException)
        {
            return OperationResult<ProtocolLayoutWriteResult>.Failure(
                "BadOutputPath", "The protocol layout destination is not valid.");
        }

        var directory = Path.GetDirectoryName(path);
        if (string.IsNullOrEmpty(directory))
        {
            return OperationResult<ProtocolLayoutWriteResult>.Failure(
                "BadOutputPath", "The protocol layout destination has no parent directory.");
        }

        string? backupPath = null;
        string? backupCandidatePath = null;
        string? temporaryPath = null;
        var originalExisted = false;
        var backupAttempted = false;
        var replaceAttempted = false;
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            Directory.CreateDirectory(directory);

            originalExisted = File.Exists(path);
            if (originalExisted)
            {
                backupCandidatePath = path + "." +
                    DateTime.UtcNow.ToString("yyyyMMdd'T'HHmmssfffffff'Z'", CultureInfo.InvariantCulture) +
                    ".bak";
                backupAttempted = true;
                File.Copy(path, backupCandidatePath, overwrite: false);
                backupPath = backupCandidatePath;
            }

            temporaryPath = Path.Combine(
                directory,
                $".{Path.GetFileName(path)}.{Guid.NewGuid():N}.tmp");
            await using (var stream = new FileStream(
                             temporaryPath,
                             FileMode.CreateNew,
                             FileAccess.Write,
                             FileShare.None,
                             bufferSize: 64 * 1024,
                             FileOptions.Asynchronous | FileOptions.WriteThrough))
            {
                await stream.WriteAsync(content, cancellationToken);
                await stream.FlushAsync(cancellationToken);
                stream.Flush(flushToDisk: true);
            }

            cancellationToken.ThrowIfCancellationRequested();
            replaceAttempted = true;
            File.Move(temporaryPath, path, overwrite: true);
            temporaryPath = null;
            PruneBackups(path);
            return OperationResult<ProtocolLayoutWriteResult>.Success(new ProtocolLayoutWriteResult(backupPath));
        }
        catch (UnauthorizedAccessException)
        {
            return RestoreAfterFailure(path, backupPath, backupCandidatePath, temporaryPath,
                originalExisted, replaceAttempted, "PermissionDenied",
                "Permission was denied while writing the protocol layout data.");
        }
        catch (OperationCanceledException)
        {
            return RestoreAfterFailure(path, backupPath, backupCandidatePath, temporaryPath,
                originalExisted, replaceAttempted, "Cancelled", "Writing protocol layout data was cancelled.");
        }
        catch (IOException)
        {
            return RestoreAfterFailure(path, backupPath, backupCandidatePath, temporaryPath,
                originalExisted, replaceAttempted,
                backupAttempted && backupPath is null ? "BackupFailure" : "WriteFailure",
                "The protocol layout data could not be written.");
        }
        catch (Exception exception) when (exception is ArgumentException or
                                          SecurityException or NotSupportedException)
        {
            return RestoreAfterFailure(path, backupPath, backupCandidatePath, temporaryPath,
                originalExisted, replaceAttempted, "WriteFailure",
                "The protocol layout data could not be written.");
        }
    }

    private static OperationResult<ProtocolLayoutWriteResult> RestoreAfterFailure(
        string destinationPath,
        string? backupPath,
        string? backupCandidatePath,
        string? temporaryPath,
        bool originalExisted,
        bool replaceAttempted,
        string code,
        string message)
    {
        try
        {
            if (replaceAttempted)
            {
                if (backupPath is not null && File.Exists(backupPath))
                    File.Copy(backupPath, destinationPath, overwrite: true);
                else if (!originalExisted && File.Exists(destinationPath))
                    File.Delete(destinationPath);
                else if (originalExisted)
                {
                    return OperationResult<ProtocolLayoutWriteResult>.Failure(
                        "RestoreFailure", $"{message} The previous protocol layout data could not be restored.");
                }
            }

            if (backupCandidatePath is not null &&
                !string.Equals(backupCandidatePath, backupPath, StringComparison.Ordinal) &&
                File.Exists(backupCandidatePath))
            {
                File.Delete(backupCandidatePath);
            }

            if (temporaryPath is not null && File.Exists(temporaryPath))
                File.Delete(temporaryPath);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or SecurityException)
        {
            return OperationResult<ProtocolLayoutWriteResult>.Failure(
                "RestoreFailure", $"{message} The previous protocol layout data could not be restored.");
        }
        finally
        {
            TryDeleteQuietly(temporaryPath);
            if (backupCandidatePath is not null &&
                !string.Equals(backupCandidatePath, backupPath, StringComparison.Ordinal))
            {
                TryDeleteQuietly(backupCandidatePath);
            }
        }

        return OperationResult<ProtocolLayoutWriteResult>.Failure(code, message);
    }

    private static void TryDeleteQuietly(string? path)
    {
        try
        {
            if (path is not null && File.Exists(path))
                File.Delete(path);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or SecurityException)
        {
        }
    }

    private static void PruneBackups(string destinationPath)
    {
        try
        {
            var directory = Path.GetDirectoryName(destinationPath);
            if (string.IsNullOrEmpty(directory))
                return;
            var prefix = Path.GetFileName(destinationPath) + ".";
            var backups = Directory.EnumerateFiles(directory, prefix + "*.bak")
                .OrderByDescending(path => File.GetLastWriteTimeUtc(path))
                .Skip(5);
            foreach (var stale in backups)
                TryDeleteQuietly(stale);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException)
        {
        }
    }

    private static byte[] Serialize(string clientVersion, ProtocolLayoutSnapshot layout)
    {
        var messages = new SortedDictionary<string, SortedDictionary<string, int>>(StringComparer.Ordinal);
        foreach (var pair in layout.Messages.OrderBy(pair => pair.Key, StringComparer.Ordinal))
        {
            var fields = new SortedDictionary<string, int>(StringComparer.Ordinal);
            foreach (var field in pair.Value.OrderBy(field => field.Value).ThenBy(field => field.Key, StringComparer.Ordinal))
                fields[field.Key] = field.Value;
            messages[pair.Key] = fields;
        }

        var enums = new SortedDictionary<string, SortedDictionary<string, int>>(StringComparer.Ordinal);
        foreach (var pair in layout.Enums.OrderBy(pair => pair.Key, StringComparer.Ordinal))
        {
            var members = new SortedDictionary<string, int>(StringComparer.Ordinal);
            foreach (var member in pair.Value.OrderBy(member => member.Value).ThenBy(member => member.Key, StringComparer.Ordinal))
                members[member.Key] = member.Value;
            enums[pair.Key] = members;
        }

        var document = new LayoutDocument(1, clientVersion, messages, enums);
        var json = JsonSerializer.Serialize(document, new JsonSerializerOptions
        {
            WriteIndented = true,
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase
        });
        var text = $"// client-version: {clientVersion}\n{json}\n";
        return new UTF8Encoding(encoderShouldEmitUTF8Identifier: false).GetBytes(text);
    }

    private sealed record LayoutDocument(
        int SchemaVersion,
        string ClientVersion,
        SortedDictionary<string, SortedDictionary<string, int>> Messages,
        SortedDictionary<string, SortedDictionary<string, int>> Enums);
}
