using System.Globalization;
using System.Security;
using System.Text;
using System.Text.RegularExpressions;

namespace FesticalDoomsday.Client.Updates;

/// <summary>
/// Extracts the protobuf field layout (<c>XxxFieldNumber</c> constants) of
/// every <c>Protomsg</c> message class and the values of the enums this
/// client depends on, from an Il2CppDumper <c>dump.cs</c>. This is the same
/// dump the opcode table comes from, so one game update refreshes the wire
/// layout (connection/login first of all) together with the opcodes.
/// The parser fails loudly when a required connection message is missing
/// instead of emitting a partial layout the runtime would trust.
/// </summary>
public sealed class Il2CppDumperLayoutSource : IProtocolLayoutSource
{
    private static readonly Regex NamespaceDeclaration = new(
        @"^\s*// Namespace:\s*(.*?)\s*$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex ClassDeclaration = new(
        @"^\s*public\s+(?:sealed\s+|abstract\s+)?class\s+(?<name>[A-Za-z_][A-Za-z0-9_]*)(?=[\s:{]|$)",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex FieldNumberDeclaration = new(
        @"^\s*public\s+const\s+int\s+(?<name>[A-Za-z_][A-Za-z0-9_]*)FieldNumber\s*=\s*(?<value>-?[0-9]+)\s*;\s*(?://.*)?$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex EnumDeclaration = new(
        @"^\s*public\s+enum\s+(?<name>[A-Za-z_][A-Za-z0-9_]*)(?=[\s:{]|$)",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex EnumValueDeclaration = new(
        @"^\s*public\s+const\s+[A-Za-z_][A-Za-z0-9_.]*\s+(?<name>[A-Za-z_][A-Za-z0-9_]*)\s*=\s*(?<value>-?(?:0[xX][0-9A-Fa-f]+|[0-9]+))\s*;\s*(?://.*)?$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    /// <summary>Namespaces whose enums are captured for layout validation.</summary>
    private static readonly HashSet<string> EnumNamespaces = new(StringComparer.Ordinal)
    {
        "Protomsg",
        "IGG.Game.Data.Cache.Bag"
    };

    public async Task<OperationResult<ProtocolLayoutSnapshot>> ExtractAsync(
        string dumpCsPath,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(dumpCsPath))
        {
            return Failure("BadDumpPath", "Select an Il2CppDumper dump.cs file.");
        }

        string path;
        try
        {
            path = Path.GetFullPath(dumpCsPath);
        }
        catch (Exception exception) when (exception is ArgumentException or
                                          NotSupportedException or
                                          PathTooLongException)
        {
            return Failure("BadDumpPath", "The selected dump.cs path is not valid.");
        }

        try
        {
            await using var stream = new FileStream(
                path,
                FileMode.Open,
                FileAccess.Read,
                FileShare.Read,
                bufferSize: 64 * 1024,
                FileOptions.Asynchronous | FileOptions.SequentialScan);
            using var reader = new StreamReader(
                stream,
                new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true),
                detectEncodingFromByteOrderMarks: true,
                bufferSize: 64 * 1024,
                leaveOpen: false);

            return await ParseAsync(reader, cancellationToken);
        }
        catch (FileNotFoundException)
        {
            return Failure("DumpFileNotFound", "The selected dump.cs file could not be found.");
        }
        catch (DirectoryNotFoundException)
        {
            return Failure("DumpFileNotFound", "The selected dump.cs file could not be found.");
        }
        catch (PathTooLongException)
        {
            return Failure("BadDumpPath", "The selected dump.cs path is not valid.");
        }
        catch (UnauthorizedAccessException)
        {
            return Failure("PermissionDenied", "Access to the dump.cs file was denied.");
        }
        catch (SecurityException)
        {
            return Failure("PermissionDenied", "Access to the dump.cs file was denied.");
        }
        catch (DecoderFallbackException)
        {
            return Failure("DumpEncodingFailure", "The dump.cs file is not valid UTF-8 text.");
        }
        catch (IOException)
        {
            return Failure("DumpReadFailure", "The dump.cs file could not be read.");
        }
        catch (OperationCanceledException)
        {
            return Failure("Cancelled", "Protocol layout extraction was cancelled.");
        }
        catch (Exception exception) when (exception is ArgumentException or NotSupportedException)
        {
            return Failure("BadDumpPath", "The selected dump.cs path is not valid.");
        }
    }

    private static async Task<OperationResult<ProtocolLayoutSnapshot>> ParseAsync(
        StreamReader reader,
        CancellationToken cancellationToken)
    {
        var messages = new Dictionary<string, Dictionary<string, int>>(StringComparer.Ordinal);
        var enums = new Dictionary<string, Dictionary<string, int>>(StringComparer.Ordinal);
        string? currentNamespace = null;
        Dictionary<string, int>? currentMessage = null;
        Dictionary<string, int>? currentEnum = null;

        while (await reader.ReadLineAsync(cancellationToken) is { } line)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var namespaceMatch = NamespaceDeclaration.Match(line);
            if (namespaceMatch.Success)
            {
                currentNamespace = namespaceMatch.Groups[1].Value;
                currentMessage = null;
                currentEnum = null;
                continue;
            }

            if (currentEnum is not null)
            {
                if (line.Trim() == "}")
                {
                    currentEnum = null;
                    continue;
                }

                var valueMatch = EnumValueDeclaration.Match(line);
                if (valueMatch.Success &&
                    TryParseValue(valueMatch.Groups["value"].Value, out var enumValue))
                {
                    var member = valueMatch.Groups["name"].Value;
                    if (currentEnum.TryGetValue(member, out var existingMember) &&
                        existingMember != enumValue)
                    {
                        return Failure(
                            "LayoutExtractionFailure",
                            $"The dump.cs contains conflicting values for enum member {member}.");
                    }

                    currentEnum.TryAdd(member, enumValue);
                }

                continue;
            }

            var enumMatch = EnumDeclaration.Match(line);
            if (enumMatch.Success &&
                currentNamespace is not null && EnumNamespaces.Contains(currentNamespace))
            {
                var key = currentNamespace + "." + enumMatch.Groups["name"].Value;
                if (!enums.TryGetValue(key, out currentEnum))
                {
                    currentEnum = new Dictionary<string, int>(StringComparer.Ordinal);
                    enums[key] = currentEnum;
                }

                currentMessage = null;
                continue;
            }

            if (string.Equals(currentNamespace, "Protomsg", StringComparison.Ordinal))
            {
                var classMatch = ClassDeclaration.Match(line);
                if (classMatch.Success)
                {
                    var name = classMatch.Groups["name"].Value;
                    if (!messages.TryGetValue(name, out currentMessage))
                    {
                        currentMessage = new Dictionary<string, int>(StringComparer.Ordinal);
                        messages[name] = currentMessage;
                    }

                    continue;
                }

                if (currentMessage is not null)
                {
                    var fieldMatch = FieldNumberDeclaration.Match(line);
                    if (fieldMatch.Success &&
                        int.TryParse(fieldMatch.Groups["value"].Value,
                            NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var number) &&
                        number > 0)
                    {
                        var fieldName = fieldMatch.Groups["name"].Value;
                        if (currentMessage.TryGetValue(fieldName, out var existingNumber) &&
                            existingNumber != number)
                        {
                            return Failure(
                                "LayoutExtractionFailure",
                                $"The dump.cs contains conflicting field numbers for {fieldName}.");
                        }

                        currentMessage.TryAdd(fieldName, number);
                    }
                }
            }
        }

        if (currentEnum is not null)
        {
            return Failure(
                "LayoutExtractionFailure",
                "The dump.cs ends inside an enum declaration; the layout extraction is incomplete.");
        }

        var missingConnection = ProtocolLayoutRegistry.ConnectionMessages
            .Where(name => !messages.TryGetValue(name, out var fields) || fields.Count == 0)
            .ToList();
        if (missingConnection.Count > 0)
        {
            return Failure(
                "LayoutExtractionFailure",
                "The dump.cs is missing required connection messages: " +
                string.Join(", ", missingConnection) + ".");
        }

        return OperationResult<ProtocolLayoutSnapshot>.Success(new ProtocolLayoutSnapshot(
            messages.ToDictionary(
                pair => pair.Key,
                pair => (IReadOnlyDictionary<string, int>)pair.Value,
                StringComparer.Ordinal),
            enums.ToDictionary(
                pair => pair.Key,
                pair => (IReadOnlyDictionary<string, int>)pair.Value,
                StringComparer.Ordinal)));
    }

    private static bool TryParseValue(string text, out int value)
    {
        if (text.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
        {
            return int.TryParse(
                text.AsSpan(2),
                NumberStyles.AllowHexSpecifier,
                CultureInfo.InvariantCulture,
                out value);
        }

        return int.TryParse(
            text,
            NumberStyles.AllowLeadingSign,
            CultureInfo.InvariantCulture,
            out value);
    }

    private static OperationResult<ProtocolLayoutSnapshot> Failure(string code, string message) =>
        OperationResult<ProtocolLayoutSnapshot>.Failure(code, message);
}
