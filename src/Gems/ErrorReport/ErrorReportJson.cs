using System.Text.Json.Serialization;

namespace Magic.ErrorReport;

/// <summary>
/// The JSON contracts of the gem's own types, which .NET generates, for the settings store and the files.
/// </summary>
[JsonSourceGenerationOptions(IncludeFields = true, GenerationMode = JsonSourceGenerationMode.Metadata)]
[JsonSerializable(typeof(ErrorReportSettings))]
internal sealed partial class ErrorReportJson : JsonSerializerContext;
