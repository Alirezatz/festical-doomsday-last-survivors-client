namespace FesticalDoomsday.Client.Updates;

public sealed class GameClientLocator : IGameClientLocator
{
    public Task<OperationResult<GameClientArtifacts>> LocateAsync(
        string gameFolderPath,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(gameFolderPath))
        {
            return Task.FromResult(OperationResult<GameClientArtifacts>.Failure(
                "BadPath", "Enter the game client folder path."));
        }

        string gameDirectory;
        try
        {
            gameDirectory = Path.GetFullPath(gameFolderPath);
        }
        catch (Exception exception) when (exception is ArgumentException or
                                          NotSupportedException or
                                          PathTooLongException)
        {
            return Task.FromResult(OperationResult<GameClientArtifacts>.Failure(
                "BadPath", "The game client folder path is not valid."));
        }

        if (!Directory.Exists(gameDirectory))
        {
            try
            {
                if ((File.GetAttributes(gameDirectory) & FileAttributes.Directory) == 0)
                {
                    return Task.FromResult(OperationResult<GameClientArtifacts>.Failure(
                        "BadPath", "The selected path is not a folder."));
                }
            }
            catch (UnauthorizedAccessException)
            {
                return Task.FromResult(OperationResult<GameClientArtifacts>.Failure(
                    "PermissionDenied", "Access to the game client folder was denied."));
            }
            catch (Exception exception) when (exception is FileNotFoundException or DirectoryNotFoundException)
            {
                return Task.FromResult(OperationResult<GameClientArtifacts>.Failure(
                    "BadPath", "The game client folder does not exist."));
            }
            catch (IOException)
            {
                return Task.FromResult(OperationResult<GameClientArtifacts>.Failure(
                    "PermissionDenied", "The game client folder could not be read."));
            }
        }

        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            // The IL2CPP library name/layout differs per OS: .dll on Windows,
            // .so on Linux, .dylib inside the .app bundle on macOS.
            var searchRoots = new List<string> { gameDirectory };
            var isAppBundle = gameDirectory.EndsWith(".app", StringComparison.OrdinalIgnoreCase);
            // Selecting the bundle's inner "Contents" folder directly is the
            // same layout: its "Data" directory holds the metadata.
            var folderName = Path.GetFileName(gameDirectory.TrimEnd(
                Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
            var isContentsFolder = string.Equals(folderName, "Contents", StringComparison.OrdinalIgnoreCase);
            if (isAppBundle)
                searchRoots.Add(Path.Combine(gameDirectory, "Contents"));
            string[] assemblyNames = OperatingSystem.IsWindows()
                ? new[] { "GameAssembly.dll" }
                : OperatingSystem.IsLinux()
                    ? new[] { "GameAssembly.so", "GameAssembly.dll" }
                    : new[] { "GameAssembly.dylib", "GameAssembly.so", "GameAssembly.dll" };
            var gameAssemblyPath = searchRoots
                .SelectMany(root => assemblyNames.Select(name => Path.Combine(root, name)))
                .FirstOrDefault(File.Exists);
            if (gameAssemblyPath is null)
            {
                return Task.FromResult(OperationResult<GameClientArtifacts>.Failure(
                    "UnsupportedClientLayout",
                    $"Could not find {assemblyNames[0]} in the selected folder."));
            }

            var nameComparer = OperatingSystem.IsWindows() || OperatingSystem.IsMacOS()
                ? StringComparison.OrdinalIgnoreCase
                : StringComparison.Ordinal;
            var distinctComparer = OperatingSystem.IsWindows() || OperatingSystem.IsMacOS()
                ? StringComparer.OrdinalIgnoreCase
                : StringComparer.Ordinal;
            var expectedNames = new HashSet<string>( OperatingSystem.IsWindows() || OperatingSystem.IsMacOS()
                ? StringComparer.OrdinalIgnoreCase
                : StringComparer.Ordinal);
            foreach (var root in searchRoots)
            {
                var rootName = Path.GetFileName(root.TrimEnd(
                    Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
                expectedNames.Add(rootName + "_Data");
                if ((isAppBundle || isContentsFolder) &&
                    root.EndsWith("Contents", StringComparison.OrdinalIgnoreCase))
                    expectedNames.Add("Data");
            }

            var candidateDataDirectories = searchRoots
                .Where(Directory.Exists)
                .SelectMany(root => Directory.GetDirectories(root))
                .Where(path => Path.GetFileName(path).EndsWith("_Data", nameComparer) ||
                               expectedNames.Contains(Path.GetFileName(path)))
                .Where(path => File.Exists(Path.Combine(path, "il2cpp_data", "Metadata", "global-metadata.dat")))
                .Distinct(distinctComparer)
                .ToArray();

            if (candidateDataDirectories.Length == 0)
            {
                return Task.FromResult(OperationResult<GameClientArtifacts>.Failure(
                    "MissingMetadata",
                    "Could not find <client>_Data/il2cpp_data/Metadata/global-metadata.dat."));
            }

            // An exact "<folder>_Data" (or macOS "Data") match wins outright;
            // only otherwise is more than one candidate ambiguous.
            var exact = candidateDataDirectories
                .Where(path => expectedNames.Contains(Path.GetFileName(path)))
                .ToArray();
            if (exact.Length == 0 && candidateDataDirectories.Length > 1)
            {
                return Task.FromResult(OperationResult<GameClientArtifacts>.Failure(
                    "UnsupportedClientLayout",
                    "More than one IL2CPP metadata directory was found; the client layout is ambiguous."));
            }

            var dataDirectory = exact.Length > 0 ? exact[0] : candidateDataDirectories[0];
            var metadataPath = Path.Combine(dataDirectory, "il2cpp_data", "Metadata", "global-metadata.dat");
            var versionSourcePaths = new[]
                {
                    Path.Combine(gameDirectory, "version.json"),
                    Path.Combine(dataDirectory, "version.json"),
                    Path.Combine(dataDirectory, "app.info"),
                    Path.Combine(dataDirectory, "globalgamemanagers")
                }
                .Where(File.Exists)
                .ToArray();

            using (File.Open(gameAssemblyPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            using (File.Open(metadataPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            {
            }

            return Task.FromResult(OperationResult<GameClientArtifacts>.Success(
                new GameClientArtifacts(
                    gameDirectory,
                    gameAssemblyPath,
                    metadataPath,
                    dataDirectory,
                    versionSourcePaths)));
        }
        catch (UnauthorizedAccessException)
        {
            return Task.FromResult(OperationResult<GameClientArtifacts>.Failure(
                "PermissionDenied", "Access to the game client files was denied."));
        }
        catch (IOException)
        {
            return Task.FromResult(OperationResult<GameClientArtifacts>.Failure(
                "PermissionDenied", "The game client files could not be read."));
        }
        catch (OperationCanceledException)
        {
            return Task.FromResult(OperationResult<GameClientArtifacts>.Failure(
                "Cancelled", "Game client validation was cancelled."));
        }
    }
}
