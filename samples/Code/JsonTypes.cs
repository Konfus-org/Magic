using System.Text.Json.Serialization;
using Magic.Samples.Code.Scripts;

namespace Magic.Samples.Code;

/// <summary>
/// The samples' own types that the settings store, the files and the values of the scripts hold as JSON, with the code
/// that .NET generates for them.
/// </summary>
[JsonSourceGenerationOptions(IncludeFields = true, GenerationMode = JsonSourceGenerationMode.Metadata)]
[JsonSerializable(typeof(Day))]
[JsonSerializable(typeof(CameraController))]
[JsonSerializable(typeof(DayCycle))]
[JsonSerializable(typeof(Flicker))]
[JsonSerializable(typeof(Glide))]
[JsonSerializable(typeof(SlideCycle))]
[JsonSerializable(typeof(Spin))]
internal sealed partial class JsonTypes : JsonSerializerContext;
