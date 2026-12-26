namespace Eling.Desktop.Tests;

/// <summary>
/// Tests that create Avalonia controls. Avalonia keeps process-wide pools that expect one UI
/// thread, so two such tests at once fail now and then with "Stack empty".
/// </summary>
[CollectionDefinition(Name)]
public sealed class AvaloniaCollection
{
    public const string Name = "Avalonia";
}
