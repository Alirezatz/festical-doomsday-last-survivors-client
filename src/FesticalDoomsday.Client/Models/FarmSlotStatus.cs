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
    private Func<string>? _textFactory;

    public event PropertyChangedEventHandler? PropertyChanged;

    public string Text
    {
        get => _textFactory?.Invoke() ?? _text;
        set
        {
            if (_text == value && _textFactory is null)
                return;
            _text = value;
            _textFactory = null;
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

    public void Set(string text, string level, Func<string>? textFactory = null)
    {
        _textFactory = textFactory;
        _text = text;
        Raise(nameof(Text));
        Level = level;
    }

    public void Clear()
    {
        _textFactory = null;
        Set(string.Empty, "info");
    }

    /// <summary>Re-render a factory-backed text in the current language.</summary>
    public void RefreshLocalizedText() => Raise(nameof(Text));

    private void Raise([CallerMemberName] string? propertyName = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
}
