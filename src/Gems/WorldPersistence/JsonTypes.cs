using System.Text.Json.Serialization;

namespace Magic.WorldPersistence;

// The types that a save holds as JSON, with the code that .NET generates for them.
[JsonSourceGenerationOptions(IncludeFields = true, GenerationMode = JsonSourceGenerationMode.Metadata)]
[JsonSerializable(typeof(SaveData))]
internal sealed partial class JsonTypes : JsonSerializerContext;
