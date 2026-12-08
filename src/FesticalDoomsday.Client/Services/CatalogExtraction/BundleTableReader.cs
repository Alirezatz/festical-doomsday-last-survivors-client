using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using AssetsTools.NET;
using AssetsTools.NET.Extra;

namespace FesticalDoomsday.Client.Services;

/// <summary>
/// Reads UnityPy-style config tables out of the game's asset bundles using
/// AssetsTools.NET: locates the one bundle matching a glob pattern, loads its
/// MonoBehaviour assets, and materialises the first one's <c>Data</c> array
/// into plain dictionaries — the same shape the previous Python extractors
/// consumed, so the ported extractors validate and emit exactly the same
/// catalogs. No Python, no loose scripts: everything runs in-process.
/// </summary>
internal static class BundleTableReader
{
    /// <summary>Find the single bundle file under <paramref name="root"/>
    /// matching <paramref name="pattern"/> (supporting <c>*</c>, <c>?</c> and
    /// <c>[...]</c> ranges). Throws unless exactly one file matches.</summary>
    public static string OneBundle(string root, string pattern)
    {
        if (!Directory.Exists(root))
            throw new DirectoryNotFoundException($"Game asset-bundle directory not found: {root}");

        var matches = Directory.EnumerateFiles(root)
            .Where(path => GlobMatch(Path.GetFileName(path), pattern))
            .OrderBy(path => path, StringComparer.Ordinal)
            .ToList();
        if (matches.Count != 1)
        {
            throw new InvalidOperationException(
                $"Expected one bundle matching '{pattern}', found {matches.Count}.");
        }

        return matches[0];
    }

    internal static bool GlobMatch(string name, string pattern)
    {
        var regex = new StringBuilder("^");
        for (var i = 0; i < pattern.Length; i++)
        {
            var c = pattern[i];
            switch (c)
            {
                case '*':
                    regex.Append(".*");
                    break;
                case '?':
                    regex.Append('.');
                    break;
                case '[':
                    var end = pattern.IndexOf(']', i + 1);
                    if (end < 0)
                    {
                        regex.Append(Regex.Escape("["));
                    }
                    else
                    {
                        regex.Append(pattern.AsSpan(i, end - i + 1));
                        i = end;
                    }

                    break;
                default:
                    regex.Append(Regex.Escape(c.ToString()));
                    break;
            }
        }

        regex.Append('$');
        return Regex.IsMatch(name, regex.ToString(), RegexOptions.IgnoreCase);
    }

    /// <summary>
    /// Materialise the first MonoBehaviour in the bundle that carries a
    /// <c>Data</c> array field, as a list of row dictionaries (the rows the
    /// Python extractors saw as typed objects). Throws when no such asset
    /// exists, mirroring the Python "No data table found" failure.
    /// </summary>
    public static List<Dictionary<string, object?>> TableRows(string bundlePath)
    {
        foreach (var root in MonoBehaviourRoots(bundlePath))
        {
            if (!root.TryGetValue("Data", out var data))
                continue;

            List<object?> rows;
            try
            {
                rows = AsList(data);
            }
            catch (InvalidOperationException)
            {
                continue;
            }

            return rows
                .Select(row => row as Dictionary<string, object?>
                    ?? throw new InvalidOperationException(
                        $"Unexpected data row shape in {Path.GetFileName(bundlePath)}: rows must be objects."))
                .ToList();
        }

        throw new InvalidOperationException($"No data table found in {Path.GetFileName(bundlePath)}.");
    }

    /// <summary>
    /// Materialise every MonoBehaviour root in the bundle (used for the
    /// pooled string table, whose shape is not a plain <c>Data</c> array).
    /// Assets whose typetree cannot be read are skipped, as UnityPy would
    /// surface them without the fields the extractors need anyway.
    /// </summary>
    public static List<Dictionary<string, object?>> MonoBehaviourRoots(string bundlePath)
    {
        var manager = new AssetsManager();
        try
        {
            var roots = new List<Dictionary<string, object?>>();
            foreach (var assetsFile in LoadAssetsFiles(manager, bundlePath))
            {
                foreach (var info in assetsFile.file.AssetInfos)
                {
                    if (info.TypeId != (int)AssetClassID.MonoBehaviour)
                        continue;

                    AssetTypeValueField baseField;
                    Dictionary<string, object?>? root;
                    try
                    {
                        baseField = manager.GetBaseField(assetsFile, info, AssetReadFlags.None);
                        root = Materialize(baseField) as Dictionary<string, object?>;
                    }
                    catch (Exception)
                    {
                        continue;
                    }

                    if (root is not null)
                        roots.Add(root);
                }
            }

            return roots;
        }
        finally
        {
            try { manager.UnloadAll(true); }
            catch (Exception) { /* best-effort cleanup */ }
        }
    }

    private static List<AssetsFileInstance> LoadAssetsFiles(AssetsManager manager, string bundlePath)
    {
        try
        {
            var bundle = manager.LoadBundleFile(bundlePath, true);
            var files = new List<AssetsFileInstance>();
            var names = bundle.file.GetAllFileNames();
            for (var i = 0; i < names.Count; i++)
            {
                if (!bundle.file.IsAssetsFile(i))
                    continue;
                files.Add(manager.LoadAssetsFileFromBundle(bundle, i, false));
            }

            return files;
        }
        catch (Exception)
        {
            // Not a bundle container: fall back to a plain serialized file.
            return [manager.LoadAssetsFile(bundlePath, true)];
        }
    }

