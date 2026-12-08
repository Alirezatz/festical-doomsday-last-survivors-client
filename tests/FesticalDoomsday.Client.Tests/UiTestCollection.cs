namespace FesticalDoomsday.Client.Tests;

/// <summary>
/// Serializes every UI test class (Avalonia headless sessions and the WPF STA
/// renderer). These tests share process-wide state — the Localizer singleton,
/// Skia/headless platform state, and the WPF dispatcher — so running them in
/// parallel made golden renders time out or capture other tests' state.
/// </summary>
[CollectionDefinition("UiTests", DisableParallelization = true)]
public sealed class UiTestCollectionDefinition
{
}
