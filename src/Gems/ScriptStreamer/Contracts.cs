using System.Text.Json.Serialization;

namespace Magic.ScriptStreamer;

/// <summary>
/// The JSON contracts of the gem's own types, which .NET generates, for the settings store.
/// </summary>
[JsonSourceGenerationOptions(IncludeFields = true, GenerationMode = JsonSourceGenerationMode.Metadata)]
[JsonSerializable(typeof(PacingSettings))]
internal sealed partial class Contracts : JsonSerializerContext;
