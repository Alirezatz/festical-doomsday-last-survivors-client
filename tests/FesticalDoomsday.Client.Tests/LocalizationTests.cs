using System.Text.RegularExpressions;
using Avalonia.Controls;
using System.IO;
using System.Text.Json;
using FesticalDoomsday.Client.Services;
using FesticalDoomsday.Client.Views;

namespace FesticalDoomsday.Client.Tests;

public class LocalizationTests
{
    [Fact]
    public void SetLanguage_RaisesLanguageChangedAndUpdatesText()
    {
        var localizer = Localizer.Instance;
        var raised = false;
        EventHandler handler = (_, _) => raised = true;
        localizer.LanguageChanged += handler;
        try
        {
            localizer.SetLanguage(true);
            Assert.True(localizer.IsPersian);

            raised = false;
            localizer.SetLanguage(false);

            Assert.True(raised);
            Assert.False(localizer.IsPersian);
            Assert.Equal("Close", localizer["CloseWindow"]);
        }
        finally
        {
            localizer.LanguageChanged -= handler;
            localizer.SetLanguage(false);
        }
    }

    [Fact]
    public void SetLanguage_ByCode_SwitchesAnyLanguageAndReportsDirection()
    {
        var localizer = new Localizer();
        localizer.SetLanguage("ru");
        Assert.Equal("ru", localizer.Language);
        Assert.False(localizer.IsRightToLeft);

        localizer.SetLanguage("ar");
        Assert.True(localizer.IsRightToLeft);
        Assert.False(localizer.IsPersian);

        // Persian keeps reading from the right; English from the left.
        localizer.SetLanguage("fa");
        Assert.True(localizer.IsRightToLeft);
        localizer.SetLanguage("en");
        Assert.False(localizer.IsRightToLeft);
    }

    [Fact]
    public void SetLanguage_UnknownCode_FallsBackToEnglish()
    {
        var localizer = new Localizer();
        localizer.SetLanguage("xx");
        Assert.Equal("en", localizer.Language);
        localizer.SetLanguage(null);
        Assert.Equal("en", localizer.Language);
    }

    [Fact]
    public void UnknownKey_ShowsTheKeyItself()
    {
        var localizer = new Localizer();
        Assert.Equal("NoSuchKey", localizer["NoSuchKey"]);
        Assert.Equal(string.Empty, localizer[""]);
    }

    // A SynchronizationContext that only runs posted work when Pump() is
    // called, standing in for a UI dispatcher context. Tests install it as
    // Current so Localizer captures it as the UI context.
    private class QueuedSynchronizationContext : SynchronizationContext
    {
        private readonly Queue<(SendOrPostCallback Callback, object? State)> _queue = new();

        public int PendingCount
        {
            get { lock (_queue) return _queue.Count; }
        }

        public override void Post(SendOrPostCallback d, object? state)
        {
            lock (_queue) _queue.Enqueue((d, state));
        }

        public void Pump()
        {
            while (true)
            {
                (SendOrPostCallback Callback, object? State) item;
                lock (_queue)
                {
                    if (_queue.Count == 0)
                        return;
                    item = _queue.Dequeue();
                }

                var previous = SynchronizationContext.Current;
                SynchronizationContext.SetSynchronizationContext(this);
                try
                {
                    item.Callback(item.State);
                }
                finally
                {
                    SynchronizationContext.SetSynchronizationContext(previous);
                }
            }
        }
    }

    // Named like WPF's System.Windows.Threading.DispatcherSynchronizationContext:
    // Localizer cannot reference WPF, so it recognizes dispatcher contexts by
    // type name. This fake exercises that recognition.
    private sealed class FakeDispatcherSynchronizationContext : QueuedSynchronizationContext;

    [Fact]
    public void SetLanguage_FromOtherContext_PostsWorkToCapturedContextAndAppliesToThisInstance()
    {
        var localizer = new Localizer();
        var uiContext = new QueuedSynchronizationContext();
        var otherContext = new QueuedSynchronizationContext();
        var raised = 0;
        localizer.LanguageChanged += (_, _) => raised++;
        var original = SynchronizationContext.Current;
        try
        {
            SynchronizationContext.SetSynchronizationContext(uiContext);
            localizer.SetLanguage(true);
            Assert.True(localizer.IsPersian);
            localizer.SetLanguage(false);
            Assert.False(localizer.IsPersian);
            raised = 0;

            SynchronizationContext.SetSynchronizationContext(otherContext);
            localizer.SetLanguage(true);

            // Not applied inline: the change is posted to the captured context.
            Assert.False(localizer.IsPersian);
            Assert.Equal(0, raised);
            Assert.Equal(1, uiContext.PendingCount);

            uiContext.Pump();

            Assert.True(localizer.IsPersian);
            Assert.Equal(1, raised);
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(original);
        }
    }

    [Fact]
    public void SetLanguage_FromNewDispatcherContext_AdoptsItAndRaisesInline()
    {
        var localizer = new Localizer();
        var firstContext = new QueuedSynchronizationContext();
        var dispatcherContext = new FakeDispatcherSynchronizationContext();
        var original = SynchronizationContext.Current;
        try
        {
            SynchronizationContext.SetSynchronizationContext(firstContext);
            localizer.SetLanguage(true);
            Assert.True(localizer.IsPersian);

            // A newer UI session (a recreated dispatcher) must be adopted and
            // raise inline, not post to the previous session's context.
            SynchronizationContext.SetSynchronizationContext(dispatcherContext);
            localizer.SetLanguage(false);

            Assert.False(localizer.IsPersian);
            Assert.Equal(0, firstContext.PendingCount);
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(original);
        }
    }

