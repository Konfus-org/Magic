using System.Text.Json.Serialization;

namespace Magic.AmbientOcclusion;

/// <summary>
/// The JSON contracts of the gem's own types, which .NET generates, for the settings store and the files.
/// </summary>
[JsonSourceGenerationOptions(IncludeFields = true, GenerationMode = JsonSourceGenerationMode.Metadata)]
[JsonSerializable(typeof(AmbientOcclusionSettings))]
internal sealed partial class Contracts : JsonSerializerContext;
