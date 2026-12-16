namespace Eling.Core.Apiker;

/// <summary>The one reimport schedule a module's URL sources share.</summary>
public sealed record ApikerEffectiveSchedule(
    bool Enabled,
    int IntervalMinutes);
