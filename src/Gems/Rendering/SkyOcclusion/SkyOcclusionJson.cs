using System.Text.Json.Serialization;

namespace Magic.SkyOcclusion;

/// <summary>
/// The JSON contracts of the gem's own types, which .NET generates, for the settings store and the files.
/// </summary>
[JsonSourceGenerationOptions(IncludeFields = true, GenerationMode = JsonSourceGenerationMode.Metadata)]
[JsonSerializable(typeof(SkyOcclusionSettings))]
internal sealed partial class SkyOcclusionJson : JsonSerializerContext;
