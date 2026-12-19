using System.Buffers.Binary;
using System.IO;
using System.Numerics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using FesticalDoomsday.Client.Backend;
using FesticalDoomsday.Client.Updates;

namespace FesticalDoomsday.Client.Tests;

public class GpcLoginSourceTests
{
    // The encrypted <data> of the GPC SDK family profile TextAsset
    // ("conf.toml") of game client 1.64.0, as shipped in resources.assets.
    private const string Client1640FamilyProfileData = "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";

    private static string Client1640FamilyProfile =>
        "<?xml version=\"1.0\" encoding=\"UTF-8\" ?>" + Environment.NewLine +
        "<config>" + Environment.NewLine + "    <data>" + Client1640FamilyProfileData +
        "</data>" + Environment.NewLine + "</config>";

    [Fact]
    public void FamilyCipher_OpensTheClient1640ProfileWithTheBundledConstants()
    {
        var json = GpcFamilyCipher.Reveal(
            Client1640FamilyProfile,
            new GpcCipherConstants(
                GpcLoginSource.CompiledFamilyCipherKey,
                GpcLoginSource.CompiledFamilyCipherIv,
                GpcLoginSource.CompiledFamilyPublicKey));

        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        Assert.Equal("bmbkf3", root.GetProperty("family").GetProperty("id_alias").GetString());
        Assert.Equal("igg.com", root.GetProperty("family").GetProperty("domain").GetProperty("web").GetString());
        Assert.Contains(
            "https://apis-dsa.9458.com",
            root.GetProperty("system").GetProperty("apis").GetProperty("prefixes").EnumerateArray()
                .Select(element => element.GetString()));
        Assert.Equal(
            GpcLogin.CompiledGpcHmacSecret,
            root.GetProperty("system").GetProperty("apis").GetProperty("secret_key")
                .GetProperty("windows").GetString());
    }

    [Fact]
    public void FamilyCipher_OpensAProfileWrappedWithAnotherKey()
    {
        using var rsa = RSA.Create(2048);
        var owner = rsa.ExportParameters(true);
        var constants = new GpcCipherConstants(
            Wrap("0123456789abcdef"u8.ToArray(), owner),
            Wrap("fedcba9876543210"u8.ToArray(), owner),
            Convert.ToBase64String(rsa.ExportSubjectPublicKeyInfo()));
        const string json = """{"family":{"id_alias":"test"}}""";

        Assert.Equal(json, GpcFamilyCipher.Reveal(BuildProfile("0123456789abcdef", "fedcba9876543210", json), constants));
    }

    [Fact]
    public void FamilyCipher_RejectsAProfileOfAnotherKey()
    {
        using var other = RSA.Create(2048);
        var stranger = other.ExportParameters(true);
        var constants = new GpcCipherConstants(
            Wrap("another-key-16byt"u8.ToArray(), stranger),
            Wrap("another-iv-16byte"u8.ToArray(), stranger),
            Convert.ToBase64String(other.ExportSubjectPublicKeyInfo()));

        var error = Record.Exception(() => GpcFamilyCipher.Reveal(
            BuildProfile("0123456789abcdef", "fedcba9876543210", "{}"), constants));

        Assert.True(error is CryptographicException or InvalidDataException, error?.ToString());
        Assert.IsType<InvalidDataException>(Record.Exception(() =>
            GpcFamilyCipher.Reveal("<config><data>not base64</data></config>", constants)));
    }

    [Fact]
    public async Task LiteralIndex_AttributesLiteralsToTheMethodThatLoadsThem()
    {
        using var directory = new TemporaryDirectory();
        var dumpPath = Path.Combine(directory.Path, "dump.cs");
        await File.WriteAllTextAsync(dumpPath, """
            // Namespace: GPC.Test
            public class Widget // TypeDefIndex: 1
            {
            	// Methods

            	// RVA: 0x1000 Offset: 0x200 VA: 0x180001000
            	public void First() { }

            	// RVA: 0x1030 Offset: 0x230 VA: 0x180001030
            	public static string Second<T>() { }

            	// RVA: -1 Offset: -1
            	public abstract void NoBody();

            	// RVA: 0x1030 Offset: 0x230 VA: 0x180001030
            	public void SharedBody() { }
            }

            """);
        var literalsPath = Path.Combine(directory.Path, "script.json");
        await File.WriteAllTextAsync(literalsPath,
            "{\"ScriptMethod\":[{\"Address\":4096,\"Name\":\"Widget$$First\",\"Signature\":\"" +
            new string('s', 600_000) +
            "\"}],\"ScriptString\":[{\"Address\":8200,\"Value\":\"3.4\"},{\"Address\":8192,\"Value\":\"zero\"}]," +
            "\"ScriptMetadata\":[],\"ScriptMetadataMethod\":[],\"Addresses\":[8192]}");
        var binary = Path.Combine(directory.Path, "GameAssembly.dll");
        await File.WriteAllBytesAsync(binary, BuildImage(
            (0x1010, 0x2008, 0x48),    // Widget.First: lea rcx, [the "3.4" slot]
            (0x1038, 0x2000, 0x49),    // Widget.Second: lea rdx, [the "zero" slot]
            (0x1050, 0x2020, 0x4C)));  // lea r8, [not a literal slot]

        var index = await Il2CppLiteralIndex.LoadAsync(dumpPath, literalsPath, binary);

        Assert.Equal(["3.4"], index.Values("GPC.Test.Widget", "First"));
        var first = Assert.Single(index.Uses("Widget", "First"));
        Assert.Equal("GPC.Test.Widget$$First", first.Method);
        Assert.Equal(0x2008, first.Slot);
        Assert.Equal(["zero"], index.Values("GPC.Test.Widget", "Second"));
        // The second listing of the shared body does not own the address.
        Assert.Empty(index.Values("GPC.Test.Widget", "SharedBody"));
        Assert.Empty(index.Values("GPC.Test.Missing", "First"));
    }

