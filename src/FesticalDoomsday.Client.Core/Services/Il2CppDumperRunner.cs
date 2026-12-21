using System.Diagnostics;
using System.IO.Compression;
using System.Net.Http;
using System.Security;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.ComponentModel;

namespace FesticalDoomsday.Client.Updates;

public sealed class Il2CppDumperRunner : IIl2CppDumperRunner
{
    private const string Version = "6.7.46";
    private const string DownloadUrl =
        "https://github.com/Perfare/Il2CppDumper/releases/download/v6.7.46/Il2CppDumper-win-v6.7.46.zip";
    private const string ArchiveSha256 =
        "F5FC60DFC5C034C1FF3FC651514416EBD47658A63493207734537FD25FA2DEA2";
    private const string ExecutableSha256 =
        "071E36D396AE93CB2CFEC032513B46A6BFD67E9B93157830711AB6D79DB55045";
    private const long ArchiveSize = 11_215_992;
    private const long ExecutableSize = 13_374_349;
    private const int CapturedOutputLimit = 8192;
    private static readonly HttpClient HttpClient = new()
    {
        Timeout = TimeSpan.FromMinutes(2)
    };
    private static readonly JsonSerializerOptions ConfigJsonOptions = new()
    {
        WriteIndented = true
    };
    private static readonly string DumperConfig = JsonSerializer.Serialize(new
    {
        DumpMethod = true,
        DumpField = true,
        DumpProperty = true,
        DumpAttribute = true,
        DumpFieldOffset = true,
        DumpMethodOffset = true,
        DumpTypeDefIndex = true,
        GenerateDummyDll = true,
        GenerateStruct = true,
        DummyDllAddToken = true,
        RequireAnyKey = false,
        ForceIl2CppVersion = false,
        ForceVersion = 16,
        ForceDump = false,
        NoRedirectedPointer = false
    }, ConfigJsonOptions);

    private readonly Func<string, CancellationToken, Task<bool>>? _downloadConfirmation;
    private readonly string _bundledDirectory;
    private readonly string? _cacheDirectory;
    private readonly HttpClient _httpClient;

    /// <summary>
    /// The dumper shipped with the app lives in the "App Data" folder next to
    /// the executable (<c>App Data\Il2CppDumper</c>). When it is missing and
    /// no cached copy exists, <paramref name="downloadConfirmation"/> is asked
    /// (with the given message) whether the official release may be downloaded
    /// from GitHub; a null callback means "never download, fail instead".
    /// </summary>
    public Il2CppDumperRunner(Func<string, CancellationToken, Task<bool>>? downloadConfirmation = null)
        : this(downloadConfirmation, null, null)
    {
    }

    internal Il2CppDumperRunner(
        Func<string, CancellationToken, Task<bool>>? downloadConfirmation,
        string? bundledDirectory,
        string? cacheDirectory,
        HttpMessageHandler? httpHandler = null)
    {
        _downloadConfirmation = downloadConfirmation;
        _httpClient = httpHandler is null ? HttpClient : new HttpClient(httpHandler);
        _bundledDirectory = bundledDirectory ?? DefaultBundledDirectory;
        _cacheDirectory = cacheDirectory ?? DefaultCacheDirectory();
    }

    /// <summary>The bundled-dumper folder for an app base directory.</summary>
    public static string BundledDirectoryFor(string baseDirectory) =>
        Path.Combine(baseDirectory, "App Data", "Il2CppDumper");

    public static string DefaultBundledDirectory => BundledDirectoryFor(AppContext.BaseDirectory);

    private static string? DefaultCacheDirectory()
    {
        var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        return string.IsNullOrWhiteSpace(localAppData)
            ? null
            : Path.Combine(localAppData, "FesticalDoomsday", "tools", "Il2CppDumper", $"v{Version}");
    }

