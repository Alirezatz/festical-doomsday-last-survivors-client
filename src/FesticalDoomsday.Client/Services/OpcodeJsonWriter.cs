using System.Globalization;
using System.Security;
using System.Text;
using System.Text.Json;

namespace FesticalDoomsday.Client.Updates;

public sealed class OpcodeJsonWriter : IOpcodeWriter
{
    public async Task<OperationResult<OpcodeWriteResult>> WriteAsync(
        string destinationPath,
        string clientVersion,
        IReadOnlyDictionary<int, string> opcodes,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(destinationPath))
        {
            return OperationResult<OpcodeWriteResult>.Failure(
                "BadOutputPath", "The opcode data destination is not configured.");
        }

        if (!ClientVersionFormat.IsValid(clientVersion))
        {
            return OperationResult<OpcodeWriteResult>.Failure(
                "InvalidClientVersion", "A client version is required to write opcode data.");
        }

        if (opcodes is null ||
            opcodes.Count == 0 ||
            opcodes.Any(pair =>
                pair.Key is < 0 or > ushort.MaxValue || string.IsNullOrWhiteSpace(pair.Value)) ||
            opcodes.Values.Distinct(StringComparer.Ordinal).Count() != opcodes.Count)
        {
            return OperationResult<OpcodeWriteResult>.Failure(
                "InvalidOpcodeData", "The extracted opcode table is empty or contains invalid entries.");
        }

        string path;
        byte[] content;
        try
        {
            path = Path.GetFullPath(destinationPath);
            content = Serialize(clientVersion, opcodes);
        }
        catch (Exception exception) when (exception is ArgumentException or
                                          NotSupportedException or
                                          PathTooLongException)
        {
            return OperationResult<OpcodeWriteResult>.Failure(
                "BadOutputPath", "The opcode data destination is not valid.");
        }

        var directory = Path.GetDirectoryName(path);
        if (string.IsNullOrEmpty(directory))
        {
            return OperationResult<OpcodeWriteResult>.Failure(
                "BadOutputPath", "The opcode data destination has no parent directory.");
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
            return OperationResult<OpcodeWriteResult>.Success(new OpcodeWriteResult(backupPath));
        }
        catch (UnauthorizedAccessException)
        {
            return RestoreAfterFailure(path, backupPath, backupCandidatePath, temporaryPath,
                originalExisted, replaceAttempted,
                backupAttempted && backupPath is null ? "BackupFailure" : "PermissionDenied",
                backupAttempted && backupPath is null
                    ? "Permission was denied while creating the opcode backup."
                    : "Permission was denied while writing the opcode data.");
        }
        catch (OperationCanceledException)
        {
            return RestoreAfterFailure(path, backupPath, backupCandidatePath, temporaryPath,
                originalExisted, replaceAttempted, "Cancelled", "Writing opcode data was cancelled.");
        }
        catch (IOException)
        {
            return RestoreAfterFailure(path, backupPath, backupCandidatePath, temporaryPath,
                originalExisted, replaceAttempted,
                backupAttempted && backupPath is null ? "BackupFailure" : "WriteFailure",
                backupAttempted && backupPath is null
                    ? "The previous opcode data could not be backed up."
                    : "The opcode data could not be written.");
        }
        catch (Exception exception) when (exception is ArgumentException or
                                          NotSupportedException or
                                          SecurityException)
        {
            return RestoreAfterFailure(path, backupPath, backupCandidatePath, temporaryPath,
                originalExisted, replaceAttempted, "WriteFailure",
                "The opcode data could not be written.");
        }
    }

    private static OperationResult<OpcodeWriteResult> RestoreAfterFailure(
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
                    return OperationResult<OpcodeWriteResult>.Failure(
                        "RestoreFailure", $"{message} The previous opcode data could not be restored.");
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
            return OperationResult<OpcodeWriteResult>.Failure(
                "RestoreFailure", $"{message} The previous opcode data could not be restored.");
        }
        finally
        {
            // The early return above (original existed but no backup could be
            // taken) must not leak the temp/candidate files either.
            TryDeleteQuietly(temporaryPath);
            if (backupCandidatePath is not null &&
                !string.Equals(backupCandidatePath, backupPath, StringComparison.Ordinal))
            {
                TryDeleteQuietly(backupCandidatePath);
            }
        }

        return OperationResult<OpcodeWriteResult>.Failure(code, message);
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

    /// <summary>Keep only the newest few opcode backups so updates cannot accumulate them without bound.</summary>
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

    private static byte[] Serialize(string clientVersion, IReadOnlyDictionary<int, string> opcodes)
    {
        var sorted = new SortedDictionary<int, string>();
        foreach (var pair in opcodes.OrderBy(pair => pair.Key))
            sorted.Add(pair.Key, pair.Value);

        var document = new OpcodeJsonDocument(1, clientVersion, sorted);
        var json = JsonSerializer.Serialize(document, new JsonSerializerOptions
        {
            WriteIndented = true,
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase
        });
        var text = $"// client-version: {clientVersion}\n{json}\n";
        return new UTF8Encoding(encoderShouldEmitUTF8Identifier: false).GetBytes(text);
    }

    private sealed record OpcodeJsonDocument(
        int SchemaVersion,
        string ClientVersion,
        SortedDictionary<int, string> Opcodes);
}
