using System.Security;
using FesticalDoomsday.Client.Services;

namespace FesticalDoomsday.Client.Updates;

public sealed class OpcodesUpdateService
{
    private readonly IGameClientLocator _locator;
    private readonly IClientVersionDetector _versionDetector;
    private readonly IOpcodeSource _opcodeSource;
    private readonly IIl2CppDumperRunner _dumperRunner;
    private readonly IOpcodeWriter _writer;
    private readonly IProtocolLayoutSource _layoutSource;
    private readonly IProtocolLayoutWriter _layoutWriter;
    private readonly string _destinationPath;
    private readonly Func<OpcodeSnapshot> _currentSnapshot;

    public OpcodesUpdateService(
        IGameClientLocator locator,
        IClientVersionDetector versionDetector,
        IOpcodeSource opcodeSource,
        IOpcodeWriter writer,
        string destinationPath,
        Func<OpcodeSnapshot> currentSnapshot,
        IIl2CppDumperRunner? dumperRunner = null,
        IProtocolLayoutSource? layoutSource = null,
        IProtocolLayoutWriter? layoutWriter = null)
    {
        _locator = locator;
        _versionDetector = versionDetector;
        _opcodeSource = opcodeSource;
        _dumperRunner = dumperRunner ?? new Il2CppDumperRunner();
        _writer = writer;
        _layoutSource = layoutSource ?? new Il2CppDumperLayoutSource();
        _layoutWriter = layoutWriter ?? new ProtocolLayoutJsonWriter();
        _destinationPath = destinationPath;
        _currentSnapshot = currentSnapshot;
    }

    private sealed record ExtractedBundle(
        IReadOnlyDictionary<int, string> Opcodes,
        ProtocolLayoutSnapshot Layout);

