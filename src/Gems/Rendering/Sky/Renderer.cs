using System.Collections.Concurrent;
using System.Drawing;
using System.Numerics;
using System.Runtime.InteropServices;
using Magic.Assets;
using Magic.Ecs.Components;
using Magic.ForwardRendering;
using Magic.Graphics;
using Magic.Threading;
using Magic.Utils;

namespace Magic.Sky;

/// <summary>
/// What the sky cube takes once a frame: the scene, for its sky and its sun.
/// </summary>
public readonly record struct SkyCubeInputs(GpuScene Scene);

/// <summary>
/// What the sky behind a view takes: the view, and the scene for its sky and its sun.
/// </summary>
public readonly record struct SkyDrawInputs(ForwardView View, GpuScene Scene);

/// <summary>
/// Draws the world's sky with Godot's ProceduralSkyMaterial: once a frame into the sky cube, and behind each view.
/// </summary>
/// <remarks>
/// <para>
/// A port of <c>ProceduralSkyMaterial</c> in scene/resources/3d/sky_material.cpp of Godot, commit 7c97c297, MIT
/// (THIRD-PARTY-NOTICES.md): its setters, which turn the params into the shader's uniforms, and their defaults. The
/// shader is <c>Sky/ProceduralSky.slang</c>. The sky behind a view is a port of Bevy's skybox,
/// <c>Sky/Skybox.slang</c>.
/// </para>
/// <para>
/// The params of the world's sky material set Godot's fields, by the names of Godot's properties in camel case. A
/// param that the material leaves out takes Godot's default. Colours are linear, as Magic's colours are; Godot's
/// defaults are sRGB, and the defaults here are their linear values.
/// </para>
/// <para>
/// The sky is in nits. A colour of 1 is Godot's background intensity in physical light units, 30 000 nits, times the
/// Sky component's brightness. At night the sky darkens with the light that lights the world: the sky is multiplied by
/// the luminance of the scene's directional light over that of the full sun, 120 000 lux. Godot's sky has no day and
/// night of its own. With no directional light, the sky is black.
/// </para>
/// <para>
/// The sun or the moon draws its disc in its luminance: its illuminance over the solid angle of its disc. The sky cube
/// has no disc, as the directional light gives that light.
/// </para>
/// </remarks>
public sealed class Renderer : IRender<SkyCubeInputs, SkyCube>, IRenderFrom<SkyDrawInputs>
{
    /// <summary>
    /// Godot's default background intensity of an environment in physical light units, in nits.
    /// </summary>
    private const float BackgroundIntensityNits = 30000;

    /// <summary>
    /// The illuminance of the full sun, in lux, as <see cref="DirectionalLightMode.Sun"/> has it.
    /// </summary>
    private const float FullSunLux = 120000;

    /// <summary>
    /// The targets that each view keeps: one for each frame in flight, as the GPU provider keeps two.
    /// </summary>
    private const int TargetsPerView = 2;

    private readonly SkySettings _settings;

    private readonly IGraphicsApi _gpu;

    private readonly AssetManager _assets;

    private readonly Handle<Shader> _shader;

    private readonly Handle<Material> _defaultMaterial;

    private readonly ShaderEntry _renderCube;

    private readonly ShaderEntry _vertex;

    private readonly ShaderEntry _pixel;

    /// <summary>
    /// The materials whose loads finished on a worker, for the render thread to take.
    /// </summary>
    private readonly ConcurrentQueue<(Handle<Material> Handle, Result<Material> Loaded)> _loaded = new();

    /// <summary>
    /// The targets of each view's draw, <see cref="TargetsPerView"/> at each view's index, made again when its textures
    /// change.
    /// </summary>
    /// <remarks>
    /// The view's colour and depth are transient textures, whose ids take turns over the frames in flight, so each
    /// view keeps the targets of each.
    /// </remarks>
    private readonly List<GpuRenderTargets> _targets = [];

    /// <summary>
    /// The material whose load was started last.
    /// </summary>
    private Handle<Material> _asked;

    /// <summary>
    /// The load of <see cref="_asked"/>, once it finished.
    /// </summary>
    private Result<Material>? _material;

    /// <summary>
    /// The constants that the sky cube was drawn with.
    /// </summary>
    private SkyConstants _cubeConstants;

    /// <summary>
    /// The scene's frame in which the cube step last ran.
    /// </summary>
    private uint _cubeFrame;

    private uint _version;

