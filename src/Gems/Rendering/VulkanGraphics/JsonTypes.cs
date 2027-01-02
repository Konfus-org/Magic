using System.Text.Json.Serialization;

namespace Magic.VulkanGraphics;

// The gem's own types that the settings store and the files hold as JSON, with the code that .NET generates for them.
[JsonSourceGenerationOptions(IncludeFields = true, GenerationMode = JsonSourceGenerationMode.Metadata)]
[JsonSerializable(typeof(ValidationSettings))]
[JsonSerializable(typeof(VulkanGraphicsSettings))]
internal sealed partial class JsonTypes : JsonSerializerContext;