    public async Task<OpcodeUpdateResult> UpdateAsync(
        OpcodeUpdateRequest request,
        IProgress<OpcodeUpdateProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        if (request is null || string.IsNullOrWhiteSpace(request.GamePath))
        {
            return Failed("BadPath", "Enter the game client folder path.");
        }

        progress?.Report(new OpcodeUpdateProgress(
            OpcodeUpdateStage.ValidatingPath, "Validating game client folder…"));
        OperationResult<GameClientArtifacts> location;
        try
        {
            location = await _locator.LocateAsync(request.GamePath, cancellationToken);
        }
        catch (OperationCanceledException)
        {
            return new OpcodeUpdateResult(OpcodeUpdateStatus.Cancelled);
        }
        catch (UnauthorizedAccessException)
        {
            return Failed("PermissionDenied", "Access to the game client folder was denied.");
        }
        catch (IOException)
        {
            return Failed("PermissionDenied", "The game client files could not be read.");
        }

        if (!location.Succeeded || location.Value is null)
        {
            if (location.Error?.Code == "Cancelled")
                return new OpcodeUpdateResult(OpcodeUpdateStatus.Cancelled);
            return Failed(location.Error ?? new UpdateError("BadPath", "Could not inspect the game client folder."));
        }

        progress?.Report(new OpcodeUpdateProgress(
            OpcodeUpdateStage.DetectingVersion, "Detecting game client version…"));
        OperationResult<ClientVersionInfo> detection;
        try
        {
            detection = await _versionDetector.DetectAsync(location.Value, cancellationToken);
        }
        catch (OperationCanceledException)
        {
            return new OpcodeUpdateResult(OpcodeUpdateStatus.Cancelled);
        }
        catch (Exception exception) when (exception is UnauthorizedAccessException or SecurityException)
        {
            return Failed("PermissionDenied", "Access to the game client version files was denied.");
        }
        catch (IOException)
        {
            return Failed("PermissionDenied", "The game client version files could not be read.");
        }
        catch (System.Text.Json.JsonException)
        {
            return Failed("VersionParseFailure", "The game client version file could not be parsed.");
        }
        catch (Exception)
        {
            return Failed("VersionDetectionFailure", "Could not detect the game client version.");
        }
        if (!detection.Succeeded || detection.Value is null)
        {
            if (detection.Error?.Code == "Cancelled")
                return new OpcodeUpdateResult(OpcodeUpdateStatus.Cancelled);
            return Failed(detection.Error ?? new UpdateError("VersionDetectionFailure",
                "Could not detect the game client version."));
        }

        OpcodeSnapshot current;
        try
        {
            current = _currentSnapshot();
        }
        catch (Exception)
        {
            return Failed("OpcodeTableFailure", "The current opcode table could not be loaded.");
        }

        progress?.Report(new OpcodeUpdateProgress(
            OpcodeUpdateStage.ComparingVersions, "Comparing client versions…"));
        if (string.Equals(current.ClientVersion, detection.Value.Version, StringComparison.Ordinal))
        {
            // The layout file and the data catalogs are part of "up to date":
            // a client upgraded before they existed (or with lost files, or a
            // catalog refresh that failed or never ran)
            // must regenerate them instead of reporting up to date forever.
            var runtimeDataMissing = RuntimeDataMissing();
            if (request.CheckOnly || !runtimeDataMissing)
            {
                return new OpcodeUpdateResult(
                    OpcodeUpdateStatus.UpToDate,
                    detection.Value,
                    current.ClientVersion);
            }

            progress?.Report(new OpcodeUpdateProgress(
                OpcodeUpdateStage.NeedsUpdate,
                "Opcode table is current, but runtime data files are missing; regenerating them…"));
        }

        if (request.CheckOnly)
        {
            return new OpcodeUpdateResult(
                OpcodeUpdateStatus.OutOfDate,
                detection.Value,
                current.ClientVersion,
                Error: new UpdateError(
                    "OutOfDate",
                    $"Client {DisplayVersion(detection.Value.Version)} differs from the opcode table version."));
        }

        progress?.Report(new OpcodeUpdateProgress(
            OpcodeUpdateStage.NeedsUpdate,
            $"Client {DisplayVersion(detection.Value.Version)} differs from the current opcode version."));

        var extraction = await ExtractOpcodesAsync(
            location.Value,
            request.DumpCsPath,
            progress,
            cancellationToken);

        if (!extraction.Succeeded || extraction.Value is null)
        {
            if (extraction.Error?.Code == "Cancelled")
                return new OpcodeUpdateResult(
                    OpcodeUpdateStatus.Cancelled, detection.Value, current.ClientVersion);

            return Failed(
                extraction.Error ?? new UpdateError("ExtractionFailure", "Opcode extraction failed."),
                detection.Value,
                current.ClientVersion);
        }

        var validationError = ValidateExtractedTable(extraction.Value.Opcodes, current.Names.Count);
        if (validationError is not null)
            return Failed(validationError, detection.Value, current.ClientVersion);

        // Anything this client sends/waits for must still exist under the
        // same MsgType name, and the registered wire fields must not have
        // drifted — otherwise the game update would break the connection
        // structure silently. Refuse to install instead.
        var bindingProblems = ProtocolLayoutRegistry.ValidateBindings(extraction.Value.Opcodes);
        if (bindingProblems.Count > 0)
        {
            return Failed("ProtocolBindingMismatch",
                DescribeProblems("The new client changed opcodes this app depends on", bindingProblems),
                detection.Value, current.ClientVersion);
        }

        var layoutProblems = ProtocolLayoutRegistry.Validate(extraction.Value.Layout);
        if (layoutProblems.Count > 0)
        {
            return Failed("ProtocolLayoutMismatch",
                DescribeProblems("The new client changed wire fields this app depends on", layoutProblems),
                detection.Value, current.ClientVersion);
        }

        var changes = Compare(current.Names, extraction.Value.Opcodes);
        var added = changes.Count(change => change.PreviousName is null);
        var removed = changes.Count(change => change.CurrentName is null);
        var renamed = changes.Count(change =>
            change.PreviousName is not null &&
            change.CurrentName is not null &&
            !string.Equals(change.PreviousName, change.CurrentName, StringComparison.Ordinal));

        if (request.DryRun)
        {
            return new OpcodeUpdateResult(
                OpcodeUpdateStatus.Preview,
                detection.Value,
                current.ClientVersion,
                added,
                removed,
                renamed,
                changes,
                LayoutMessageCount: extraction.Value.Layout.Messages.Count,
                CatalogRefresh: "Catalog refresh skipped (dry run).");
        }

        progress?.Report(new OpcodeUpdateProgress(
            OpcodeUpdateStage.Writing, "Writing new opcode and protocol layout data…"));

        // Layout first: it is version-gated against the opcode table, so a
        // half-finished update leaves the old, consistent pair in charge.
        OperationResult<ProtocolLayoutWriteResult> layoutWrite;
        try
        {
            layoutWrite = await _layoutWriter.WriteAsync(
                ProtocolLayoutJsonWriter.LayoutPathFor(_destinationPath),
                detection.Value.Version,
                extraction.Value.Layout,
                cancellationToken);
        }
        catch (OperationCanceledException)
        {
            return new OpcodeUpdateResult(
                OpcodeUpdateStatus.Cancelled, detection.Value, current.ClientVersion);
        }
        catch (Exception exception) when (exception is UnauthorizedAccessException or SecurityException)
        {
            return Failed("PermissionDenied", "Permission was denied while writing the protocol layout data.",
                detection.Value, current.ClientVersion);
        }
        catch (Exception exception) when (exception is IOException or ArgumentException or NotSupportedException)
        {
            return Failed("WriteFailure", "Protocol layout data could not be written.",
                detection.Value, current.ClientVersion);
        }
        if (!layoutWrite.Succeeded || layoutWrite.Value is null)
        {
            return Failed(
                layoutWrite.Error ?? new UpdateError("WriteFailure", "Protocol layout data could not be written."),
                detection.Value, current.ClientVersion);
        }

        OperationResult<OpcodeWriteResult> write;
        try
        {
            write = await _writer.WriteAsync(
                _destinationPath,
                detection.Value.Version,
                extraction.Value.Opcodes,
                cancellationToken);
        }
        catch (OperationCanceledException)
        {
            return new OpcodeUpdateResult(
                OpcodeUpdateStatus.Cancelled, detection.Value, current.ClientVersion);
        }
        catch (Exception exception) when (exception is UnauthorizedAccessException or SecurityException)
        {
            return Failed("PermissionDenied", "Permission was denied while writing the opcode data.",
                detection.Value, current.ClientVersion);
        }
        catch (Exception exception) when (exception is IOException or ArgumentException or NotSupportedException)
        {
            return Failed("WriteFailure", "Opcode data could not be written.",
                detection.Value, current.ClientVersion);
        }
        if (!write.Succeeded || write.Value is null)
        {
            return Failed(
                write.Error ?? new UpdateError("WriteFailure", "Opcode data could not be written."),
                detection.Value,
                current.ClientVersion);
        }

        string catalogRefresh;
        try
        {
            catalogRefresh = await RefreshCatalogsAsync(location.Value, progress, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // The opcode and layout tables are already written at this point;
            // cancellation only stops the best-effort catalog refresh.
            return new OpcodeUpdateResult(
                OpcodeUpdateStatus.Cancelled, detection.Value, current.ClientVersion);
        }

        return new OpcodeUpdateResult(
            OpcodeUpdateStatus.Updated,
            detection.Value,
            current.ClientVersion,
            added,
            removed,
            renamed,
            changes,
            write.Value.BackupPath,
            LayoutMessageCount: extraction.Value.Layout.Messages.Count,
            LayoutBackupPath: layoutWrite.Value.BackupPath,
            CatalogRefresh: catalogRefresh);
    }

    private static string DescribeProblems(string heading, List<string> problems)
    {
        var shown = problems.Take(5);
        var text = heading + ": " + string.Join(" ", shown);
        if (problems.Count > shown.Count())
            text += $" (+{problems.Count - shown.Count()} more)";
        return text;
    }

    private static UpdateError? ValidateExtractedTable(
        IReadOnlyDictionary<int, string> opcodes, int currentCount = 0)
    {
        if (opcodes.Count == 0)
            return new UpdateError("ParseFailure", "The parsed MsgType table contains no opcodes.");

        if (opcodes.Any(pair => pair.Key is < 0 or > ushort.MaxValue ||
                                string.IsNullOrWhiteSpace(pair.Value)))
        {
            return new UpdateError("ParseFailure", "The parsed MsgType table contains invalid opcode entries.");
        }

        if (opcodes.Values.Distinct(StringComparer.Ordinal).Count() != opcodes.Count)
        {
            return new UpdateError("ParseFailure", "The parsed MsgType table contains duplicate opcode names.");
        }

        // A supplied dump is labelled with the detected game version without
        // any way to verify the two belong together; refuse implausibly
        // shrunken tables (a stale/wrong-game dump) instead of installing them.
        if (currentCount >= 100 && opcodes.Count < currentCount / 2)
        {
            return new UpdateError("ImplausibleOpcodeTable",
                $"The extracted table has only {opcodes.Count} opcodes against {currentCount} in the current table; refusing to install it.");
        }

        return null;
    }

    private async Task<OperationResult<ExtractedBundle>> ExtractOpcodesAsync(
        GameClientArtifacts client,
        string? dumpCsPath,
        IProgress<OpcodeUpdateProgress>? progress,
        CancellationToken cancellationToken)
    {
        Il2CppDumpWorkspace? workspace = null;
        var result = OperationResult<ExtractedBundle>.Failure(
            "ExtractionFailure", "Opcode extraction failed.");
        UpdateError? failure = null;

        try
        {
            if (string.IsNullOrWhiteSpace(dumpCsPath))
            {
                progress?.Report(new OpcodeUpdateProgress(
                    OpcodeUpdateStage.Dumping,
                    "Dumping IL2CPP (this may take 1–2 minutes)…"));
                var generated = await _dumperRunner.GenerateDumpAsync(
                    client, progress, cancellationToken);
                if (!generated.Succeeded || generated.Value is null)
                {
                    failure = generated.Error ??
                        new UpdateError("DumperFailure", "Il2CppDumper could not process this game client.");
                }
                else
                {
                    workspace = generated.Value;
                    dumpCsPath = workspace.DumpCsPath;
                }
            }

            if (failure is null && string.IsNullOrWhiteSpace(dumpCsPath))
            {
                failure = new UpdateError("BadDumpPath", "The dump.cs path is not configured.");
            }
            else if (failure is null && !File.Exists(dumpCsPath))
            {
                failure = new UpdateError(
                    "DumpFileNotFound", "The selected dump.cs file does not exist or cannot be accessed.");
            }

            if (failure is null)
            {
                progress?.Report(new OpcodeUpdateProgress(
                    OpcodeUpdateStage.Extracting, "Extracting opcodes and protocol layout…"));
                var opcodes = await _opcodeSource.ExtractAsync(dumpCsPath!, cancellationToken);
                if (!opcodes.Succeeded || opcodes.Value is null)
                {
                    failure = opcodes.Error ?? new UpdateError("ExtractionFailure", "Opcode extraction failed.");
                }
                else
                {
                    // Same dump, second pass: field layout + enums. Must run
                    // before the workspace cleanup in finally deletes dump.cs.
                    var layout = await _layoutSource.ExtractAsync(dumpCsPath!, cancellationToken);
                    if (!layout.Succeeded || layout.Value is null)
                    {
                        failure = layout.Error ?? new UpdateError("ExtractionFailure", "Protocol layout extraction failed.");
                    }
                    else
                    {
                        result = OperationResult<ExtractedBundle>.Success(
                            new ExtractedBundle(opcodes.Value, layout.Value));
                    }
                }
            }
        }
        catch (OperationCanceledException)
        {
            failure = new UpdateError("Cancelled", "The opcode update was cancelled.");
        }
        catch (NotImplementedException)
        {
            failure = new UpdateError("ExtractionNotImplemented", "Opcode extraction is not available.");
        }
        catch (UnauthorizedAccessException)
        {
            failure = new UpdateError("PermissionDenied", "Access to the dump.cs file was denied.");
        }
        catch (IOException)
        {
            failure = new UpdateError("DumpReadFailure", "The dump.cs file could not be read.");
        }
        catch (Exception)
        {
            failure = new UpdateError("ExtractionFailure", "Opcode extraction failed.");
        }
        finally
        {
            if (workspace is not null)
            {
                // A cleanup failure must never mask a successful extraction
                // (or the real failure/cancellation cause): only surface it
                // when nothing else went wrong, otherwise just note it.
                try
                {
                    var cleanup = _dumperRunner.CleanupDump(workspace);
                    if (!cleanup.Succeeded)
                    {
                        if (failure is null && !result.Succeeded)
                        {
                            failure = cleanup.Error ?? new UpdateError(
                                "TempCleanupFailure", "Temporary dumper files could not be removed.");
                        }
                        else
                        {
                            progress?.Report(new OpcodeUpdateProgress(
                                OpcodeUpdateStage.Extracting,
                                "Temporary dumper files could not be removed; they will be cleaned up later."));
                        }
                    }
                }
                catch (Exception exception) when (exception is IOException or
                                                  UnauthorizedAccessException or
                                                  SecurityException)
                {
                    if (failure is null && !result.Succeeded)
                    {
                        failure = new UpdateError(
                            "TempCleanupFailure", "Temporary dumper files could not be removed.");
                    }
                }
            }
        }

        return failure is null
            ? result
            : OperationResult<ExtractedBundle>.Failure(failure.Code, failure.Message);
    }

    /// <summary>The data catalogs refreshed from the game client bundles by
    /// the in-process C# extractors (<see cref="CatalogExtractors"/>).
    /// Output names are the runtime files the loaders in the app read first,
    /// in the same folder as <c>opcodes.json</c>.</summary>
    private static readonly (string Label, string OutputName, Func<string, string, string> Extract)[] CatalogJobs =
    [
        ("edge servers", "edge_servers.json", CatalogExtractors.ExtractEdgeServers),
        ("buff catalog", "buff_catalog.json", CatalogExtractors.ExtractBuffCatalog),
        ("item catalog", "item_catalog.json", CatalogExtractors.ExtractItemCatalog),
        ("city growth catalog", "city_growth_catalog.json", CatalogExtractors.ExtractCityGrowthCatalog),
        ("city buildings", "city_buildings.json", CatalogExtractors.ExtractCityBuildings),
        ("personal science catalog", "science_catalog.json", CatalogExtractors.ExtractScienceCatalog),
        ("alliance technology catalog", "alliance_tech_catalog.json", CatalogExtractors.ExtractAllianceTechCatalog),
        ("farm catalog", "farm_catalog.json", CatalogExtractors.ExtractFarmCatalog),
        ("trading-post levels", "trading_post_levels.json", CatalogExtractors.ExtractTradingPostLevels),
        ("name book", "name_book.json", CatalogExtractors.ExtractNameBook),
        ("bounty catalog", "bounty_catalog.json", CatalogExtractors.ExtractBountyCatalog)
    ];

    /// <summary>True when the protocol layout or any catalog file is missing
    /// next to the opcode table, so an otherwise up-to-date client must be
    /// regenerated instead of being reported current forever.</summary>
    private bool RuntimeDataMissing()
    {
        if (!File.Exists(ProtocolLayoutJsonWriter.LayoutPathFor(_destinationPath)))
            return true;

        var outputDirectory = Path.GetDirectoryName(_destinationPath);
        if (string.IsNullOrEmpty(outputDirectory))
            return false;

        return CatalogJobs.Any(job => !File.Exists(Path.Combine(outputDirectory, job.OutputName)));
    }

    /// <summary>
    /// Best-effort refresh of the data tables (edge routing, buffs, items,
    /// city growth, alliance tech, farm tables, trading-post levels, name
    /// book, bounty parameters) from the installed game client, written to
    /// the same runtime folder as the opcode/layout files. Extraction runs
    /// in-process (AssetsTools.NET via <see cref="CatalogExtractors"/>): no
    /// Python and no loose files needed. A failing catalog reports itself
    /// instead of failing the (already written) opcode update — the embedded
    /// copies keep working until the next successful refresh.
    /// </summary>
    private Task<string> RefreshCatalogsAsync(
        GameClientArtifacts client,
        IProgress<OpcodeUpdateProgress>? progress,
        CancellationToken cancellationToken)
    {
        var bundleDirectory = Path.Combine(client.DataDirectory, "StreamingAssets", "ab");
        if (!Directory.Exists(bundleDirectory))
        {
            return Task.FromResult(
                "Catalog refresh skipped: StreamingAssets/ab was not found in the game client.");
        }

        var outputDirectory = Path.GetDirectoryName(_destinationPath);
        if (string.IsNullOrEmpty(outputDirectory))
        {
            return Task.FromResult(
                "Catalog refresh skipped: the runtime data folder is not configured.");
        }

        var notes = new List<string>();
        foreach (var (label, outputName, extract) in CatalogJobs)
        {
            cancellationToken.ThrowIfCancellationRequested();

            progress?.Report(new OpcodeUpdateProgress(
                OpcodeUpdateStage.Writing, $"Refreshing {label} from the game client…"));
            var output = Path.Combine(outputDirectory, outputName);
            try
            {
                var summary = extract(bundleDirectory, output);
                notes.Add($"{label} ok ({summary})");
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception exception)
            {
                var detail = SingleLineDetail(exception);
                notes.Add($"{label} failed ({detail})");
            }
        }

        return Task.FromResult("Catalogs: " + string.Join("; ", notes) + ".");
    }

    private static string SingleLineDetail(Exception exception)
    {
        var detail = exception.Message.Replace('\r', ' ').Replace('\n', ' ').Trim();
        return detail.Length > 160 ? detail[..160] + "…" : detail;
    }

    private static List<OpcodeChange> Compare(
        IReadOnlyDictionary<int, string> previous,
        IReadOnlyDictionary<int, string> current)
    {
        var changes = new List<OpcodeChange>();
        foreach (var id in previous.Keys.Union(current.Keys).Order())
        {
            previous.TryGetValue(id, out var previousName);
            current.TryGetValue(id, out var currentName);
            if (!string.Equals(previousName, currentName, StringComparison.Ordinal))
                changes.Add(new OpcodeChange(id, previousName, currentName));
        }

        return changes;
    }

    private static string DisplayVersion(string version) =>
        version.StartsWith("fingerprint:", StringComparison.Ordinal)
            ? $"fingerprint {version["fingerprint:".Length..]}"
            : $"v{version}";

    private static OpcodeUpdateResult Failed(
        string code,
        string message,
        ClientVersionInfo? client = null,
        string? currentVersion = null) =>
        Failed(new UpdateError(code, message), client, currentVersion);

    private static OpcodeUpdateResult Failed(
        UpdateError error,
        ClientVersionInfo? client = null,
        string? currentVersion = null) =>
        new(OpcodeUpdateStatus.Failed, client, currentVersion, Error: error);
}