    internal Renderer(SkySettings settings, AssetManager assets, IGraphicsApi gpu)
    {
        _settings = settings;
        _gpu = gpu;
        _assets = assets;
        _shader = assets.Find<Shader>("Shaders/Sky/ProceduralSky.slang");
        _defaultMaterial = assets.Find<Material>("Materials/Sky.mat");
        _renderCube = PassShaders.GetEntry(assets, "Sky/ProceduralSky", "RenderSkyCube");
        _vertex = PassShaders.GetEntry(assets, "Sky/Skybox", "skybox_vertex", ShaderStage.Vertex);
        _pixel = PassShaders.GetEntry(assets, "Sky/Skybox", "skybox_fragment", ShaderStage.Pixel);
    }

    /// <summary>
    /// Godot's default <c>sky_top_color</c>, linear.
    /// </summary>
    private static Vector3 DefaultSkyTopColor => new(0.1226f, 0.17391f, 0.26327f);

    /// <summary>
    /// Godot's default <c>sky_horizon_color</c> and <c>ground_horizon_color</c>, linear.
    /// </summary>
    private static Vector3 DefaultHorizonColor => new(0.37529f, 0.3876f, 0.40753f);

    /// <summary>
    /// Godot's default <c>ground_bottom_color</c>, linear.
    /// </summary>
    private static Vector3 DefaultGroundBottomColor => new(0.0331f, 0.02425f, 0.01593f);

    /// <summary>
    /// The cube step: the sky in all directions, drawn again only when the sky or its light changed.
    /// </summary>
    /// <returns>
    /// The sky cube, or none without a sky, while its material or shader loads, or when what it writes is not made.
    /// </returns>
    public SkyCube? Render(in RenderFrame frame, RenderGraph graph, in SkyCubeInputs input)
    {
        GpuState state = _gpu.GetState(_renderCube);
        if (state == GpuState.Failed)
            frame.Fail(RenderFailure.Shader, "The sky is not drawn", "Sky/ProceduralSky was not built.");

        if (state != GpuState.Ready || !TryCreateConstants(frame, input.Scene, out SkyConstants constants))
            return null;

        int faceSize = (int)BitOperations.RoundUpToPowerOf2((uint)Math.Clamp(_settings.CubeFaceSize, 64, 4096));
        Result<GpuTexture> cube = _gpu.GetTexture(
            new TextureDescription("Sky cube", 6 * faceSize, faceSize, GpuFormat.R16G16B16A16Sfloat)
        );
        Result<GpuBuffer> buffer = _gpu.GetBuffer(
            new BufferDescription("Sky cube constants", Marshal.SizeOf<SkyConstants>())
        );
        Result asked = Result.FindFailure(cube, buffer);
        if (!asked.Ok)
        {
            frame.Fail(RenderFailure.Resource, "The sky is not drawn", asked.Error);

            return null;
        }

        // The cube keeps what it holds while the sky stays the same and the step ran in the frame before.
        constants = constants with
        {
            Cube = cube.Value.Id,
            FaceSize = (uint)faceSize,
        };
        bool isKept = constants == _cubeConstants && input.Scene.FrameCount == _cubeFrame + 1;
        _cubeFrame = input.Scene.FrameCount;
        if (isKept)
            return new SkyCube(cube.Value, faceSize, _version);

        if (!graph.Upload(buffer.Value, [constants]))
        {
            frame.Fail(RenderFailure.Resource, "The sky is not drawn", "no room to upload.");

            return null;
        }

        graph
            .Compute("Render sky cube", _renderCube, new GpuConstants(buffer.Value.Id), ForwardStages.Lighting)
            .Reads(buffer.Value)
            .Writes(cube.Value)
            .DispatchOver(6 * faceSize, faceSize);
        _cubeConstants = constants;
        _version++;

        return new SkyCube(cube.Value, faceSize, _version);
    }

