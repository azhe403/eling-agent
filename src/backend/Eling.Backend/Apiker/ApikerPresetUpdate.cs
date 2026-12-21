using Eling.Core.Apiker;

namespace Eling.Backend.Apiker;

public sealed record ApikerPresetUpdate(
    bool Ok,
    bool Conflict,
    ApikerPreset? Preset);
