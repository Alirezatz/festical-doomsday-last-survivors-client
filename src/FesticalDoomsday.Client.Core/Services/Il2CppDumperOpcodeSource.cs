using System.Globalization;
using System.Security;
using System.Text;
using System.Text.RegularExpressions;

namespace FesticalDoomsday.Client.Updates;

public sealed class Il2CppDumperOpcodeSource : IOpcodeSource
{
    private const string TargetNamespace = "Msgtype";
    private static readonly Regex NamespaceDeclaration = new(
        @"^\s*// Namespace:\s*(.*?)\s*$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex EnumDeclaration = new(
        @"^\s*public\s+enum\s+MsgType\b",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex ValueField = new(
        @"^\s*public\s+int\s+value__\s*;\s*(?://.*)?$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex OpcodeDeclaration = new(
        @"^\s*public\s+const\s+MsgType\s+(?<name>[A-Za-z_][A-Za-z0-9_]*)\s*=\s*(?<value>-?(?:0[xX][0-9A-Fa-f]+|[0-9]+))\s*;\s*(?://.*)?$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    public async Task<OperationResult<IReadOnlyDictionary<int, string>>> ExtractAsync(
        string dumpCsPath,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(dumpCsPath))
        {
            return OperationResult<IReadOnlyDictionary<int, string>>.Failure(
                "BadDumpPath", "Select an Il2CppDumper dump.cs file.");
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
            return Failure("Cancelled", "Opcode extraction was cancelled.");
        }
        catch (Exception exception) when (exception is ArgumentException or NotSupportedException)
        {
            return Failure("BadDumpPath", "The selected dump.cs path is not valid.");
        }
    }

    private static async Task<OperationResult<IReadOnlyDictionary<int, string>>> ParseAsync(
        StreamReader reader,
        CancellationToken cancellationToken)
    {
        string? currentNamespace = null;
        var targetEnumCount = 0;
        Dictionary<int, string>? opcodes = null;

        while (await reader.ReadLineAsync(cancellationToken) is { } line)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var namespaceMatch = NamespaceDeclaration.Match(line);
            if (namespaceMatch.Success)
            {
                currentNamespace = namespaceMatch.Groups[1].Value;
                continue;
            }

            if (!string.Equals(currentNamespace, TargetNamespace, StringComparison.Ordinal) ||
                !EnumDeclaration.IsMatch(line))
            {
                continue;
            }

            targetEnumCount++;
            if (targetEnumCount > 1)
            {
                return Failure(
                    "AmbiguousOpcodeEnum",
                    "More than one Msgtype.MsgType enum was found in dump.cs.");
            }

            var parsed = await ParseEnumBodyAsync(reader, cancellationToken);
            if (!parsed.Succeeded || parsed.Value is null)
                return OperationResult<IReadOnlyDictionary<int, string>>.Failure(
                    parsed.Error!.Code, parsed.Error.Message);

            opcodes = parsed.Value;
        }

        if (targetEnumCount == 0 || opcodes is null)
        {
            return Failure(
                "OpcodeEnumNotFound",
                "Could not find the Msgtype.MsgType enum in dump.cs.");
        }

        if (opcodes.Count == 0)
        {
            return Failure("OpcodeEnumEmpty", "The Msgtype.MsgType enum contains no opcodes.");
        }

        return OperationResult<IReadOnlyDictionary<int, string>>.Success(opcodes);
    }

    private static async Task<OperationResult<Dictionary<int, string>>> ParseEnumBodyAsync(
        StreamReader reader,
        CancellationToken cancellationToken)
    {
        var opcodes = new Dictionary<int, string>();
        var names = new HashSet<string>(StringComparer.Ordinal);
        var openingBraceFound = false;
        var closingBraceFound = false;
        var sentinelFound = false;

        while (await reader.ReadLineAsync(cancellationToken) is { } line)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var trimmed = line.Trim();

            if (!openingBraceFound)
            {
                if (trimmed.Length == 0 || trimmed.StartsWith("//", StringComparison.Ordinal))
                    continue;

                if (trimmed != "{")
                    return ParseFailure("Expected an opening brace for Msgtype.MsgType.");

                openingBraceFound = true;
                continue;
            }

            if (trimmed == "}")
            {
                closingBraceFound = true;
                break;
            }

            if (trimmed.Length == 0 || trimmed.StartsWith("//", StringComparison.Ordinal))
                continue;

            if (ValueField.IsMatch(line))
                continue;

            var declaration = OpcodeDeclaration.Match(line);
            if (!declaration.Success)
            {
                return ParseFailure(
                    "Msgtype.MsgType contains a declaration that this parser does not recognize.");
            }

            var name = declaration.Groups["name"].Value;
            if (!TryParseValue(declaration.Groups["value"].Value, out var value) ||
                value is < 0 or > ushort.MaxValue)
            {
                return ParseFailure(
                    $"Msgtype.MsgType entry '{name}' has an invalid opcode value.");
            }

            if (string.Equals(name, "KMsgBegin", StringComparison.Ordinal))
            {
                if (value != 0 || sentinelFound)
                {
                    return ParseFailure(
                        "Msgtype.MsgType contains an invalid KMsgBegin boundary sentinel.");
                }

                // KMsgBegin marks the enum boundary; it is not a wire opcode.
                sentinelFound = true;
                continue;
            }

            if (value == 0)
            {
                return ParseFailure(
                    $"Msgtype.MsgType entry '{name}' uses value 0, which is reserved for the KMsgBegin sentinel.");
            }

            if (!opcodes.TryAdd(value, name) || !names.Add(name))
            {
                return ParseFailure(
                    "Msgtype.MsgType contains duplicate opcode values or names.");
            }
        }

        if (!openingBraceFound || !closingBraceFound)
            return ParseFailure("The Msgtype.MsgType enum body is incomplete.");

        if (!sentinelFound)
            return ParseFailure("Msgtype.MsgType is missing its KMsgBegin boundary sentinel.");

        return OperationResult<Dictionary<int, string>>.Success(opcodes);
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

    private static OperationResult<IReadOnlyDictionary<int, string>> Failure(
        string code,
        string message) =>
        OperationResult<IReadOnlyDictionary<int, string>>.Failure(code, message);

    private static OperationResult<Dictionary<int, string>> ParseFailure(string message) =>
        OperationResult<Dictionary<int, string>>.Failure("OpcodeParseFailure", message);
}
