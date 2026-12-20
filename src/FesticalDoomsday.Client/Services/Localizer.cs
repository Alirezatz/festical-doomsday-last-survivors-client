using System.ComponentModel;
using System.Globalization;
using System.Reflection;
using System.Text.Json;

namespace FesticalDoomsday.Client.Services;

/// <summary>
/// One language the user can pick, as its locale file describes it.
/// </summary>
/// <param name="Code">Locale code: "en", "fa", "ar", "pt-BR"…</param>
/// <param name="NativeName">Name of the language in itself, shown next to its flag.</param>
/// <param name="Flag">Country code of the flag image (Assets/Flags/{code}.png).</param>
/// <param name="IsRightToLeft">True for languages that read from the right.</param>
public sealed record LanguageInfo(string Code, string NativeName, string Flag, bool IsRightToLeft);

/// <summary>
/// Every user visible text of the client, in every shipped language.
///
/// <para>The texts live in <c>Assets/Locales/&lt;code&gt;.json</c>, one file per
/// language; <see cref="Localizer"/> finds them by itself, so adding a language
/// is adding one file (and its flag). English is the master list: a key that is
/// missing from another language shows its English text.</para>
///
/// <para>The window chrome reads its text through the {loc:Loc} markup extension
/// and the account cards read it through <see cref="Models.AccountSession"/>, so a
/// language change updates everything that is on screen, including the items
/// that live inside a data template.</para>
/// </summary>
public sealed class Localizer : INotifyPropertyChanged
{
    /// <summary>The code of the master language every other one falls back to.</summary>
    public const string EnglishCode = "en";

    private const string LocaleResourcePrefix = "FesticalDoomsday.Client.Assets.Locales.";

    /// <summary>The one localizer of the running application.</summary>
    public static Localizer Instance { get; } = new();

    private readonly Dictionary<string, Dictionary<string, string>> _texts = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string> _english;
    private volatile string _language = EnglishCode;
    private SynchronizationContext? _uiContext;

    public Localizer()
    {
        foreach (var (info, texts) in LoadLocales())
        {
            _texts[info.Code] = texts;
            Languages.Add(info);
        }

        // Stable order: the first languages of the project, then the rest by code.
        Languages.Sort((a, b) =>
        {
            var rank = Rank(a.Code).CompareTo(Rank(b.Code));
            return rank != 0 ? rank : string.CompareOrdinal(a.Code, b.Code);
        });
        _english = _texts.TryGetValue(EnglishCode, out var english) ? english : new Dictionary<string, string>();
    }

    private static int Rank(string code) => code switch
    {
        EnglishCode => 0,
        "fa" => 1,
        "ar" => 2,
        "id" => 3,
        "ru" => 4,
        _ => 99
    };

    /// <summary>Every language that has a locale file, in the order the picker shows them.</summary>
    public List<LanguageInfo> Languages { get; } = new();

    /// <summary>The language the window shows right now.</summary>
    public LanguageInfo CurrentLanguage =>
        Languages.FirstOrDefault(l => string.Equals(l.Code, _language, StringComparison.OrdinalIgnoreCase))
        ?? new LanguageInfo(EnglishCode, "English", "us", false);

    /// <summary>The code of the language the window shows right now.</summary>
    public string Language
    {
        get => _language;
        set => SetLanguage(value);
    }

    /// <summary>True when the window shows Persian.</summary>
    public bool IsPersian => string.Equals(_language, "fa", StringComparison.OrdinalIgnoreCase);

    /// <summary>True when the current language reads from the right (Persian, Arabic).</summary>
    public bool IsRightToLeft => CurrentLanguage.IsRightToLeft;

    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>Raised after the language changed, so live data can be refreshed.</summary>
    public event EventHandler? LanguageChanged;

    /// <summary>The text of one key in the current language, English when the key is not translated.</summary>
    public string this[string key]
    {
        get
        {
            if (string.IsNullOrEmpty(key))
                return string.Empty;
            if (_texts.TryGetValue(_language, out var texts) && texts.TryGetValue(key, out var text))
                return text;
            return _english.TryGetValue(key, out var fallback) ? fallback : key;
        }
    }

