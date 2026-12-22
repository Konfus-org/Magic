using System.Text.Json.Serialization;
using Magic.Platform;

namespace Magic.SdlPlatform;

/// <summary>
/// The JSON contracts of the gem's own types, which .NET generates, for the settings store and the files.
/// </summary>
[JsonSourceGenerationOptions(IncludeFields = true, GenerationMode = JsonSourceGenerationMode.Metadata)]
[JsonSerializable(typeof(SdlPlatformSettings))]
[JsonSerializable(typeof(IWindow))]
internal sealed partial class SdlPlatformJson : JsonSerializerContext;