    /// <summary>
    /// The draw step: the sky over the view's lit picture, where the prepass found no surface.
    /// </summary>
    public void Render(in RenderFrame frame, RenderGraph graph, in SkyDrawInputs input)
    {
        if (_gpu.GetState(_vertex, _pixel) == GpuState.Failed)
        {
            frame.Fail(RenderFailure.Shader, "The sky is not drawn", "Sky/Skybox was not built.");

            return;
        }

        if (!TryCreateConstants(frame, input.Scene, out SkyConstants constants))
            return;

        ForwardView view = input.View;
        Result<GpuBuffer> buffer = _gpu.GetBuffer(
            new BufferDescription("Sky constants", Marshal.SizeOf<SkyConstants>()),
            view.Index
        );
        Result<GpuBuffer> indices = _gpu.GetBuffer(
            new BufferDescription("Sky indices", 16, BufferUsages.Index | BufferUsages.Storage)
        );
        Result asked = Result.FindFailure(buffer, indices);
        if (!asked.Ok)
        {
            frame.Fail(RenderFailure.Resource, "The sky is not drawn", asked.Error);

            return;
        }

        // Bevy's full-screen triangle: three vertices, whose indices are their own.
        if (!graph.Upload(buffer.Value, [constants]) || !graph.Upload<uint>(indices.Value, [0, 1, 2, 0]))
        {
            frame.Fail(RenderFailure.Resource, "The sky is not drawn", "no room to upload.");

            return;
        }

        GpuConstants header = new(buffer.Value.Id, view.View.Id);
        graph
            .Draw(
                "Draw sky",
                new DrawShaders(_vertex, _pixel) { Depth = DepthMode.Test, Cull = CullMode.None },
                GetTargets(view),
                header,
                ForwardStages.Sky
            )
            .Reads(buffer.Value, view.View)
            .DrawIndexed(
                indices.Value,
                [
                    new IndexedDraw
                    {
                        Scissor = new Rectangle(Point.Empty, view.Size),
                        Constants = header,
                        IndexCount = 3,
                    },
                ]
            );
    }

    /// <summary>
    /// The colour param <paramref name="name"/> of <paramref name="material"/>, or <paramref name="fallback"/>.
    /// </summary>
    private static Vector3 GetColor(Material material, string name, Vector3 fallback) =>
        material.Params.TryGetValue(name, out MaterialParam? param) ? new Vector3(param.R, param.G, param.B) : fallback;

    /// <summary>
    /// The number param <paramref name="name"/> of <paramref name="material"/>, or <paramref name="fallback"/>.
    /// </summary>
    private static float GetScalar(Material material, string name, float fallback) =>
        material.Params.TryGetValue(name, out MaterialParam? param) ? param.X : fallback;

    /// <summary>
    /// The luminance of a linear colour, by the weights of Rec. 709.
    /// </summary>
    private static float GetLuminance(Vector3 color) => Vector3.Dot(color, new Vector3(0.2126f, 0.7152f, 0.0722f));

    /// <summary>
    /// Godot's uniforms of <paramref name="material"/>, as the setters of <c>ProceduralSkyMaterial</c> write them, and
    /// the light of the sky and of <paramref name="sun"/>.
    /// </summary>
    private static SkyConstants CreateConstants(Material material, float brightness, SceneSun? sun)
    {
        float skyEnergy = GetScalar(material, "skyEnergyMultiplier", 1);
        float groundEnergy = GetScalar(material, "groundEnergyMultiplier", 1);

        // The night: the sky darkens with the light that lights the world.
        float night = sun is { } light ? GetLuminance(light.Illuminance) / FullSunLux : 0;
        SkyConstants constants = new()
        {
            SkyTopColor = GetColor(material, "skyTopColor", DefaultSkyTopColor) * skyEnergy,
            SkyHorizonColor = GetColor(material, "skyHorizonColor", DefaultHorizonColor) * skyEnergy,

            // The 0.6 and the 1.6 / curve^1.4 are Godot's: "an ad hoc adjustment because the curve used to be in
            // calculated in angles and now uses cosines".
            InvSkyCurve = 0.6f / GetScalar(material, "skyCurve", 0.15f),
            GroundBottomColor = GetColor(material, "groundBottomColor", DefaultGroundBottomColor) * groundEnergy,
            GroundHorizonColor = GetColor(material, "groundHorizonColor", DefaultHorizonColor) * groundEnergy,
            InvGroundCurve = 0.6f / GetScalar(material, "groundCurve", 0.02f),
            SunAngleMax = MathF.Cos(GetScalar(material, "sunAngleMax", 30) * (MathF.PI / 180)),
            InvSunCurve = 1.6f / MathF.Pow(GetScalar(material, "sunCurve", 0.15f), 1.4f),
            Exposure = GetScalar(material, "energyMultiplier", 1),
            LuminanceMultiplier = BackgroundIntensityNits * brightness * night,
        };

        // A light alone is nothing in the sky: only the sun and the moon draw their disc and halo.
        if (sun is not { Mode: not DirectionalLightMode.Default } disc)
            return constants;

        // The disc's solid angle is 2 pi (1 - cos half) = 4 pi sin^2(half / 2), which keeps its precision for a small
        // disc.
        float half = disc.AngularSize / 2;
        float sinQuarter = MathF.Sin(half / 2);
        float solidAngle = 4 * MathF.PI * sinQuarter * sinQuarter;
        float luminance = GetLuminance(disc.Illuminance);

        return constants with
        {
            Light0Direction = disc.DirectionToLight,
            Light0Size = half,
            Light0Color = luminance > 0 ? disc.Illuminance / luminance : Vector3.Zero,
            Light0Enabled = 1,
            Light0Luminance = disc.Illuminance / solidAngle,
        };
    }

