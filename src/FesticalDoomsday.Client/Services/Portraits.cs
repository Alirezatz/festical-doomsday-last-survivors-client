using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;

namespace FesticalDoomsday.Client.Services;

/// <summary>
/// The hero portraits and troop icons bundled with the client. Every hero and
/// troop has an icon keyed by id; anything without one renders a drawn avatar.
/// </summary>
public static class Portraits
{
    private static readonly object Gate = new();
    private static readonly Dictionary<string, IImage?> Cache = new();

    /// <summary>The hero's round head icon; null when the game files carry none.</summary>
    public static IImage? Hero(ulong heroId) =>
        Load($"avares://FesticalDoomsdayClient/Assets/portraits/hero/hero_{heroId}.png", $"hero:{heroId}");

    /// <summary>The troop stack's icon; null when the game files carry none.</summary>
    public static IImage? Troop(uint troopId) =>
        Load($"avares://FesticalDoomsdayClient/Assets/portraits/troop/troop_{troopId}.png", $"troop:{troopId}");

    private static IImage? Load(string uri, string key)
    {
        lock (Gate)
        {
            if (Cache.TryGetValue(key, out var cached))
                return cached;
            IImage? bitmap = null;
            try
            {
                using var stream = AssetLoader.Open(new Uri(uri));
                bitmap = new Bitmap(stream);
            }
            catch (Exception)
            {
                // No portrait for this id: the caller draws a fallback avatar.
            }

            Cache[key] = bitmap;
            return bitmap;
        }
    }
}