    public async Task<OperationResult<Il2CppDumpWorkspace>> GenerateDumpAsync(
        GameClientArtifacts client,
        IProgress<OpcodeUpdateProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        if (!OperatingSystem.IsWindows())
        {
            return OperationResult<Il2CppDumpWorkspace>.Failure(
                "UnsupportedPlatform", "Automatic Il2CppDumper is currently available on Windows only.");
        }

        var executable = await EnsureExecutableAsync(progress, cancellationToken);
        if (!executable.Succeeded || executable.Value is null)
        {
            return OperationResult<Il2CppDumpWorkspace>.Failure(
                executable.Error?.Code ?? "DumperInstallFailure",
                executable.Error?.Message ?? "Il2CppDumper could not be prepared.");
        }

        string? workspacePath = null;
        var keepWorkspace = false;
        var result = OperationResult<Il2CppDumpWorkspace>.Failure(
            "DumperFailure", "Il2CppDumper could not process this game client.");
        try
        {
            var tempRoot = Path.Combine(Path.GetTempPath(), "FesticalDoomsday");
            workspacePath = Path.Combine(tempRoot, $"il2cpp-dump-{Guid.NewGuid():N}");
            Directory.CreateDirectory(workspacePath);

            var processResult = await RunDumperAsync(
                executable.Value,
                client,
                workspacePath,
                cancellationToken);

            if (!processResult.Succeeded &&
                string.Equals(processResult.Error?.Code, "DumperRuntimeMissing", StringComparison.Ordinal) &&
                executable.Value.StartsWith(_bundledDirectory, StringComparison.OrdinalIgnoreCase))
            {
                // The bundled framework-dependent build cannot start without
                // a shared .NET runtime. Fall back (with the usual download
                // confirmation) to the verified self-contained build instead
                // of failing a machine that has no runtime installed.
                var fallback = await EnsureExecutableAsync(progress, cancellationToken, skipBundled: true);
                if (fallback.Succeeded && fallback.Value is not null &&
                    !string.Equals(fallback.Value, executable.Value, StringComparison.OrdinalIgnoreCase))
                {
                    CleanupDump(new Il2CppDumpWorkspace(
                        workspacePath, Path.Combine(workspacePath, "dump.cs")));
                    workspacePath = Path.Combine(tempRoot, $"il2cpp-dump-{Guid.NewGuid():N}");
                    Directory.CreateDirectory(workspacePath);
                    processResult = await RunDumperAsync(
                        fallback.Value,
                        client,
                        workspacePath,
                        cancellationToken);
                }
            }

            if (!processResult.Succeeded)
            {
                result = OperationResult<Il2CppDumpWorkspace>.Failure(
                    processResult.Error?.Code ?? "DumperFailure",
                    processResult.Error?.Message ?? "Il2CppDumper could not process this game client.");
            }
            else
            {
                var dumpCsPath = Path.Combine(workspacePath, "dump.cs");
                if (!File.Exists(dumpCsPath))
                {
                    result = OperationResult<Il2CppDumpWorkspace>.Failure(
                        "DumperOutputMissing",
                        "Il2CppDumper finished without producing dump.cs.");
                }
                else
                {
                    keepWorkspace = true;
                    result = OperationResult<Il2CppDumpWorkspace>.Success(
                        new Il2CppDumpWorkspace(workspacePath, dumpCsPath));
                }
            }
        }
        catch (UnauthorizedAccessException)
        {
            result = OperationResult<Il2CppDumpWorkspace>.Failure(
                "TempDirectoryUnavailable", "Permission was denied while creating the temporary dumper directory.");
        }
        catch (IOException)
        {
            result = OperationResult<Il2CppDumpWorkspace>.Failure(
                "TempDirectoryUnavailable", "The temporary dumper directory could not be created or accessed.");
        }
        catch (OperationCanceledException)
        {
            result = OperationResult<Il2CppDumpWorkspace>.Failure(
                "Cancelled", "The IL2CPP dump operation was cancelled.");
        }
        catch (Exception exception) when (exception is ArgumentException or
                                          NotSupportedException or
                                          PathTooLongException)
        {
            result = OperationResult<Il2CppDumpWorkspace>.Failure(
                "TempDirectoryUnavailable", "The temporary dumper directory is not available.");
        }
        finally
        {
            if (!keepWorkspace && workspacePath is not null)
            {
                // Best-effort only: a cleanup problem must not mask the real
                // failure (or the cancellation) that brought us here.
                CleanupDump(new Il2CppDumpWorkspace(
                    workspacePath, Path.Combine(workspacePath, "dump.cs")));
            }
        }

        return result;
    }

