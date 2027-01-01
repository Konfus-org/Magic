using System.Collections.Immutable;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Magic.Debugging;
using Magic.Ecs;
using Magic.Ecs.Components;
using Magic.Graphics.Gpu;
using Magic.Graphics.Output;
using Magic.Graphics.Views;
using Magic.Media;
using Magic.Platform;
using Magic.Projects;
using Magic.Resources.Components;
using Magic.Worlds;

namespace Magic;

/// <summary>
/// Core's own types that JSON holds, with the code that .NET generates for them: each type that Core reads or writes,
/// and the types that they hold.
/// </summary>
/// <remarks>
/// A type that Core reads only by its <see cref="Type"/>, such as a component or a setting, is listed here, as the
/// generator cannot find it from a call.
/// </remarks>
[JsonSourceGenerationOptions(IncludeFields = true, GenerationMode = JsonSourceGenerationMode.Metadata)]
[JsonSerializable(typeof(object))]
[JsonSerializable(typeof(string))]
[JsonSerializable(typeof(JsonElement))]
[JsonSerializable(typeof(JsonObject))]
[JsonSerializable(typeof(Dictionary<string, JsonElement>))]
[JsonSerializable(typeof(SortedDictionary<string, JsonElement>))]
[JsonSerializable(typeof(ImmutableArray<string>))]
[JsonSerializable(typeof(Project))]
[JsonSerializable(typeof(SaveData))]
[JsonSerializable(typeof(Entity))]
[JsonSerializable(typeof(IComponent))]
[JsonSerializable(typeof(Ambiance))]
[JsonSerializable(typeof(Camera))]
[JsonSerializable(typeof(Contacts))]
[JsonSerializable(typeof(DirectionalLight))]
[JsonSerializable(typeof(Owner))]
[JsonSerializable(typeof(Physics))]
[JsonSerializable(typeof(PointLight))]
[JsonSerializable(typeof(PostProcessing))]
[JsonSerializable(typeof(RectLight))]
[JsonSerializable(typeof(Reflection))]
[JsonSerializable(typeof(Renderer))]
[JsonSerializable(typeof(ScriptContainer))]
[JsonSerializable(typeof(Sky))]
[JsonSerializable(typeof(Sound))]
[JsonSerializable(typeof(SpawnedPart))]
[JsonSerializable(typeof(SpotLight))]
[JsonSerializable(typeof(Tags))]
[JsonSerializable(typeof(Transform))]
[JsonSerializable(typeof(Volume))]
[JsonSerializable(typeof(MaterialOverrides))]
[JsonSerializable(typeof(MaterialSlots))]
[JsonSerializable(typeof(MaterialSet))]
[JsonSerializable(typeof(MaterialParam))]
[JsonSerializable(typeof(AssetHandle<Material>))]
[JsonSerializable(typeof(Audio))]
[JsonSerializable(typeof(Curve))]
[JsonSerializable(typeof(Domain))]
[JsonSerializable(typeof(Font))]
[JsonSerializable(typeof(Icon))]
[JsonSerializable(typeof(Material))]
[JsonSerializable(typeof(Model))]
[JsonSerializable(typeof(Prefab))]
[JsonSerializable(typeof(RenderTexture))]
[JsonSerializable(typeof(Shader))]
[JsonSerializable(typeof(Texture))]
[JsonSerializable(typeof(TextureImport))]
[JsonSerializable(typeof(ModelImport))]
[JsonSerializable(typeof(FontImport))]
[JsonSerializable(typeof(DebugViews))]
[JsonSerializable(typeof(LogFileSettings))]
[JsonSerializable(typeof(OutputSettings))]
[JsonSerializable(typeof(TextureSettings))]
[JsonSerializable(typeof(UpscalingSettings))]
[JsonSerializable(typeof(ViewSettings))]
[JsonSerializable(typeof(IWindow))]
[JsonSerializable(typeof(IWorldSettings))]
internal sealed partial class JsonTypes : JsonSerializerContext;
