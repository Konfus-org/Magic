using System.Text.Json.Serialization;
using Magic.Landscape.Resources.Components;

namespace Magic.Landscape;

// The gem's own types that the settings store and the files hold as JSON, with the code that .NET generates for them.
[JsonSourceGenerationOptions(IncludeFields = true, GenerationMode = JsonSourceGenerationMode.Metadata)]
[JsonSerializable(typeof(Terrain))]
internal sealed partial class JsonTypes : JsonSerializerContext;