    /// <summary>
    /// Takes in the materials that loaded, and gets the load of <paramref name="material"/>, or null while it loads.
    /// The first ask starts to load it.
    /// </summary>
    private Result<Material>? GetMaterial(Handle<Material> material)
    {
        while (_loaded.TryDequeue(out (Handle<Material> Handle, Result<Material> Loaded) done))
        {
            if (done.Handle == _asked)
                _material = done.Loaded;
        }

        if (material == _asked)
            return _material;

        _asked = material;
        _material = null;
        LoadAsync(material).FireAndForget();

        return null;
    }

    /// <summary>
    /// The sky's constants for <paramref name="scene"/>, without the cube, or false without a sky and while its
    /// material loads. A material that failed or is not a procedural sky tells the frame.
    /// </summary>
    private bool TryCreateConstants(in RenderFrame frame, in GpuScene scene, out SkyConstants constants)
    {
        constants = default;
        if (scene.Sky is not { } sky)
            return false;

        // With no material, the sky is Godot's default.
        Handle<Material> handle = sky.Material == Handle<Material>.None ? _defaultMaterial : sky.Material;
        if (GetMaterial(handle) is not { } loaded)
            return false;

        if (!loaded.Ok)
        {
            frame.Fail(RenderFailure.Sky, "The sky is not drawn", loaded.Error);

            return false;
        }

        if (loaded.Value.Shader != _shader)
        {
            frame.Fail(RenderFailure.Sky, "The sky is not drawn", "its material's shader is not Sky/ProceduralSky.");

            return false;
        }

        constants = CreateConstants(loaded.Value, sky.Brightness, scene.Sun);

        return true;
    }

    /// <summary>
    /// The targets of <paramref name="view"/>'s draw: its lit picture, and its prepass depth to test against.
    /// </summary>
    private GpuRenderTargets GetTargets(in ForwardView view)
    {
        int first = view.Index * TargetsPerView;
        while (_targets.Count < first + TargetsPerView)
        {
            _targets.Add(default);
        }

        for (int i = first; i < first + TargetsPerView; i++)
        {
            GpuRenderTargets kept = _targets[i];
            if (
                !kept.Colors.IsDefaultOrEmpty
                && kept.Colors[0].Texture == view.Color
                && kept.Depth is { } depth
                && depth.Texture == view.Depth
            )
                return kept;
        }

        GpuRenderTargets targets = new()
        {
            Colors = [new GpuTarget { Texture = view.Color }],
            Depth = new GpuTarget { Texture = view.Depth },
        };
        _targets[first + (int)(view.FrameCount % TargetsPerView)] = targets;

        return targets;
    }

    private async Task LoadAsync(Handle<Material> material) =>
        _loaded.Enqueue(
            (material, await _assets.LoadAsync(material, null, CancellationToken.None).ConfigureAwait(false))
        );
}

/// <summary>
/// The twin of <c>SkyConstants</c> in <c>Sky/ProceduralSky.slang</c>: Godot's uniforms, the light, and the cube.
/// </summary>
[StructLayout(LayoutKind.Sequential, Pack = 4)]
internal record struct SkyConstants
{
    public Vector3 SkyTopColor;
    public float InvSkyCurve;
    public Vector3 SkyHorizonColor;
    public float InvGroundCurve;
    public Vector3 GroundBottomColor;

    /// <summary>
    /// The cosine of the angle from the light at which its halo starts.
    /// </summary>
    public float SunAngleMax;

    public Vector3 GroundHorizonColor;
    public float InvSunCurve;

    /// <summary>
    /// The unit direction towards the light.
    /// </summary>
    public Vector3 Light0Direction;

    /// <summary>
    /// The half angle of the light's disc, in radians.
    /// </summary>
    public float Light0Size;

    /// <summary>
    /// The light's colour with a luminance of 1.
    /// </summary>
    public Vector3 Light0Color;

    public uint Light0Enabled;

    /// <summary>
    /// The luminance of the light's disc, in nits.
    /// </summary>
    public Vector3 Light0Luminance;

    public float Exposure;

    /// <summary>
    /// Nits for a colour of 1.
    /// </summary>
    public float LuminanceMultiplier;

    public uint Cube;
    public uint FaceSize;
}
