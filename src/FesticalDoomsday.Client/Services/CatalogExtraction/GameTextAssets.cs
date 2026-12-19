using System.Text;
using AssetsTools.NET.Extra;

namespace FesticalDoomsday.Client.Services;

/// <summary>
/// Reads <c>TextAsset</c> scripts out of a plain Unity serialized file
/// (the build's <c>resources.assets</c>, which carries no type trees) by
/// name. Only the object table is decoded by AssetsTools.NET; the two
/// length-prefixed strings of a TextAsset (<c>m_Name</c>, <c>m_Script</c>)
/// are read directly from the asset bytes, so no class package is needed.
/// </summary>
internal static class GameTextAssets
{
    private static readonly UTF8Encoding Utf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: false);

    /// <summary>Map asset name to script text for every TextAsset whose name
    /// is in <paramref name="names"/>; names without an asset are absent.</summary>
    public static Dictionary<string, string> Read(string serializedFilePath, params string[] names)
    {
        var wanted = new HashSet<string>(names, StringComparer.Ordinal);
        var result = new Dictionary<string, string>(StringComparer.Ordinal);

        var manager = new AssetsManager();
        try
        {
            var file = manager.LoadAssetsFile(serializedFilePath, false);
            using var stream = new FileStream(serializedFilePath, FileMode.Open, FileAccess.Read, FileShare.Read,
                bufferSize: 64 * 1024, FileOptions.RandomAccess);
            foreach (var info in file.file.GetAssetsOfType(AssetClassID.TextAsset))
            {
                var buffer = new byte[checked((int)info.ByteSize)];
                stream.Position = info.GetAbsoluteByteOffset(file.file);
                stream.ReadExactly(buffer);

                var position = 0;
                var name = ReadString(buffer, ref position);
                if (!wanted.Contains(name))
                    continue;

                result[name] = ReadString(buffer, ref position);
            }
        }
        finally
        {
            try { manager.UnloadAll(); }
            catch (Exception) { /* best-effort cleanup */ }
        }

        return result;
    }

    private static string ReadString(byte[] buffer, ref int position)
    {
        if (position + 4 > buffer.Length)
            return string.Empty;

        var length = BitConverter.ToInt32(buffer, position);
        position += 4;
        if (length < 0 || position + length > buffer.Length)
            return string.Empty;

        var text = Utf8.GetString(buffer, position, length);
        // Strings align to 4 bytes in Unity serialized files.
        position += (length + 3) & ~3;
        return text;
    }
}
