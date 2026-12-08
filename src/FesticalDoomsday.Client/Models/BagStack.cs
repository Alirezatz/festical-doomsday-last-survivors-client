using System.ComponentModel;
using System.Globalization;
using System.Runtime.CompilerServices;
using FesticalDoomsday.Client.Services;

namespace FesticalDoomsday.Client.Models;

/// <summary>
/// One usable resource stack of the real in-game bag, for example
/// "1,000 Food × 34". The bag form shows a tile per stack and a Use button that
/// sends the game's own item-use request, so the resources move into the city.
/// </summary>
public sealed class BagStack : INotifyPropertyChanged
{
    private readonly ItemDefinition _definition;
    private ulong _count;

    public BagStack(ItemDefinition definition, ulong count)
    {
        _definition = definition;
        _count = count;
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public uint ItemId => _definition.Id;

    /// <summary>The game's own name of the stack, for example "1,000 Food".</summary>
    public string Name => _definition.Name;

    /// <summary>food, wood, steel or oil.</summary>
    public string ResourceKey => _definition.Resource ?? string.Empty;

    /// <summary>How much of the resource one copy of the stack is worth.</summary>
    public ulong AmountPerUnit => _definition.Amount;

    /// <summary>The localized name of the resource family, for the tile label.</summary>
    public string ResourceLabel => Localizer.Instance[ResourceKey switch
    {
        "food" => "FoodLabel",
        "wood" => "WoodLabel",
        "steel" => "SteelLabel",
        "oil" => "OilLabel",
        _ => "BagOtherGroup"
    }];

    public ulong Count
    {
        get => _count;
        set
        {
            if (_count == value)
                return;
            _count = value;
            Raise(nameof(Count));
            Raise(nameof(CountText));
            Raise(nameof(TotalText));
            Raise(nameof(CanUseAll));
        }
    }

    /// <summary>"× 34".</summary>
    public string CountText => "× " + _count.ToString("N0", CultureInfo.InvariantCulture);

    /// <summary>Amount × count, saturating at ulong.MaxValue instead of wrapping.</summary>
    public ulong TotalValue
    {
        get
        {
            var total = (UInt128)_definition.Amount * _count;
            return total > ulong.MaxValue ? ulong.MaxValue : (ulong)total;
        }
    }

    /// <summary>What the whole stack is worth, for example "34,000".</summary>
    public string TotalText => TotalValue.ToString("N0", CultureInfo.InvariantCulture);

    public bool CanUseAll => _count > 1;

    /// <summary>Refreshes the label after the window language changed.</summary>
    public void RefreshLocalizedText() => Raise(nameof(ResourceLabel));

    private void Raise([CallerMemberName] string? propertyName = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
}