    public OperationResult<bool> CleanupDump(Il2CppDumpWorkspace workspace)
    {
        try
        {
            var tempRoot = Path.GetFullPath(Path.Combine(Path.GetTempPath(), "FesticalDoomsday"))
                .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                + Path.DirectorySeparatorChar;
            var directory = Path.GetFullPath(workspace.DirectoryPath);
            if (!directory.StartsWith(tempRoot, StringComparison.OrdinalIgnoreCase) ||
                !Path.GetFileName(directory).StartsWith("il2cpp-dump-", StringComparison.Ordinal))
            {
                return OperationResult<bool>.Failure(
                    "TempCleanupFailure", "The temporary dumper directory was not in the expected location.");
            }

            if (Directory.Exists(directory))
                Directory.Delete(directory, recursive: true);

            return OperationResult<bool>.Success(true);
        }
        catch (UnauthorizedAccessException)
        {
            return OperationResult<bool>.Failure(
                "TempCleanupFailure", "Permission was denied while removing temporary dumper files.");
        }
        catch (IOException)
        {
            return OperationResult<bool>.Failure(
                "TempCleanupFailure", "Temporary dumper files could not be removed.");
        }
        catch (Exception exception) when (exception is ArgumentException or
                                          NotSupportedException or
                                          PathTooLongException)
        {
            return OperationResult<bool>.Failure(
                "TempCleanupFailure", "The temporary dumper directory could not be removed.");
        }
    }

    private static readonly SemaphoreSlim ToolCacheLock = new(1, 1);

    private async Task<OperationResult<string>> EnsureExecutableAsync(
        IProgress<OpcodeUpdateProgress>? progress,
        CancellationToken cancellationToken,
        bool skipBundled = false)
    {
        try
        {
            await ToolCacheLock.WaitAsync(cancellationToken);
        }
        catch (OperationCanceledException)
        {
            return OperationResult<string>.Failure(
                "Cancelled", "Downloading Il2CppDumper was cancelled.");
        }

        try
        {
            return await EnsureExecutableCoreAsync(progress, cancellationToken, skipBundled);
        }
        finally
        {
            ToolCacheLock.Release();
        }
    }