    [Fact]
    public async Task LiteralIndex_ReportsADumpWithoutLiteralSlots()
    {
        using var directory = new TemporaryDirectory();
        var dumpPath = Path.Combine(directory.Path, "dump.cs");
        await File.WriteAllTextAsync(dumpPath, """
            // Namespace: GPC.Test
            public class Widget // TypeDefIndex: 1
            {
            	// RVA: 0x1000 Offset: 0x200 VA: 0x180001000
            	public void First() { }
            }

            """);
        var literalsPath = Path.Combine(directory.Path, "script.json");
        await File.WriteAllTextAsync(literalsPath, """{"ScriptString":[],"ScriptMetadata":[]}""");
        var binary = Path.Combine(directory.Path, "GameAssembly.dll");
        await File.WriteAllBytesAsync(binary, BuildImage());

        await Assert.ThrowsAsync<InvalidDataException>(() =>
            Il2CppLiteralIndex.LoadAsync(dumpPath, literalsPath, binary));
    }

    [Fact]
    public void CipherConstants_PairEveryWrappedKeyWithEveryIvAndPublicKey()
    {
        const string loader = "GPC.Core.Configuration.GPCConfigurationLoader$$.cctor";
        var wrappedKey = new string('A', 343) + "=";
        var wrappedIv = new string('B', 343) + "=";
        var preKey = new string('C', 343) + "=";
        var publicKey = "MIIBIjANBgkqhkiG9w0BAQEFAAOCAQ8A" + new string('D', 300);
        var index = Il2CppLiteralIndex.FromUses(
        [
            new Il2CppLiteralUse(loader, 0, "GPCConfigurationLoader", 0),
            new Il2CppLiteralUse(loader, 1, wrappedKey, 1),
            new Il2CppLiteralUse(loader, 2, wrappedIv, 2),
            new Il2CppLiteralUse(loader, 3, publicKey, 3),
            new Il2CppLiteralUse(loader, 4, preKey, 4),
        ]);

        var candidates = GpcLoginSource.FindCipherConstants(index);

        // Three wrapped values and one public key: six ordered key/IV pairs.
        Assert.Equal(6, candidates.Count);
        Assert.Equal(new GpcCipherConstants(wrappedKey, wrappedIv, publicKey), candidates[0]);
        Assert.Equal(new GpcCipherConstants(preKey, wrappedIv, publicKey), candidates[^1]);
        Assert.Empty(GpcLoginSource.FindCipherConstants(
            Il2CppLiteralIndex.FromUses([new Il2CppLiteralUse("Other$$.cctor", 0, wrappedKey, 0)])));
        Assert.Empty(GpcLoginSource.FindCipherConstants(
            Il2CppLiteralIndex.FromUses(
            [
                new Il2CppLiteralUse(loader, 0, wrappedKey, 0),
                new Il2CppLiteralUse(loader, 1, publicKey, 1),
            ])));
    }

