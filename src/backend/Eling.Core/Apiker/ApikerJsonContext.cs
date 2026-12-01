using System.Text.Json.Serialization;

namespace Eling.Core.Apiker;

/// <summary>Source-generated JSON metadata for the persisted Apiker types.</summary>
[JsonSourceGenerationOptions(WriteIndented = true)]
[JsonSerializable(typeof(ApikerSnapshot))]
[JsonSerializable(typeof(ApikerConfig))]
[JsonSerializable(typeof(ApikerModule))]
[JsonSerializable(typeof(ApikerRequest))]
[JsonSerializable(typeof(ApikerEnvironment))]
[JsonSerializable(typeof(ApikerSpecSource))]
[JsonSerializable(typeof(ApikerScratchEntry))]
[JsonSerializable(typeof(ApikerModuleNode))]
[JsonSerializable(typeof(ApikerRunResult))]
public sealed partial class ApikerJsonContext : JsonSerializerContext;