    private async Task<OperationResult<string>> EnsureExecutableCoreAsync(
        IProgress<OpcodeUpdateProgress>? progress,
        CancellationToken cancellationToken,
        bool skipBundled)
    {
        var bundledDirectory = _bundledDirectory;
        var bundledExecutablePath = Path.Combine(bundledDirectory, "Il2CppDumper.exe");

        // 1) The copy shipped with the app, in the "App Data" folder next to
        //    the executable. This is the normal path for build/publish output.
        //    Skipped on the runtime-missing retry: the bundled build is
        //    framework-dependent, so without a shared .NET runtime it can
        //    never start and the verified self-contained download must be used.
        if (!skipBundled && File.Exists(bundledExecutablePath))
        {
            try
            {
                progress?.Report(new OpcodeUpdateProgress(
                    OpcodeUpdateStage.Dumping, "Using the bundled Il2CppDumper from the App Data folder…"));
                await EnsureConfigAsync(
                    Path.Combine(bundledDirectory, "config.json"),
                    Path.Combine(bundledDirectory, $".config-{Guid.NewGuid():N}.json"),
                    cancellationToken);
                return OperationResult<string>.Success(bundledExecutablePath);
            }
            catch (OperationCanceledException)
            {
                return OperationResult<string>.Failure(
                    "Cancelled", "The IL2CPP dump operation was cancelled.");
            }
            catch (Exception exception) when (exception is UnauthorizedAccessException or
                                              IOException or SecurityException)
            {
                // Read-only program folder: mirror the bundled files into the
                // per-user cache and run from there instead.
                var mirrored = await MirrorBundledToCacheAsync(bundledDirectory, cancellationToken);
                if (mirrored is not null)
                    return OperationResult<string>.Success(mirrored);
            }
        }

        // 2) Per-user cache from an earlier confirmed download (pinned build).
        if (_cacheDirectory is not null)
        {
            var cachedExecutablePath = Path.Combine(_cacheDirectory, "Il2CppDumper.exe");
            try
            {
                if (File.Exists(cachedExecutablePath) &&
                    string.Equals(await GetSha256Async(cachedExecutablePath, cancellationToken),
                        ExecutableSha256, StringComparison.Ordinal))
                {
                    await EnsureConfigAsync(
                        Path.Combine(_cacheDirectory, "config.json"),
                        Path.Combine(_cacheDirectory, $".config-{Guid.NewGuid():N}.json"),
                        cancellationToken);
                    return OperationResult<string>.Success(cachedExecutablePath);
                }
            }
            catch (OperationCanceledException)
            {
                return OperationResult<string>.Failure(
                    "Cancelled", "Downloading Il2CppDumper was cancelled.");
            }
            catch (Exception exception) when (exception is UnauthorizedAccessException or
                                              IOException or SecurityException)
            {
                // Fall through: the confirmed download below re-prepares the tool.
            }
        }

        // 3) Nothing usable on disk: ask the user before downloading anything.
        if (_downloadConfirmation is null)
        {
            return OperationResult<string>.Failure(
                "DumperNotFound",
                "Il2CppDumper was not found next to the app (expected in the \"App Data\" folder beside the executable) or in the local tool cache. " +
                "Run the app from a complete build folder, or place Il2CppDumper.exe with its DLLs in \"App Data\\Il2CppDumper\" next to the executable.");
        }

        bool downloadAccepted;
        try
        {
            downloadAccepted = await _downloadConfirmation(
                $"Il2CppDumper was not found next to the app (App Data folder) or in the local cache.{Environment.NewLine}{Environment.NewLine}" +
                $"Download Il2CppDumper v{Version} from the official GitHub release now?{Environment.NewLine}" +
                "(About 11 MB; the archive is verified by SHA-256 before use.)",
                cancellationToken);
        }
        catch (OperationCanceledException)
        {
            return OperationResult<string>.Failure(
                "Cancelled", "Downloading Il2CppDumper was cancelled.");
        }

        if (!downloadAccepted)
        {
            return OperationResult<string>.Failure(
                "DumperDownloadDeclined",
                "Il2CppDumper download declined. To use automatic opcode updates, place Il2CppDumper in the \"App Data\\Il2CppDumper\" folder next to the executable and retry.");
        }

        // Prefer saving the download next to the app (App Data); fall back to
        // the per-user cache when the program folder is not writable.
        var cacheDirectory = _cacheDirectory;
        if (await CanWriteDirectoryAsync(bundledDirectory, cancellationToken))
            cacheDirectory = bundledDirectory;
        if (cacheDirectory is null)
        {
            return OperationResult<string>.Failure(
                "ToolCacheUnavailable",
                "Neither the App Data folder next to the app nor local application data is available to save Il2CppDumper.");
        }

        var executablePath = Path.Combine(cacheDirectory, "Il2CppDumper.exe");
        var configPath = Path.Combine(cacheDirectory, "config.json");
        var archivePath = Path.Combine(cacheDirectory, $".dumper-{Guid.NewGuid():N}.zip");
        var executableTempPath = Path.Combine(cacheDirectory, $".dumper-{Guid.NewGuid():N}.exe");
        var configTempPath = Path.Combine(cacheDirectory, $".config-{Guid.NewGuid():N}.json");

        try
        {
            Directory.CreateDirectory(cacheDirectory);

            progress?.Report(new OpcodeUpdateProgress(
                OpcodeUpdateStage.Dumping, "Downloading Il2CppDumper for first use…"));
            using var response = await _httpClient.GetAsync(
                DownloadUrl,
                HttpCompletionOption.ResponseHeadersRead,
                cancellationToken);
            if (!response.IsSuccessStatusCode)
            {
                return OperationResult<string>.Failure(
                    "DumperDownloadFailure", "Il2CppDumper could not be downloaded from its official release.");
            }

            // No exact Content-Length pre-check: chunked/proxied responses may
            // legitimately omit or alter it. The SHA-256 checks below are the
            // integrity authority.
            await using (var responseStream = await response.Content.ReadAsStreamAsync(cancellationToken))
            await using (var archiveStream = new FileStream(
                             archivePath,
                             FileMode.CreateNew,
                             FileAccess.Write,
                             FileShare.None,
                             bufferSize: 64 * 1024,
                             FileOptions.Asynchronous | FileOptions.WriteThrough))
            {
                // The pinned archive has an exact size; stop reading past it
                // instead of letting a bad endpoint fill the disk and only
                // failing the hash check after a full download.
                var downloadBuffer = new byte[64 * 1024];
                long downloaded = 0;
                int read;
                while ((read = await responseStream.ReadAsync(downloadBuffer, cancellationToken)) > 0)
                {
                    downloaded += read;
                    if (downloaded > ArchiveSize)
                    {
                        return OperationResult<string>.Failure(
                            "DumperIntegrityFailure",
                            "The downloaded Il2CppDumper archive exceeded its expected size.");
                    }

                    await archiveStream.WriteAsync(downloadBuffer.AsMemory(0, read), cancellationToken);
                }
                await archiveStream.FlushAsync(cancellationToken);
                archiveStream.Flush(flushToDisk: true);
            }

            if (!string.Equals(await GetSha256Async(archivePath, cancellationToken),
                    ArchiveSha256, StringComparison.Ordinal))
            {
                return OperationResult<string>.Failure(
                    "DumperIntegrityFailure",
                    "The downloaded Il2CppDumper archive failed its SHA-256 integrity check.");
            }

            using (var archive = ZipFile.OpenRead(archivePath))
            {
                var executableEntry = archive.GetEntry("Il2CppDumper.exe");
                if (executableEntry is null || executableEntry.Length != ExecutableSize)
                {
                    return OperationResult<string>.Failure(
                        "DumperPackageInvalid", "The Il2CppDumper release archive is missing its executable.");
                }

                await using var entryStream = executableEntry.Open();
                await using var outputStream = new FileStream(
                    executableTempPath,
                    FileMode.CreateNew,
                    FileAccess.Write,
                    FileShare.None,
                    bufferSize: 64 * 1024,
                    FileOptions.Asynchronous | FileOptions.WriteThrough);
                await entryStream.CopyToAsync(outputStream, cancellationToken);
                await outputStream.FlushAsync(cancellationToken);
                outputStream.Flush(flushToDisk: true);
            }

            if (!string.Equals(await GetSha256Async(executableTempPath, cancellationToken),
                    ExecutableSha256, StringComparison.Ordinal))
            {
                return OperationResult<string>.Failure(
                    "DumperIntegrityFailure", "The extracted Il2CppDumper executable failed its integrity check.");
            }

            await File.WriteAllTextAsync(
                configTempPath,
                DumperConfig,
                new UTF8Encoding(encoderShouldEmitUTF8Identifier: false),
                cancellationToken);
            File.Move(executableTempPath, executablePath, overwrite: true);
            File.Move(configTempPath, configPath, overwrite: true);
            return OperationResult<string>.Success(executablePath);
        }
        catch (HttpRequestException)
        {
            return OperationResult<string>.Failure(
                "DumperDownloadFailure", "Could not reach GitHub to download Il2CppDumper. Check the internet connection.");
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            // HttpClient's own timeout surfaces as OperationCanceledException
            // too: that is a download failure, not a user cancellation.
            return OperationResult<string>.Failure(
                "DumperDownloadFailure", "Downloading Il2CppDumper timed out. Check the internet connection.");
        }
        catch (OperationCanceledException)
        {
            return OperationResult<string>.Failure(
                "Cancelled", "Downloading Il2CppDumper was cancelled.");
        }
        catch (UnauthorizedAccessException)
        {
            return OperationResult<string>.Failure(
                "ToolCacheUnavailable", "Permission was denied while preparing Il2CppDumper next to the app or in local application data.");
        }
        catch (InvalidDataException)
        {
            return OperationResult<string>.Failure(
                "DumperPackageInvalid", "The Il2CppDumper release archive could not be read.");
        }
        catch (IOException)
        {
            return OperationResult<string>.Failure(
                "ToolCacheUnavailable", "Il2CppDumper could not be saved next to the app or in local application data.");
        }
        catch (SecurityException)
        {
            return OperationResult<string>.Failure(
                "ToolCacheUnavailable", "Access to the Il2CppDumper cache was denied.");
        }
        finally
        {
            DeleteFileIfPresent(archivePath);
            DeleteFileIfPresent(executableTempPath);
            DeleteFileIfPresent(configTempPath);
        }
    }