    // ---- the locale files themselves -------------------------------------

    private static readonly Regex Placeholder = new(@"\{\d+(?:,[^}]*)?(?::[^}]*)?\}", RegexOptions.Compiled);

    internal static string AssetsDirectory()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null &&
               !Directory.Exists(Path.Combine(directory.FullName, "Assets", "Locales")) &&
               !Directory.Exists(Path.Combine(directory.FullName, "src", "FesticalDoomsday.Client.Core", "Assets", "Locales")))
            directory = directory.Parent;
        Assert.NotNull(directory);
        var assets = Path.Combine(directory!.FullName, "Assets");
        return Directory.Exists(Path.Combine(assets, "Locales"))
            ? assets
            : Path.Combine(directory.FullName, "src", "FesticalDoomsday.Client.Core", "Assets");
    }

    internal static string ClientAssetsDirectory()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null &&
               !Directory.Exists(Path.Combine(directory.FullName, "src", "FesticalDoomsday.Client", "Assets", "Flags")))
            directory = directory.Parent;
        Assert.NotNull(directory);
        return Path.Combine(directory!.FullName, "src", "FesticalDoomsday.Client", "Assets");
    }

    internal static Dictionary<string, string> ReadTexts(string path)
    {
        using var document = JsonDocument.Parse(File.ReadAllText(path));
        return document.RootElement.GetProperty("texts").EnumerateObject()
            .ToDictionary(entry => entry.Name, entry => entry.Value.GetString() ?? string.Empty, StringComparer.Ordinal);
    }

    internal static IEnumerable<string> MissingPlaceholders(string english, string translated)
    {
        var expected = Placeholder.Matches(english).Select(m => m.Value).Order(StringComparer.Ordinal).ToArray();
        var actual = Placeholder.Matches(translated).Select(m => m.Value).Order(StringComparer.Ordinal).ToArray();
        return expected.Length == actual.Length && expected.SequenceEqual(actual)
            ? Array.Empty<string>()
            : new[] { $"{string.Join(",", expected)} vs {string.Join(",", actual)}" };
    }

    public static TheoryData<string> LocaleFiles()
    {
        var data = new TheoryData<string>();
        foreach (var path in Directory.GetFiles(Path.Combine(AssetsDirectory(), "Locales"), "*.json"))
            data.Add(Path.GetFileName(path));
        return data;
    }

    [Theory]
    [MemberData(nameof(LocaleFiles))]
    public void LocaleFile_DescribesItselfAndKeepsEveryPlaceholder(string file)
    {
        var assets = AssetsDirectory();
        using var document = JsonDocument.Parse(File.ReadAllText(Path.Combine(assets, "Locales", file)));
        var root = document.RootElement;

        var code = root.GetProperty("code").GetString()!;
        Assert.Equal(Path.GetFileNameWithoutExtension(file), code);
        Assert.Equal(code, code.Trim());
        Assert.False(string.IsNullOrWhiteSpace(root.GetProperty("nativeName").GetString()));
        Assert.False(string.IsNullOrWhiteSpace(root.GetProperty("flag").GetString()));

        var english = ReadTexts(Path.Combine(assets, "Locales", "en.json"));
        var texts = ReadTexts(Path.Combine(assets, "Locales", file));
        var problems = new List<string>();

        foreach (var (key, text) in texts)
        {
            if (!english.ContainsKey(key))
                problems.Add($"{key}: not a key of en.json");
            if (string.IsNullOrWhiteSpace(text) && !string.IsNullOrWhiteSpace(english.GetValueOrDefault(key)))
                problems.Add($"{key}: empty");
            if (english.TryGetValue(key, out var source))
                foreach (var problem in MissingPlaceholders(source, text))
                    problems.Add($"{key}: placeholders {problem}");
        }

        // A language may lag behind a new key (English shows then), never lead.
        Assert.True(problems.Count == 0, string.Join(Environment.NewLine, problems));
    }

    [Fact]
    public void EveryLanguage_ShowsUpInThePickerWithItsOwnFlag()
    {
        var languages = new Localizer().Languages;
        var codes = languages.Select(language => language.Code).ToArray();

        Assert.Equal(new[] { "en", "fa", "ar", "id", "ru" }, codes.Take(5));
        Assert.Equal(codes.Length, codes.Distinct(StringComparer.OrdinalIgnoreCase).Count());
        Assert.Contains(languages, language => language.Code == "ar" && language.IsRightToLeft);
        Assert.Contains(languages, language => language.Code == "fa" && language.IsRightToLeft);
        Assert.All(languages.Where(language => language.Code is not ("fa" or "ar")),
            language => Assert.False(language.IsRightToLeft));

        var flags = Path.Combine(ClientAssetsDirectory(), "Flags");
        var missing = languages.Where(language => !File.Exists(Path.Combine(flags, language.Flag + ".png")))
            .Select(language => language.Code);
        Assert.Empty(missing);
    }
}
