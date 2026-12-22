using System.Text.Json.Serialization;
using Samples.ProjectName.Scripts;

namespace Samples.ProjectName;

/// <summary>
/// The JSON contracts of the project's own types, which .NET generates: here, the values of its scripts.
/// </summary>
[JsonSourceGenerationOptions(GenerationMode = JsonSourceGenerationMode.Metadata)]
[JsonSerializable(typeof(Turn))]
internal sealed partial class ProjectNameJson : JsonSerializerContext;
