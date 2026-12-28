using System.Text.Json.Serialization;

namespace Magic.Bridge;

/// <summary>
/// The messages as JSON, in the names of the protocol, with the code that .NET generates for them.
/// </summary>
[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
)]
[JsonSerializable(typeof(Request))]
[JsonSerializable(typeof(InitializeParams))]
[JsonSerializable(typeof(RunParams))]
[JsonSerializable(typeof(Reply<InitializeResult>))]
[JsonSerializable(typeof(Reply<Done>))]
[JsonSerializable(typeof(Failure))]
[JsonSerializable(typeof(Notification<LogParams>))]
internal sealed partial class JsonTypes : JsonSerializerContext;
