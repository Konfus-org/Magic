using System.Text.Json.Serialization;

namespace Magic.Terrain;

/// <summary>
/// The JSON contracts of the gem's own types, which .NET generates, for the settings store and the files.
/// </summary>
[JsonSourceGenerationOptions(IncludeFields = true, GenerationMode = JsonSourceGenerationMode.Metadata)]
[JsonSerializable(typeof(Terrain))]
internal sealed partial class TerrainJson : JsonSerializerContext;
