using System.Text.Json.Serialization;

namespace Eling.Core.Apiker;

[JsonSourceGenerationOptions(WriteIndented = true)]
[JsonSerializable(typeof(List<ApikerPreset>))]
public sealed partial class ApikerPresetJsonContext : JsonSerializerContext;