    /// <summary>
    /// Copy the bundled dumper files into the per-user cache (used when the
    /// program folder is read-only so the bundled config cannot be written
    /// in place). Returns the cached executable path, or null on failure.
    /// </summary>
    private async Task<string?> MirrorBundledToCacheAsync(
        string bundledDirectory,
        CancellationToken cancellationToken)
    {
        if (_cacheDirectory is null)
            return null;

        try
        {
            Directory.CreateDirectory(_cacheDirectory);
            foreach (var file in Directory.GetFiles(bundledDirectory))
            {
                cancellationToken.ThrowIfCancellationRequested();
                File.Copy(file, Path.Combine(_cacheDirectory, Path.GetFileName(file)), overwrite: true);
            }

            var executablePath = Path.Combine(_cacheDirectory, "Il2CppDumper.exe");
            if (!File.Exists(executablePath))
                return null;

            await EnsureConfigAsync(
                Path.Combine(_cacheDirectory, "config.json"),
                Path.Combine(_cacheDirectory, $".config-{Guid.NewGuid():N}.json"),
                cancellationToken);
            return executablePath;
        }
        catch (Exception exception) when (exception is UnauthorizedAccessException or
                                          IOException or SecurityException or ArgumentException)
        {
            return null;
        }
    }

    private static async Task<bool> CanWriteDirectoryAsync(
        string directory,
        CancellationToken cancellationToken)
    {
        var probePath = Path.Combine(directory, $".write-probe-{Guid.NewGuid():N}.tmp");
        try
        {
            Directory.CreateDirectory(directory);
            await File.WriteAllTextAsync(probePath, ".", cancellationToken);
            File.Delete(probePath);
            return true;
        }
        catch (Exception exception) when (exception is UnauthorizedAccessException or
                                          IOException or SecurityException or
                                          ArgumentException or NotSupportedException)
        {
            DeleteFileIfPresent(probePath);
            return false;
        }
    }

