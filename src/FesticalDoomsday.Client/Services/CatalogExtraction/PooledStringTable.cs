using System.Text;

namespace FesticalDoomsday.Client.Services;

/// <summary>
/// The game's pooled English string table (<c>gameconfig_string_en_*</c>),
/// reconstructed exactly as the Python extractors did: StringConfig rows
/// reference chunks of a shared text pool, and every localized string is
/// keyed by <see cref="IggHash"/> of its lookup key (e.g. <c>hero_name1004</c>).
/// </summary>
internal static class PooledStringTable
{
    /// <summary>Read and reconstruct the pooled string table of a bundle.
    /// Throws when the layout does not match the expected shape, or when the
    /// self-check (<c>igg_hash("null") == 1104952321</c>) fails.</summary>
    public static Dictionary<int, string> Read(string bundlePath)
    {
        foreach (var root in BundleTableReader.MonoBehaviourRoots(bundlePath))
        {
            if (!root.TryGetValue("TextPool", out var poolValue)
                || !root.TryGetValue("StrChunks", out var chunksValue))
            {
                continue;
            }

            var pool = poolValue as string
                ?? throw new InvalidOperationException(
                    $"Unexpected string table shape in {Path.GetFileName(bundlePath)}: TextPool is not a string.");
            var chunks = BundleTableReader.AsList(chunksValue)
                .Select(chunk => chunk as Dictionary<string, object?>
                    ?? throw new InvalidOperationException(
                        $"Unexpected string chunk shape in {Path.GetFileName(bundlePath)}."))
                .ToList();

            string ChunkText(Dictionary<string, object?> chunk)
            {
                if (!chunk.TryGetValue("TextOrKey", out var tokenValue)
                    || tokenValue is not Dictionary<string, object?> token)
                {
                    throw new InvalidOperationException(
                        $"Unexpected string chunk shape in {Path.GetFileName(bundlePath)}: missing TextOrKey.");
                }
                var start = BundleTableReader.GetInt(token, "Start");
                var length = BundleTableReader.GetInt(token, "Length");
                var keyIndex = BundleTableReader.GetInt(chunk, "KeyIndex");
                if (start == -2)
                    return keyIndex != 0 ? $"{{{keyIndex - 1}}}" : "{?}";
                if (start == -1)
                    return string.Empty;
                if (keyIndex != 0)
                    return $"{{{keyIndex - 1}}}";
                if (start < 0 || length < 0 || start + length > pool.Length)
                {
                    throw new InvalidOperationException(
                        $"Pooled string chunk start={start} length={length} is outside the {pool.Length}-character text pool.");
                }

                return pool.Substring((int)start, (int)length);
            }

            var values = new Dictionary<int, string>();
            var entries = root.TryGetValue("Data", out var dataValue)
                ? BundleTableReader.AsList(dataValue)
                : [];
            foreach (var entryValue in entries)
            {
                var entry = entryValue as Dictionary<string, object?>
                    ?? throw new InvalidOperationException(
                        $"Unexpected pooled string entry shape in {Path.GetFileName(bundlePath)}.");
                // Pooled ids are uint32 string-key hashes: keep their bit
                // pattern in an int key (Resolve casts the same way).
                var entryId = unchecked((int)BundleTableReader.GetInt(entry, "Id"));
                if (values.ContainsKey(entryId))
                    throw new InvalidOperationException($"Duplicate pooled string id {entryId}.");
                var start = BundleTableReader.GetInt(entry, "Start");
                var length = BundleTableReader.GetInt(entry, "Length");
                if (start < 0 || length < 0 || start + length > chunks.Count)
                {
                    throw new InvalidOperationException(
                        $"Pooled string {entryId} references chunks {start}..{start + length}, outside the {chunks.Count} available chunks.");
                }

                var joined = string.Concat(
                    Enumerable.Range((int)start, (int)length).Select(i => ChunkText(chunks[i])));
                values[entryId] = joined;
            }

            if (IggHash("null") != 1104952321 || !values.TryGetValue(1104952321, out var nullText) || nullText != "null")
            {
                throw new InvalidOperationException(
                    "String-key hash verification failed; the pooled table layout changed.");
            }

            return values;
        }

        throw new InvalidOperationException(
            $"No pooled string table found in {Path.GetFileName(bundlePath)}.");
    }

    /// <summary>Resolve a lookup key against the pooled table; empty when absent.</summary>
    public static string Resolve(Dictionary<int, string> strings, string key) =>
        key.Length == 0 ? string.Empty : strings.GetValueOrDefault(unchecked((int)IggHash(key)), string.Empty);

    /// <summary>
    /// The game's string-key hash, re-implemented from
    /// <c>StringDao.GetStringContext</c> (verified: <c>IggHash("null") == 1104952321</c>).
    /// Operates on the UTF-8 bytes of the key; the game keys are ASCII.
    /// </summary>
    public static uint IggHash(string text)
    {
        var data = Encoding.UTF8.GetBytes(text);
        var n = (uint)data.Length;
        uint index = 0;
        uint value;
        unchecked
        {
            uint Rotl(uint v, int shift) => (v << shift) | (v >> (32 - shift));

            if (n >= 8)
            {
                var accs = new[] { 0x24234428u, 0x85EBCA77u, 0u, 0x61C8864Fu };
                var limit = n - 8;
                while (index <= limit)
                {
                    for (var slot = 0; slot < 4; slot++)
                    {
                        uint word = (uint)(data[index] | (data[index + 1] << 16));
                        index += 2;
                        accs[slot] = Rotl(accs[slot] - word * 0x7A143589u, 13) * 0x9E3779B1u;
                    }
                }

                var r13 = accs[0];
                var edi = accs[1];
                var ebp = accs[2];
                var r12 = accs[3];
                value = Rotl(r12, 18) + Rotl(ebp, 12);
                value += Rotl(edi, 7);
                value += Rotl(r13, 1);
                value += n * 2u;
            }
            else
            {
                value = 0x165667B1u + n * 2u;
                index = 0;
            }

            var tail = index + 1;
            while (tail < n)
            {
                uint word = (uint)(data[index] | (data[index + 1] << 16));
                value = Rotl(value - word * 0x3D4D51C3u, 17) * 0x27D4EB2Fu;
                index += 2;
                tail += 2;
            }

            if (index < n)
            {
                var ch = data[index];
                var acc = (uint)(ch & 0xFF) * 0x165667B1u;
                acc += value;
                var rotated = Rotl(acc, 11) * 0x61C8864Fu;
                var acc2 = (uint)(ch >> 8) * 0x165667B1u;
                acc2 -= rotated;
                value = Rotl(acc2, 11) * 0x9E3779B1u;
            }

            value = value ^ (value >> 15);
            value *= 0x85EBCA77u;
            value ^= value >> 13;
            value *= 0xC2B2AE3D;
            value ^= value >> 16;
            return value;
        }
    }
}
