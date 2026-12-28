using System.Text.Json.Serialization;

namespace Magic.PrefabImporter;

/// <summary>
/// The gem's own types that the settings store and the files hold as JSON, with the code that .NET generates for them.
/// </summary>
[JsonSourceGenerationOptions(IncludeFields = true, GenerationMode = JsonSourceGenerationMode.Metadata)]
[JsonSerializable(typeof(PrefabFile))]
internal sealed partial class JsonTypes : JsonSerializerContext;