    private static async Task EnsureConfigAsync(
        string configPath,
        string temporaryPath,
        CancellationToken cancellationToken)
    {
        if (File.Exists(configPath) &&
            string.Equals(await File.ReadAllTextAsync(configPath, cancellationToken),
                DumperConfig, StringComparison.Ordinal))
        {
            return;
        }

        try
        {
            await File.WriteAllTextAsync(
                temporaryPath,
                DumperConfig,
                new UTF8Encoding(encoderShouldEmitUTF8Identifier: false),
                cancellationToken);
            File.Move(temporaryPath, configPath, overwrite: true);
        }
        finally
        {
            // On success the temp path no longer exists (it was moved); on
            // failure it must not be left behind in the tool folder.
            DeleteFileIfPresent(temporaryPath);
        }
    }

    private static async Task<OperationResult<bool>> RunDumperAsync(
        string executablePath,
        GameClientArtifacts client,
        string outputDirectory,
        CancellationToken cancellationToken)
    {
        using var process = new Process();
        process.StartInfo = new ProcessStartInfo
        {
            FileName = executablePath,
            WorkingDirectory = Path.GetDirectoryName(executablePath)!,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        // The bundled build targets .NET 6; roll forward to whatever runtime
        // is installed (harmless for the self-contained download build).
        process.StartInfo.Environment["DOTNET_ROLL_FORWARD"] = "LatestMajor";
        process.StartInfo.ArgumentList.Add(client.GameAssemblyPath);
        process.StartInfo.ArgumentList.Add(client.MetadataPath);
        process.StartInfo.ArgumentList.Add(outputDirectory);

        Task<string>? standardOutput = null;
        Task<string>? standardError = null;
        try
        {
            if (!process.Start())
            {
                return OperationResult<bool>.Failure(
                    "DumperLaunchFailure", "Il2CppDumper could not be started.");
            }

            process.StandardInput.Close();
            standardOutput = ReadLimitedOutputAsync(process.StandardOutput);
            standardError = ReadLimitedOutputAsync(process.StandardError);

            using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(5));
            using var linkedCancellation = CancellationTokenSource.CreateLinkedTokenSource(
                cancellationToken, timeout.Token);

            try
            {
                await process.WaitForExitAsync(linkedCancellation.Token);
            }
            catch (OperationCanceledException)
            {
                TryKill(process);
                await process.WaitForExitAsync(CancellationToken.None);
                await Task.WhenAll(standardOutput, standardError);

                return cancellationToken.IsCancellationRequested
                    ? OperationResult<bool>.Failure("Cancelled", "The IL2CPP dump operation was cancelled.")
                    : OperationResult<bool>.Failure(
                        "DumperTimeout", "Il2CppDumper exceeded the five-minute time limit.");
            }

            var output = await Task.WhenAll(standardOutput, standardError);
            if (process.ExitCode != 0)
            {
                var error = DetectDumperError(
                    output[0] + Environment.NewLine + output[1],
                    process.ExitCode);
                return OperationResult<bool>.Failure(
                    error.Code,
                    error.Message);
            }

            return OperationResult<bool>.Success(true);
        }
        catch (Win32Exception)
        {
            return OperationResult<bool>.Failure(
                "DumperLaunchFailure", "Il2CppDumper could not be started on this computer.");
        }
        catch (OperationCanceledException)
        {
            TryKill(process);
            try
            {
                await process.WaitForExitAsync(CancellationToken.None);
            }
            catch (Exception exception) when (exception is InvalidOperationException or
                                              Win32Exception or
                                              IOException)
            {
            }

            return OperationResult<bool>.Failure(
                "Cancelled", "The IL2CPP dump operation was cancelled.");
        }
        catch (Exception exception) when (exception is InvalidOperationException or IOException)
        {
            TryKill(process);
            try
            {
                await process.WaitForExitAsync(CancellationToken.None);
            }
            catch (Exception waitException) when (waitException is InvalidOperationException or
                                                   Win32Exception or IOException)
            {
            }

            if (standardOutput is not null && standardError is not null)
            {
                try
                {
                    await Task.WhenAll(standardOutput, standardError);
                }
                catch (Exception)
                {
                }
            }

            return OperationResult<bool>.Failure(
                "DumperFailure", "Il2CppDumper stopped unexpectedly while processing this game client.");
        }
    }

