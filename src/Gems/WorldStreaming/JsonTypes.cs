using System.Text.Json.Serialization;

namespace Magic.WorldStreaming;

/// <summary>
/// The gem's own types that the settings store holds as JSON, with the code that .NET generates for them.
/// </summary>
[JsonSourceGenerationOptions(GenerationMode = JsonSourceGenerationMode.Metadata)]
[JsonSerializable(typeof(StreamingSettings))]
internal sealed partial class JsonTypes : JsonSerializerContext;
