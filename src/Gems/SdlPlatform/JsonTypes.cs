using System.Text.Json.Serialization;
using Magic.Platform;

namespace Magic.SdlPlatform;

/// <summary>
/// The gem's own types that the settings store and the files hold as JSON, with the code that .NET generates for them.
/// </summary>
[JsonSourceGenerationOptions(IncludeFields = true, GenerationMode = JsonSourceGenerationMode.Metadata)]
[JsonSerializable(typeof(SdlPlatformSettings))]
[JsonSerializable(typeof(InputSettings))]
[JsonSerializable(typeof(IWindow))]
internal sealed partial class JsonTypes : JsonSerializerContext;