    private static async Task<string> ReadLimitedOutputAsync(StreamReader reader)
    {
        var output = new StringBuilder(CapturedOutputLimit);
        var buffer = new char[2048];
        int read;
        while ((read = await reader.ReadAsync(buffer.AsMemory())) > 0)
        {
            var remaining = CapturedOutputLimit - output.Length;
            if (read >= CapturedOutputLimit)
            {
                output.Clear();
                output.Append(buffer, read - CapturedOutputLimit, CapturedOutputLimit);
            }
            else if (read > remaining)
            {
                output.Remove(0, read - remaining);
                output.Append(buffer, 0, read);
            }
            else
            {
                output.Append(buffer, 0, read);
            }
        }

        return output.ToString();
    }

    private static UpdateError DetectDumperError(string output, int exitCode)
    {
        if (output.Contains("Microsoft.NETCore.App", StringComparison.OrdinalIgnoreCase) &&
            output.Contains("was not found", StringComparison.OrdinalIgnoreCase))
        {
            return new UpdateError(
                "DumperRuntimeMissing",
                "The bundled Il2CppDumper needs a .NET runtime that is not installed on this computer.");
        }

        if (output.Contains("metadata file supplied is not valid metadata file",
                StringComparison.OrdinalIgnoreCase))
        {
            return new UpdateError(
                "UnsupportedMetadata",
                "Il2CppDumper rejected the metadata. Verify both game files came from the same install; this client format may be unsupported.");
        }

        if (output.Contains("Can't use auto mode to process file", StringComparison.OrdinalIgnoreCase))
        {
            return new UpdateError(
                "UnsupportedClientLayout",
                "Il2CppDumper could not automatically identify this game client layout.");
        }

        return new UpdateError(
            "DumperFailure",
            $"Il2CppDumper could not process this game client (exit code {exitCode}).");
    }

    private static async Task<string> GetSha256Async(
        string path,
        CancellationToken cancellationToken)
    {
        await using var stream = new FileStream(
            path,
            FileMode.Open,
            FileAccess.Read,
            FileShare.Read,
            bufferSize: 64 * 1024,
            FileOptions.Asynchronous | FileOptions.SequentialScan);
        var hash = await SHA256.HashDataAsync(stream, cancellationToken);
        return Convert.ToHexString(hash);
    }

    private static void TryKill(Process process)
    {
        try
        {
            if (!process.HasExited)
                process.Kill(entireProcessTree: true);
        }
        catch (Exception exception) when (exception is InvalidOperationException or
                                          Win32Exception or
                                          NotSupportedException)
        {
        }
    }

    private static void DeleteFileIfPresent(string path)
    {
        try
        {
            if (File.Exists(path))
                File.Delete(path);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
        }
    }
}