    [Fact]
    public async Task JsonWriter_RoundTripsThroughTheRuntimeTable()
    {
        using var directory = new TemporaryDirectory();
        var snapshot = new GpcLoginSnapshot(
            SdkVersion: "0.22.0-su.1",
            UnityVersion: "2022.3.99f1",
            Family: "newfam",
            WebDomain: "example.com",
            ApiPrefixes: ["https://apis.example.com", "https://apis-dsa.9458.com/"],
            WindowsApiSecretKey: "new-secret",
            Evolution: "1;gpc=s3",
            ApiVersion: "3.5",
            EntryVersion: "3.1",
            Scenario: "login");
        var path = GpcLoginJsonWriter.DataPathFor(Path.Combine(directory.Path, "opcodes.json"));

        var write = await new GpcLoginJsonWriter().WriteAsync(path, "1.65.0", snapshot);

        Assert.True(write.Succeeded, write.Error?.Message);
        var content = await File.ReadAllTextAsync(path);
        Assert.StartsWith("// client-version: 1.65.0" + '\n' + "{", content);
        Assert.True(GpcLoginTable.Accepts(content, "1.64.0", out var resolved), "The table must accept the file.");
        var values = resolved!;
        Assert.Equal("newfam", values.Family);
        Assert.Equal("new-secret", values.HmacSecret);
        // The compiled endpoint is still listed: it stays the API base.
        Assert.Equal(GpcLogin.CompiledGpcApiBase, values.ApiBase);
        Assert.Equal("https://account.example.com", values.EntryBase);
        Assert.Equal("https://accounts.example.com", values.AccountsBase);
        Assert.Equal("0.22.0-su.1", values.SdkVersion);
        Assert.Equal("2022.3.99f1", values.UnityVersion);
        Assert.Equal("1;gpc=s3", values.Evolution);
        Assert.Equal("3.5", values.ApiVersion);
        Assert.Equal("3.1", values.EntryVersion);
        Assert.Equal("login", values.Scenario);
    }

    [Fact]
    public void RuntimeTable_KeepsOnlyValuesItCanTrust()
    {
        var warnings = new List<string>();
        const string compiled = "1.64.0";

        // Older than the compiled copies.
        Assert.False(GpcLoginTable.Accepts(
            "// client-version: 1.0.0" + Environment.NewLine +
            Json(new { schemaVersion = 1, clientVersion = "1.0.0", family = "old" }), compiled, out _, warnings.Add));
        Assert.Contains("RuntimeDataOlderThanCompiled", warnings);

        // Header and body disagree.
        Assert.False(GpcLoginTable.Accepts(
            "// client-version: 1.65.0" + Environment.NewLine +
            Json(new { schemaVersion = 1, clientVersion = "1.64.0", family = "x" }), compiled, out _));

        Assert.False(GpcLoginTable.Accepts("{not json", compiled, out _));
        Assert.False(GpcLoginTable.Accepts("", compiled, out _));
    }

    [Fact]
    public void RuntimeTable_DropsValuesThatWouldCorruptARequest()
    {
        var content = "// client-version: 1.65.0" + Environment.NewLine + Json(new
        {
            schemaVersion = 1,
            clientVersion = "1.65.0",
            family = "bmbkf3" + Environment.NewLine + "X-Injected: 1",
            windowsApiSecretKey = "secret",
            apiPrefixes = new[] { "javascript:alert(1)", "https://apis.example.com" },
            webDomain = "bad..domain",
            evolution = "",
            sdkVersion = new string('x', 600)
        });

        Assert.True(GpcLoginTable.Accepts(content, "1.64.0", out var resolved));
        var values = resolved!;
        // A line break never reaches a request header...
        Assert.Equal(GpcLogin.CompiledGpcFamily, values.Family);
        // ...and the secret of a family that failed validation is not used either.
        Assert.Equal(GpcLogin.CompiledGpcHmacSecret, values.HmacSecret);
        // The compiled endpoint is gone from the list: the first usable prefix takes over.
        Assert.Equal("https://apis.example.com", values.ApiBase);
        Assert.Equal(GpcLogin.CompiledIggEntryBase, values.EntryBase);
        Assert.Equal(GpcLogin.CompiledGpcEvolution, values.Evolution);
        Assert.Equal(GpcLogin.CompiledSdkVersion, values.SdkVersion);
    }

    [Fact]
    public async Task JsonWriter_WritesNothingWhenTheClientCarriedNoSettings()
    {
        using var directory = new TemporaryDirectory();
        var path = GpcLoginJsonWriter.DataPathFor(Path.Combine(directory.Path, "opcodes.json"));
        var empty = new GpcLoginSnapshot(null, null, null, null, null, null, null, null, null, null);

        var write = await new GpcLoginJsonWriter().WriteAsync(path, "1.65.0", empty);

        Assert.False(write.Succeeded);
        Assert.Equal("NothingToWrite", write.Error?.Code);
        Assert.False(File.Exists(path));
        Assert.Empty(Directory.GetFiles(directory.Path));
    }