    /// <summary>
    /// Convert an AssetsTools value-field tree into plain objects:
    /// numbers -> long/ulong, strings -> string, bools -> bool, arrays ->
    /// <c>List&lt;object?&gt;</c>, structs -> <c>Dictionary&lt;string, object?&gt;</c>.
    /// </summary>
    internal static object? Materialize(AssetTypeValueField field)
    {
        return field.Value?.ValueType switch
        {
            AssetValueType.Array => field.Children.Select(Materialize).ToList(),
            AssetValueType.String => field.AsString,
            AssetValueType.Bool => field.AsBool,
            AssetValueType.Int8 or AssetValueType.Int16 or AssetValueType.Int32 or AssetValueType.Int64
                => field.AsLong,
            AssetValueType.UInt8 or AssetValueType.UInt16 or AssetValueType.UInt32 or AssetValueType.UInt64
                => field.AsULong,
            AssetValueType.Float or AssetValueType.Double => field.AsDouble,
            _ => field.Children.GroupBy(child => child.FieldName)
                .ToDictionary(group => group.Key, group => Materialize(group.First())),
        };
    }

    /// <summary>
    /// View a materialised value as a list, unwrapping the single-field
    /// array wrappers the game's typetrees use (<c>{"Array": [...]}</c> /
    /// <c>{"Data": [...]}</c> structs — the equivalent of the Python
    /// extractors' <c>plain()</c> unwrapping). Null reads as an empty list.
    /// </summary>
    public static List<object?> AsList(object? value)
    {
        return value switch
        {
            List<object?> list => list,
            Dictionary<string, object?> dict when dict.Count == 1 && dict.TryGetValue("Array", out var array)
                => AsList(array),
            Dictionary<string, object?> dict when dict.Count == 1 && dict.TryGetValue("Data", out var data)
                => AsList(data),
            null => [],
            _ => throw new InvalidOperationException(
                $"Expected a list value but found {value.GetType().Name}.")
        };
    }

    public static void RequireFields(
        IReadOnlyDictionary<string, object?> row, string label, params string[] fields)
    {
        var missing = fields.Where(field => !row.ContainsKey(field)).ToList();
        if (missing.Count > 0)
        {
            throw new InvalidOperationException(
                $"Unexpected {label} row shape; missing fields: [{string.Join(", ", missing.Select(field => $"'{field}'"))}].");
        }
    }

    public static long GetInt(IReadOnlyDictionary<string, object?> row, string field)
    {
        if (!row.TryGetValue(field, out var value))
        {
            throw new InvalidOperationException(
                $"Unexpected row shape; missing field '{field}'.");
        }

        return ToInt64(value);
    }

    public static string? GetString(IReadOnlyDictionary<string, object?> row, string field)
    {
        if (!row.TryGetValue(field, out var value) || value is null)
            return null;
        return value as string ?? Convert.ToString(value, System.Globalization.CultureInfo.InvariantCulture);
    }

    public static List<long> GetIntList(IReadOnlyDictionary<string, object?> row, string field)
    {
        if (!row.TryGetValue(field, out var value))
            return [];
        return AsList(value).Select(ToInt64).ToList();
    }

    public static List<string?> GetStringList(IReadOnlyDictionary<string, object?> row, string field)
    {
        if (!row.TryGetValue(field, out var value))
            return [];
        return AsList(value).Select(item => item as string).ToList();
    }

    /// <summary>Convert a materialised primitive to Int64 the way Python's
    /// <c>int()</c> did (bools as 1/0, floats truncated).</summary>
    public static long ToInt64(object? value) => value switch
    {
        null => throw new InvalidOperationException("Expected an integer value but found null."),
        long l => l,
        ulong u => checked((long)u),
        int i => i,
        uint u => u,
        bool b => b ? 1L : 0L,
        double d => (long)d,
        string s => long.Parse(s, System.Globalization.CultureInfo.InvariantCulture),
        _ => Convert.ToInt64(value, System.Globalization.CultureInfo.InvariantCulture),
    };

    public static string Sha256Hex(string path)
    {
        using var stream = File.OpenRead(path);
        using var sha = SHA256.Create();
        return Convert.ToHexString(sha.ComputeHash(stream)).ToLowerInvariant();
    }

    /// <summary>Write a JSON payload atomically (temp file + replace, fsynced),
    /// compact UTF-8 with a trailing newline — the format the Python
    /// extractors wrote, so runtime loaders see identical files.</summary>
    public static void WriteJsonAtomic(string outputPath, JsonNode payload)
    {
        var fullPath = Path.GetFullPath(outputPath);
        var directory = Path.GetDirectoryName(fullPath)
            ?? throw new InvalidOperationException("Output path has no directory.");
        Directory.CreateDirectory(directory);

        var options = new JsonSerializerOptions
        {
            Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
        };
        var json = payload.ToJsonString(options) + "\n";
        var bytes = Encoding.UTF8.GetBytes(json);

        var temporary = Path.Combine(directory, $".{Path.GetFileName(fullPath)}.{Guid.NewGuid():N}.tmp");
        try
        {
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                stream.Write(bytes, 0, bytes.Length);
                stream.Flush(flushToDisk: true);
            }

            File.Move(temporary, fullPath, overwrite: true);
        }
        catch
        {
            try { if (File.Exists(temporary)) File.Delete(temporary); }
            catch (Exception) { /* best-effort cleanup */ }
            throw;
        }
    }
}
