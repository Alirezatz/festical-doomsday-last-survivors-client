using System.Text.RegularExpressions;

namespace FesticalDoomsday.Client.Updates;

internal static class ClientVersionFormat
{
    // \A..\z (not ^..$): a bare $ also matches before a trailing newline,
    // which would let "1.2.3\n" through as a "valid" version.
    private static readonly Regex SafeVersion = new(
        @"\A[A-Za-z0-9][A-Za-z0-9._:+-]{0,127}\z",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    public static bool IsValid(string? version) =>
        !string.IsNullOrWhiteSpace(version) && SafeVersion.IsMatch(version);
}

public sealed record UpdateError(string Code, string Message);

public sealed record OperationResult<T>(T? Value, UpdateError? Error)
{
    public bool Succeeded => Error is null;

    public static OperationResult<T> Success(T value) => new(value, null);

    public static OperationResult<T> Failure(string code, string message) =>
        new(default, new UpdateError(code, message));
}

public sealed record GameClientArtifacts(
    string GameDirectory,
    string GameAssemblyPath,
    string MetadataPath,
    string DataDirectory,
    IReadOnlyList<string> VersionSourcePaths);

public sealed record ClientVersionInfo(string Version, string Fingerprint, string Source);

public sealed record OpcodeSnapshot(string ClientVersion, IReadOnlyDictionary<int, string> Names);

public sealed record OpcodeChange(int Opcode, string? PreviousName, string? CurrentName);

public sealed record OpcodeWriteResult(string? BackupPath);

public sealed record Il2CppDumpWorkspace(string DirectoryPath, string DumpCsPath);

public enum OpcodeUpdateStatus
{
    UpToDate,
    Updated,
    Preview,
    OutOfDate,
    ExtractionNotImplemented,
    Failed,
    Cancelled
}

public enum OpcodeUpdateStage
{
    ValidatingPath,
    DetectingVersion,
    ComparingVersions,
    NeedsUpdate,
    Dumping,
    Extracting,
    Writing
}

public sealed record OpcodeUpdateProgress(OpcodeUpdateStage Stage, string Message);

public sealed record OpcodeUpdateRequest(
    string GamePath,
    string? DumpCsPath = null,
    bool CheckOnly = false,
    bool DryRun = false);

public sealed record OpcodeUpdateResult(
    OpcodeUpdateStatus Status,
    ClientVersionInfo? Client = null,
    string? CurrentVersion = null,
    int Added = 0,
    int Removed = 0,
    int Renamed = 0,
    IReadOnlyList<OpcodeChange>? Changes = null,
    string? BackupPath = null,
    UpdateError? Error = null,
    int LayoutMessageCount = 0,
    string? LayoutBackupPath = null,
    string? CatalogRefresh = null,
    string? GpcLoginRefresh = null)
{
    public bool IsSuccess => Status is OpcodeUpdateStatus.UpToDate or
        OpcodeUpdateStatus.Updated or OpcodeUpdateStatus.Preview;
}

/// <summary>
/// The protobuf field layout of the game's <c>Protomsg</c> messages plus the
/// enums this client depends on, extracted from the same IL2CPP dump as the
/// opcode table. Keys of <see cref="Messages"/> are class names, values map
/// field name -> protobuf field number. <see cref="Enums"/> keys are
/// qualified "Namespace.EnumName".
/// </summary>
public sealed record ProtocolLayoutSnapshot(
    IReadOnlyDictionary<string, IReadOnlyDictionary<string, int>> Messages,
    IReadOnlyDictionary<string, IReadOnlyDictionary<string, int>> Enums);

public sealed record ProtocolLayoutWriteResult(string? BackupPath);

public interface IProtocolLayoutSource
{
    Task<OperationResult<ProtocolLayoutSnapshot>> ExtractAsync(
        string dumpCsPath,
        CancellationToken cancellationToken = default);
}

public interface IProtocolLayoutWriter
{
    Task<OperationResult<ProtocolLayoutWriteResult>> WriteAsync(
        string destinationPath,
        string clientVersion,
        ProtocolLayoutSnapshot layout,
        CancellationToken cancellationToken = default);
}

public interface IGameClientLocator
{
    Task<OperationResult<GameClientArtifacts>> LocateAsync(
        string gameFolderPath,
        CancellationToken cancellationToken = default);
}

public interface IClientVersionDetector
{
    Task<OperationResult<ClientVersionInfo>> DetectAsync(
        GameClientArtifacts client,
        CancellationToken cancellationToken = default);
}

public interface IOpcodeSource
{
    Task<OperationResult<IReadOnlyDictionary<int, string>>> ExtractAsync(
        string dumpCsPath,
        CancellationToken cancellationToken = default);
}

public interface IIl2CppDumperRunner
{
    Task<OperationResult<Il2CppDumpWorkspace>> GenerateDumpAsync(
        GameClientArtifacts client,
        IProgress<OpcodeUpdateProgress>? progress = null,
        CancellationToken cancellationToken = default);

    OperationResult<bool> CleanupDump(Il2CppDumpWorkspace workspace);
}

public interface IOpcodeWriter
{
    Task<OperationResult<OpcodeWriteResult>> WriteAsync(
        string destinationPath,
        string clientVersion,
        IReadOnlyDictionary<int, string> opcodes,
        CancellationToken cancellationToken = default);
}
