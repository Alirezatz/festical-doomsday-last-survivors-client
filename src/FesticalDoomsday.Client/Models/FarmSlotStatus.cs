using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace FesticalDoomsday.Client.Models;

/// <summary>
/// The per-slot health line of the Auto Farm card: what this march is doing
/// right now or why it is blocked (waiting for the march, march outcome unknown,
/// roster missing, node depleted, …). Level is one of "info", "success",
/// "warn", "error".
/// </summary>
public sealed class FarmSlotStatus : INotifyPropertyChanged
{
    private string _text = string.Empty;
    private string _level = "info";

    public event PropertyChangedEventHandler? PropertyChanged;

    public string Text
    {
        get => _text;
        set
        {
            if (_text == value)
                return;
            _text = value;
            Raise();
        }
    }

    public string Level
    {
        get => _level;
        set
        {
            if (_level == value)
                return;
            _level = value;
            Raise();
        }
    }

    public void Set(string text, string level)
    {
        Text = text;
        Level = level;
    }

    public void Clear() => Set(string.Empty, "info");

    private void Raise([CallerMemberName] string? propertyName = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
}
