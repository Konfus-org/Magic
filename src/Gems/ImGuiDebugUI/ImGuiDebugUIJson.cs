using System.Text.Json.Serialization;

namespace Magic.ImGuiDebugUI;

/// <summary>
/// The JSON contracts of the gem's own types, which .NET generates, for the settings store and the files.
/// </summary>
[JsonSourceGenerationOptions(IncludeFields = true, GenerationMode = JsonSourceGenerationMode.Metadata)]
[JsonSerializable(typeof(ImGuiDebugUISettings))]
internal sealed partial class ImGuiDebugUIJson : JsonSerializerContext;
