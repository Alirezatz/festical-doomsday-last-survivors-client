using System.Buffers.Binary;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace FesticalDoomsday.Client.Updates;

/// <summary>A string literal the game binary uses. <see cref="Slot"/> is
/// the address of the binary slot the method loads it from;
/// <see cref="Ordinal"/> counts the uses inside <see cref="Method"/> in code
/// order.</summary>
public sealed record Il2CppLiteralUse(string Method, long Slot, string Value, int Ordinal);

/// <summary>
/// Maps the string literals of an IL2CPP game binary to the methods that use
/// them. Il2CppDumper's <c>dump.cs</c> carries the method addresses and its
/// <c>script.json</c> the literal slots and their values, but neither says
/// which method uses which literal — and that is what makes a value such as
/// <c>"3.4"</c> identifiable as the GPC API version rather than any other
/// <c>"3.4"</c> in the game.
/// </summary>
/// <remarks>
/// A method loads a literal with <c>lea r64, [rip+disp32]</c> aimed at the
/// literal's slot, so the binary's code is scanned for such instructions:
/// each one that points at a known slot is attributed to the method whose
/// address range contains the instruction.
/// </remarks>
public sealed class Il2CppLiteralIndex
{
    private static readonly Regex RvaLine = new(
        @"^\s*//\s*RVA:\s*(?<rva>0x[0-9A-Fa-f]+|[0-9]+)\s",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex TypeLine = new(
        @"^\s*(?:public|internal|private|protected)?\s*" +
        @"(?:(?:static|sealed|abstract|readonly|ref|partial|unsafe)\s+)*" +
        @"(?:class|struct|interface)\s+(?<name>[A-Za-z_][A-Za-z0-9_.]*)",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex NamespaceLine = new(
        @"^\s*//\s*Namespace:\s*(?<ns>.*?)\s*$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private readonly Dictionary<string, List<Il2CppLiteralUse>> _usesByMethod;

    private Il2CppLiteralIndex(Dictionary<string, List<Il2CppLiteralUse>> usesByMethod)
    {
        _usesByMethod = usesByMethod;
    }

    /// <summary>
    /// Index the literals of <paramref name="gameAssemblyPath"/> against the
    /// method table in <paramref name="dumpCsPath"/>. <paramref name="scriptJsonPath"/>
    /// is the Il2CppDumper output next to the dump (<c>script.json</c>).
    /// Throws when any input is missing or malformed; callers treat the whole
    /// index as optional.
    /// </summary>
    public static async Task<Il2CppLiteralIndex> LoadAsync(
        string dumpCsPath,
        string scriptJsonPath,
        string gameAssemblyPath,
        CancellationToken cancellationToken = default)
    {
        var methods = await ReadMethodsAsync(dumpCsPath, cancellationToken);
        if (methods.Count == 0)
            throw new InvalidDataException("dump.cs contains no method addresses.");

        var slots = ReadLiteralSlots(scriptJsonPath, cancellationToken);
        if (slots.Count == 0)
            throw new InvalidDataException("script.json contains no string literals.");

        return new Il2CppLiteralIndex(Scan(gameAssemblyPath, slots, methods, cancellationToken));
    }

    /// <summary>An index over known uses, without a binary.</summary>
    internal static Il2CppLiteralIndex FromUses(IEnumerable<Il2CppLiteralUse> uses)
    {
        var usesByMethod = new Dictionary<string, List<Il2CppLiteralUse>>(StringComparer.Ordinal);
        foreach (var use in uses)
        {
            if (!usesByMethod.TryGetValue(use.Method, out var list))
                usesByMethod[use.Method] = list = [];
            list.Add(use);
        }

        return new Il2CppLiteralIndex(usesByMethod);
    }

    /// <summary>
    /// Every literal use of the method named <paramref name="methodName"/> on
    /// the type whose full name equals <paramref name="typeSuffix"/> or ends
    /// with <c>".{typeSuffix}"</c>, in code order. Empty when no such method
    /// uses literals (or no longer exists).
    /// </summary>
    public IReadOnlyList<Il2CppLiteralUse> Uses(string typeSuffix, string methodName)
    {
        var suffix = typeSuffix + "$$" + methodName;
        var result = new List<Il2CppLiteralUse>();
        foreach (var pair in _usesByMethod)
        {
            if (pair.Key.Equals(suffix, StringComparison.Ordinal) ||
                (pair.Key.Length > suffix.Length &&
                 pair.Key.EndsWith(suffix, StringComparison.Ordinal) &&
                 pair.Key[^(suffix.Length + 1)] == '.'))
            {
                result.AddRange(pair.Value);
            }
        }

        return result.OrderBy(use => use.Ordinal).ToList();
    }

    /// <summary>The distinct literal values of <see cref="Uses"/> in code order.</summary>
    public IReadOnlyList<string> Values(string typeSuffix, string methodName) =>
        Uses(typeSuffix, methodName)
            .Select(use => use.Value)
            .Distinct(StringComparer.Ordinal)
            .ToList();

    private sealed record MethodEntry(long Rva, string Name);

    private static async Task<List<MethodEntry>> ReadMethodsAsync(
        string dumpCsPath, CancellationToken cancellationToken)
    {
        var methods = new List<MethodEntry>();
        string? currentNamespace = null;
        string? currentType = null;
        long? pendingRva = null;

        using var stream = new FileStream(dumpCsPath, FileMode.Open, FileAccess.Read, FileShare.Read,
            bufferSize: 256 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan);
        using var reader = new StreamReader(stream, new UTF8Encoding(false, true), true, 256 * 1024);

        while (await reader.ReadLineAsync(cancellationToken) is { } line)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var trimmed = line.AsSpan().TrimStart();

            if (trimmed.StartsWith("//"))
            {
                var rvaMatch = RvaLine.Match(line);
                if (rvaMatch.Success)
                {
                    var text = rvaMatch.Groups["rva"].Value;
                    pendingRva = text.StartsWith("0x", StringComparison.OrdinalIgnoreCase)
                        ? long.Parse(text.AsSpan(2), NumberStyles.HexNumber, CultureInfo.InvariantCulture)
                        : long.Parse(text, CultureInfo.InvariantCulture);
                    continue;
                }

                var namespaceMatch = NamespaceLine.Match(line);
                if (namespaceMatch.Success)
                {
                    var ns = namespaceMatch.Groups["ns"].Value;
                    currentNamespace = ns.Length == 0 ? null : ns;
                    currentType = null;
                }

                continue;
            }

            var typeMatch = TypeLine.Match(line);
            if (typeMatch.Success)
            {
                var name = typeMatch.Groups["name"].Value;
                currentType = currentNamespace is null ? name : currentNamespace + "." + name;
                pendingRva = null;
                continue;
            }

            if (pendingRva is { } rva && rva > 0 && currentType is not null && line.Contains('('))
            {
                var method = MethodName(line);
                if (method is not null)
                    methods.Add(new MethodEntry(rva, currentType + "$$" + method));
                pendingRva = null;
            }
        }

        // Shared generic bodies are listed under several names with one
        // address; the first name wins.
        return methods
            .DistinctBy(entry => entry.Rva)
            .OrderBy(entry => entry.Rva)
            .ToList();
    }

    private static string? MethodName(string signature)
    {
        var head = signature.AsSpan(0, signature.IndexOf('(')).TrimEnd();
        var separator = head.LastIndexOfAny(' ', '\t');
        var token = separator < 0 ? head : head[(separator + 1)..];
        var generic = token.IndexOf('<');
        if (generic >= 0)
            token = token[..generic];
        return token.Length == 0 ? null : token.ToString();
    }

    /// <summary>
    /// The <c>ScriptString</c> section of Il2CppDumper's script.json: slot
    /// address to literal value. The file is hundreds of megabytes, so it is
    /// tokenised in a streaming fashion and reading stops after the section.
    /// </summary>
    private static Dictionary<long, string> ReadLiteralSlots(
        string scriptJsonPath, CancellationToken cancellationToken)
    {
        const int scriptStringDepth = 2;      // the array inside the root object
        const int elementDepth = 3;           // one { Address, Value } object
        var slots = new Dictionary<long, string>();
        var buffer = new byte[256 * 1024];
        var state = new JsonReaderState(new JsonReaderOptions { AllowTrailingCommas = true });
        var inScriptString = false;
        var section = string.Empty;
        long address = long.MinValue;
        string? value = null;

        using var stream = File.OpenRead(scriptJsonPath);
        var left = 0;
        while (true)
        {
            var read = stream.Read(buffer, left, buffer.Length - left);
            var isFinalBlock = read == 0;
            var reader = new Utf8JsonReader(buffer.AsSpan(0, left + read), isFinalBlock, state);
            var complete = false;
            while (!complete && reader.Read())
            {
                cancellationToken.ThrowIfCancellationRequested();
                switch (reader.TokenType)
                {
                    case JsonTokenType.PropertyName when reader.CurrentDepth == 1:
                        if (section.Length == 0)
                            section = reader.GetString() ?? string.Empty;
                        break;
                    case JsonTokenType.StartArray when reader.CurrentDepth == 1:
                        inScriptString = section == "ScriptString";
                        break;
                    case JsonTokenType.EndArray when reader.CurrentDepth == 1:
                        if (inScriptString)
                            complete = true; // everything after is not needed
                        inScriptString = false;
                        section = string.Empty;
                        break;
                    case JsonTokenType.PropertyName when inScriptString && reader.CurrentDepth == elementDepth:
                        if ((reader.GetString() ?? string.Empty) == "Address")
                            address = long.MinValue;
                        break;
                    case JsonTokenType.String when inScriptString && reader.CurrentDepth == elementDepth:
                        value = reader.GetString();
                        break;
                    case JsonTokenType.Number when inScriptString && reader.CurrentDepth == elementDepth:
                        if (reader.TryGetInt64(out var parsed))
                            address = parsed;
                        break;
                    case JsonTokenType.EndObject when inScriptString && reader.CurrentDepth == scriptStringDepth:
                        if (address != long.MinValue && value is not null)
                            slots[address] = value;
                        address = long.MinValue;
                        value = null;
                        break;
                }
            }

            state = reader.CurrentState;
            var available = left + read;
            var consumed = (int)reader.BytesConsumed;
            if (isFinalBlock || complete)
                break;

            if (consumed == 0 && available == buffer.Length)
            {
                // A single token does not fit; the buffer grows for it.
                Array.Resize(ref buffer, buffer.Length * 2);
                left = available;
                continue;
            }

            Buffer.BlockCopy(buffer, consumed, buffer, 0, available - consumed);
            left = available - consumed;
        }

        return slots;
    }

    private static Dictionary<string, List<Il2CppLiteralUse>> Scan(
        string gameAssemblyPath,
        Dictionary<long, string> slots,
        List<MethodEntry> methods,
        CancellationToken cancellationToken)
    {
        var image = new PeImage(gameAssemblyPath);
        var addresses = new long[methods.Count];
        for (var i = 0; i < methods.Count; i++)
            addresses[i] = methods[i].Rva;

        var usesByMethod = new Dictionary<string, List<Il2CppLiteralUse>>(StringComparer.Ordinal);
        foreach (var (section, code) in image.ReadSections(image.CodeSections))
        {
            cancellationToken.ThrowIfCancellationRequested();
            for (var i = 1; i + 5 < code.Length; i++)
            {
                // lea r64, [rip+disp32]: REX, 8D, modrm with mod=00 rm=101, disp32
                if (code[i] != 0x8D || (code[i - 1] & 0xF0) != 0x40 || (code[i + 1] & 0xC7) != 0x05)
                    continue;

                var instruction = (long)section.VirtualAddress + (i - 1);
                var displacement = BinaryPrimitives.ReadInt32LittleEndian(code.AsSpan(i + 2, 4));
                if (!slots.TryGetValue(instruction + 7 + displacement, out var value))
                    continue;

                var methodIndex = Array.BinarySearch(addresses, instruction);
                if (methodIndex < 0)
                    methodIndex = ~methodIndex - 1;
                if (methodIndex < 0)
                    continue;

                var method = methods[methodIndex];
                if (!usesByMethod.TryGetValue(method.Name, out var uses))
                    usesByMethod[method.Name] = uses = [];
                uses.Add(new Il2CppLiteralUse(method.Name, instruction + 7 + displacement, value, uses.Count));
            }
        }

        return usesByMethod;
    }

    private sealed record Section(string Name, uint VirtualAddress, int RawOffset, int RawSize, uint Characteristics);

    /// <summary>Just enough of a PE reader to walk the section table.</summary>
    private sealed class PeImage
    {
        private const uint ImageScnCntCode = 0x0000_0020;
        private const uint ImageScnMemExecute = 0x2000_0000;
        private const uint ImageScnCntUninitializedData = 0x0000_0080;

        private readonly string _path;
        private readonly List<Section> _sections = [];

        public PeImage(string path)
        {
            _path = path;
            using var stream = File.OpenRead(path);
            using var reader = new BinaryReader(stream, Encoding.UTF8, leaveOpen: true);
            if (reader.ReadUInt16() != 0x5A4D)
                throw new InvalidDataException("GameAssembly.dll is not a PE image.");

            stream.Position = 0x3C;
            var header = reader.ReadUInt32();
            stream.Position = header;
            if (reader.ReadUInt32() != 0x0000_4550)
                throw new InvalidDataException("GameAssembly.dll is not a PE image.");

            stream.Position = header + 6;
            var sectionCount = reader.ReadUInt16();
            stream.Position = header + 20;
            var optionalHeaderSize = reader.ReadUInt16();

            var table = header + 24 + optionalHeaderSize;
            for (var i = 0; i < sectionCount; i++, table += 40)
            {
                stream.Position = table;
                var name = Encoding.ASCII.GetString(reader.ReadBytes(8)).TrimEnd('\0');
                reader.ReadUInt32(); // virtual size
                var virtualAddress = reader.ReadUInt32();
                var rawSize = reader.ReadUInt32();
                var rawOffset = reader.ReadUInt32();
                stream.Position = table + 36;
                var characteristics = reader.ReadUInt32();
                if (rawSize == 0 || (characteristics & ImageScnCntUninitializedData) != 0)
                    continue;

                _sections.Add(new Section(name, virtualAddress, checked((int)rawOffset),
                    checked((int)rawSize), characteristics));
            }
        }

        public IReadOnlyList<Section> CodeSections
        {
            get
            {
                var code = _sections.Where(section =>
                        (section.Characteristics & (ImageScnCntCode | ImageScnMemExecute)) != 0)
                    .ToList();
                return code.Count > 0 ? code : _sections;
            }
        }

        public IReadOnlyList<(Section Section, byte[] Data)> ReadSections(IReadOnlyList<Section> sections)
        {
            var result = new List<(Section Section, byte[] Data)>(sections.Count);
            using var stream = new FileStream(_path, FileMode.Open, FileAccess.Read, FileShare.Read,
                bufferSize: 64 * 1024, FileOptions.RandomAccess);
            foreach (var section in sections)
            {
                stream.Position = section.RawOffset;
                var buffer = new byte[section.RawSize];
                stream.ReadExactly(buffer);
                result.Add((section, buffer));
            }

            return result;
        }
    }
}
