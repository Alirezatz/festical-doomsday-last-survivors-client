using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;

namespace FesticalDoomsday.Client.Services;

/// <summary>
/// The hero portraits and troop icons bundled with the client. Every hero and
/// troop has an icon keyed by id; anything without one renders a drawn avatar.
/// A loose PNG in the per-user runtime folder (<c>portraits/hero</c>,
/// <c>portraits/troop</c>, <c>portraits/vehicle</c> under the same data folder
/// Update Client writes to) wins over the embedded copy, so icons for new
/// heroes/troops can be dropped in without a rebuild.
/// </summary>
public static class Portraits
{
    private static readonly object Gate = new();
    private static readonly Dictionary<string, IImage?> Cache = new();

    /// <summary>Folder holding runtime portrait overrides, by kind subfolder.</summary>
    public static string RuntimeDirectory => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "DlsResourceFarm",
        "portraits");

    /// <summary>The hero's round head icon; null when the game files carry none.</summary>
    public static IImage? Hero(ulong heroId) =>
        Load("hero", $"hero_{heroId}.png", $"hero:{heroId}");

    /// <summary>The troop stack's icon; null when the game files carry none.</summary>
    public static IImage? Troop(uint troopId) =>
        Load("troop", $"troop_{troopId}.png", $"troop:{troopId}");

    /// <summary>
    /// The special (Custom Hub) vehicle's icon; null until its PNG is dropped
    /// into the runtime <c>portraits/vehicle</c> folder (the caller draws a fallback).
    /// </summary>
    public static IImage? Vehicle(uint vehicleId) =>
        Load("vehicle", $"vehicle_{vehicleId}.png", $"vehicle:{vehicleId}");

    private static IImage? Load(string kind, string fileName, string key)
    {
        lock (Gate)
        {
            if (Cache.TryGetValue(key, out var cached))
                return cached;
            IImage? bitmap = null;
            try
            {
                var runtimePath = Path.Combine(RuntimeDirectory, kind, fileName);
                if (File.Exists(runtimePath))
                {
                    using var stream = File.OpenRead(runtimePath);
                    bitmap = new Bitmap(stream);
                }
            }
            catch (Exception)
            {
                bitmap = null;
            }

            if (bitmap is null)
            {
                try
                {
                    using var stream = AssetLoader.Open(
                        new Uri($"avares://FesticalDoomsdayClient/Assets/portraits/{kind}/{fileName}"));
                    bitmap = new Bitmap(stream);
                }
                catch (Exception)
                {
                    // No portrait for this id: the caller draws a fallback avatar.
                }
            }

            Cache[key] = bitmap;
            return bitmap;
        }
    }
}
