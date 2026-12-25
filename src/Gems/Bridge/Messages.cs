using System.Text.Json;
using System.Text.Json.Serialization;

namespace Magic.Bridge;

/// <summary>
/// A message of the owner, as JSON-RPC 2.0.
/// </summary>
/// <remarks>
/// With no <paramref name="Id"/>, it is a notification, which gets no answer.
/// </remarks>
internal sealed record Request(JsonElement? Id, string? Method, JsonElement? Params);

/// <summary>
/// What <c>initialize</c> gives: the frames that the owner offers to take, when it wants them.
/// </summary>
internal sealed record InitializeParams(FrameOffer? Frames);

internal sealed record FrameOffer(string? Pipe, string[]? Transports);

/// <summary>
/// What <c>console/run</c> gives: a line for the CLI, as <c>{"line":"query gems"}</c>.
/// </summary>
internal sealed record RunParams(string? Line);

/// <summary>
/// A message to the owner.
/// </summary>
internal abstract record Message
{
    public string Jsonrpc { get; } = "2.0";
}

internal sealed record Reply<TResult>(
    [property: JsonIgnore(Condition = JsonIgnoreCondition.Never)] JsonElement? Id,
    TResult Result
) : Message;

internal sealed record Failure(
    [property: JsonIgnore(Condition = JsonIgnoreCondition.Never)] JsonElement? Id,
    RpcError Error
) : Message;

internal sealed record RpcError(int Code, string Message);

internal sealed record Notification<TParams>(string Method, TParams Params) : Message;

/// <summary>
/// The answer to <c>initialize</c>.
/// </summary>
internal sealed record InitializeResult(int ProtocolVersion, EngineInfo Engine, Capabilities Capabilities);

internal sealed record EngineInfo(string Name, string Version);

internal sealed record Capabilities(FrameCapability? Frames);

internal sealed record FrameCapability(string Transport);

internal sealed record LogParams(string Level, string Message);

/// <summary>
/// The result of a request that gives nothing back.
/// </summary>
internal sealed record Done;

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
