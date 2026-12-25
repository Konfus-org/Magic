using System.Text.Json.Serialization;
using Samples.ProjectName.Scripts;

namespace Samples.ProjectName;

/// <summary>
/// The project's own types that Magic holds as JSON, with the code that .NET generates for them: here, its scripts.
/// </summary>
[JsonSourceGenerationOptions(GenerationMode = JsonSourceGenerationMode.Metadata)]
[JsonSerializable(typeof(Turn))]
internal sealed partial class JsonTypes : JsonSerializerContext;