    /// <summary>Switches the language of the whole application. An unknown code shows English.</summary>
    public void SetLanguage(string? code)
    {
        var target = Normalize(code);
        var currentContext = SynchronizationContext.Current;
        if (currentContext is not null)
            Interlocked.CompareExchange(ref _uiContext, currentContext, null);
        var uiContext = Volatile.Read(ref _uiContext);

        if (uiContext is not null &&
            !ReferenceEquals(uiContext, currentContext))
        {
            // A dispatcher context from a NEWER UI session (headless tests
            // recreate the application/dispatcher per test) must be adopted,
            // not treated as a background caller posting to a dead context.
            if (!IsDispatcherContext(currentContext))
            {
                uiContext.Post(
                    static state =>
                    {
                        var request = (SetLanguageRequest)state!;
                        request.Target.SetLanguage(request.Code);
                    },
                    new SetLanguageRequest(this, target));
                return;
            }

            Volatile.Write(ref _uiContext, currentContext);
        }

        var changed = _language != target;
        _language = target;
        // The notification is sent even when the language did not change: a
        // window that was built before the language was set has to catch up.
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs("Item[]"));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsPersian)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsRightToLeft)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Language)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(CurrentLanguage)));
        if (changed)
            LanguageChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Switches between English and Persian; kept for the two-language callers.</summary>
    public void SetLanguage(bool persian) => SetLanguage(persian ? "fa" : EnglishCode);

    private string Normalize(string? code)
    {
        if (string.IsNullOrWhiteSpace(code))
            return EnglishCode;
        var trimmed = code.Trim();
        return _texts.ContainsKey(trimmed) ? trimmed : EnglishCode;
    }

    // Core cannot reference the UI frameworks, so a dispatcher
    // SynchronizationContext is recognized by type name: Avalonia's
    // AvaloniaSynchronizationContext and WPF's
    // System.Windows.Threading.DispatcherSynchronizationContext.
    private static bool IsDispatcherContext(SynchronizationContext? context)
    {
        var name = context?.GetType().FullName;
        return name is not null &&
            (name.StartsWith("Avalonia", StringComparison.Ordinal) ||
             name.Contains("DispatcherSynchronizationContext", StringComparison.Ordinal));
    }

    private sealed record SetLanguageRequest(Localizer Target, string Code);

    /// <summary>The text of one key with its placeholders filled in.</summary>
    public string Format(string key, params object[] arguments) =>
        string.Format(CultureInfo.CurrentCulture, this[key], arguments);

    /// <summary>
    /// Reads every embedded locale file. A file that cannot be read is skipped
    /// rather than taken the application down; the locale tests catch it.
    /// </summary>
    private static IEnumerable<(LanguageInfo Info, Dictionary<string, string> Texts)> LoadLocales()
    {
        var assembly = typeof(Localizer).Assembly;
        foreach (var name in assembly.GetManifestResourceNames())
        {
            if (!name.StartsWith(LocaleResourcePrefix, StringComparison.Ordinal) ||
                !name.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
                continue;

            var parsed = TryLoadLocale(assembly, name);
            if (parsed is not null)
                yield return parsed.Value;
        }
    }

    private static (LanguageInfo Info, Dictionary<string, string> Texts)? TryLoadLocale(Assembly assembly, string name)
    {
        try
        {
            using var stream = assembly.GetManifestResourceStream(name);
            if (stream is null)
                return null;
            using var document = JsonDocument.Parse(stream);
            var root = document.RootElement;
            var code = root.TryGetProperty("code", out var codeValue) ? codeValue.GetString() : null;
            if (string.IsNullOrWhiteSpace(code))
                return null;

            var nativeName = root.TryGetProperty("nativeName", out var nameValue) ? nameValue.GetString() : null;
            var flag = root.TryGetProperty("flag", out var flagValue) ? flagValue.GetString() : null;
            var rightToLeft = root.TryGetProperty("rightToLeft", out var rtlValue) && rtlValue.ValueKind == JsonValueKind.True;

            var texts = new Dictionary<string, string>(StringComparer.Ordinal);
            if (root.TryGetProperty("texts", out var textsValue) &&
                textsValue.ValueKind == JsonValueKind.Object)
            {
                foreach (var entry in textsValue.EnumerateObject())
                {
                    var text = entry.Value.ValueKind == JsonValueKind.String ? entry.Value.GetString() : null;
                    if (text is not null)
                        texts[entry.Name] = text;
                }
            }

            return (new LanguageInfo(code.Trim(), nativeName ?? code, flag ?? code.Trim().ToLowerInvariant(), rightToLeft), texts);
        }
        catch (Exception)
        {
            return null;
        }
    }
}
