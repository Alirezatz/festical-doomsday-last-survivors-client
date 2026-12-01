using FesticalDoomsday.Client.Services;

namespace FesticalDoomsday.Client.Models;

/// <summary>One hero the account owns, as the game reported it at login.</summary>
public sealed class AutoFarmHeroRow
{
    public ulong Id { get; init; }
    public ulong Level { get; init; }
    public bool Awakened { get; init; }

    /// <summary>The hero's real name, when the name book knows it.</summary>
    public string? Name => FarmNameBook.Hero(Id);

    /// <summary>What the hero picker of a slot shows; the empty row says "none".</summary>
    public string Line => Id == 0
        ? Localizer.Instance["AutoFarmNone"]
        : Name is { } name
            ? Localizer.Instance.Format("AutoFarmHeroLineNamed", name, Id, Level) +
              (Awakened ? " *" : string.Empty)
            : Localizer.Instance.Format("AutoFarmHeroLine", Id, Level) +
              (Awakened ? " *" : string.Empty);

    public override string ToString() => Line;
}

/// <summary>One troop stack the account owns, with the load its game data gives it.</summary>
public sealed class AutoFarmTroopRow
{
    public uint Id { get; init; }
    public ulong Count { get; init; }

    /// <summary>Resources one unit of this stack carries.</summary>
    public ulong Load => FarmCatalog.LoadOf(Id);

    /// <summary>True for the vehicle family (Rover, Crusher, ...).</summary>
    public bool IsVehicle => FarmCatalog.IsVehicle(Id);

    /// <summary>The unit's real name, when the name book knows it.</summary>
    public string? Name => FarmNameBook.Troop(Id);

    public string Line => Id == 0
        ? Localizer.Instance["AutoFarmNone"]
        : Name is { } name
            ? Localizer.Instance.Format(
                IsVehicle ? "AutoFarmVehicleLineNamed" : "AutoFarmTroopLineNamed",
                name, Id, Count, Load)
            : Localizer.Instance.Format(
                IsVehicle ? "AutoFarmVehicleLine" : "AutoFarmTroopLine", Id, Count, Load);

    public override string ToString() => Line;
}