    /// <summary>The private-key operation the SDK's tooling applies to the
    /// AES key and IV: a PKCS#1 block of random non-zero padding.</summary>
    private static string Wrap(byte[] payload, RSAParameters owner)
    {
        var modulus = new BigInteger(owner.Modulus!, isBigEndian: true, isUnsigned: true);
        var exponent = new BigInteger(owner.D!, isBigEndian: true, isUnsigned: true);
        var block = new byte[owner.Modulus!.Length];
        block[1] = 2;
        var padding = block.AsSpan(2, block.Length - payload.Length - 3);
        RandomNumberGenerator.Fill(padding);
        foreach (ref var pad in padding)
            pad = (byte)(pad | 1);
        payload.CopyTo(block, block.Length - payload.Length);
        var plain = new BigInteger(block, isBigEndian: true, isUnsigned: true);
        return Convert.ToBase64String(
            BigInteger.ModPow(plain, exponent, modulus).ToByteArray(isBigEndian: true, isUnsigned: true));
    }

    /// <summary>A family profile in the SDK's container format:
    /// <c>[version][signature length][signature][JSON]</c>, AES-encrypted.</summary>
    private static string BuildProfile(string key, string iv, string json)
    {
        var body = Encoding.UTF8.GetBytes(json);
        var signature = new byte[256];
        var plain = new byte[8 + signature.Length + body.Length];
        BinaryPrimitives.WriteInt32BigEndian(plain.AsSpan(0, 4), 1);
        BinaryPrimitives.WriteInt32BigEndian(plain.AsSpan(4, 4), signature.Length);
        body.CopyTo(plain, plain.Length - body.Length);
        using var aes = Aes.Create();
        using var encryptor = aes.CreateEncryptor(Encoding.ASCII.GetBytes(key), Encoding.ASCII.GetBytes(iv));
        var data = Convert.ToBase64String(encryptor.TransformFinalBlock(plain, 0, plain.Length));
        return "<?xml version=\"1.0\" encoding=\"UTF-8\" ?>" + Environment.NewLine +
               "<config>" + Environment.NewLine + "    <data>" + data + "</data>" + Environment.NewLine +
               "</config>";
    }

    private static string Json(object value) => JsonSerializer.Serialize(value);

    /// <summary>
    /// A minimal PE image with a code section at 0x1000 and a data section
    /// at 0x2000. Each entry of <paramref name="loads"/> is a
    /// <c>lea r64, [rip+disp32]</c> instruction placed in the code section,
    /// aimed at the given address.
    /// </summary>
    private static byte[] BuildImage(params (int Instruction, int Slot, int Rex)[] loads)
    {
        const int pe = 0x80;
        var image = new byte[0x600];
        "MZ"u8.CopyTo(image);
        BinaryPrimitives.WriteInt32LittleEndian(image.AsSpan(0x3C), pe);
        "PE\0\0"u8.CopyTo(image.AsSpan(pe));
        BinaryPrimitives.WriteInt16LittleEndian(image.AsSpan(pe + 6), 2);        // sections
        BinaryPrimitives.WriteInt16LittleEndian(image.AsSpan(pe + 20), 64);      // optional header size
        Section(image, pe + 88, ".text", 0x1000, 0x200, 0x200, 0x60000020);
        Section(image, pe + 128, ".data", 0x2000, 0x400, 0x200, 0xC0000040);

        // Literal slots at 0x2000 and 0x2008 (their contents do not matter).
        BinaryPrimitives.WriteInt64LittleEndian(image.AsSpan(0x400), 1);
        BinaryPrimitives.WriteInt64LittleEndian(image.AsSpan(0x408), 2);

        foreach (var (instruction, slot, rex) in loads)
        {
            var offset = 0x200 + (instruction - 0x1000);
            image[offset] = (byte)rex;
            image[offset + 1] = 0x8D;
            image[offset + 2] = 0x05;
            BinaryPrimitives.WriteInt32LittleEndian(image.AsSpan(offset + 3), slot - (instruction + 7));
        }

        return image;
    }

    private static void Section(
        byte[] image, int header, string name, uint virtualAddress, uint rawOffset, uint rawSize, uint characteristics)
    {
        Encoding.ASCII.GetBytes(name).CopyTo(image, header);
        BinaryPrimitives.WriteUInt32LittleEndian(image.AsSpan(header + 8), rawSize);
        BinaryPrimitives.WriteUInt32LittleEndian(image.AsSpan(header + 12), virtualAddress);
        BinaryPrimitives.WriteUInt32LittleEndian(image.AsSpan(header + 16), rawSize);
        BinaryPrimitives.WriteUInt32LittleEndian(image.AsSpan(header + 20), rawOffset);
        BinaryPrimitives.WriteUInt32LittleEndian(image.AsSpan(header + 36), characteristics);
    }

    private sealed class TemporaryDirectory : IDisposable
    {
        public TemporaryDirectory()
        {
            Path = System.IO.Path.Combine(
                System.IO.Path.GetTempPath(), "DlsGpcLoginTests", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Path);
        }

        public string Path { get; }

        public void Dispose()
        {
            if (Directory.Exists(Path))
                Directory.Delete(Path, recursive: true);
        }
    }
}
