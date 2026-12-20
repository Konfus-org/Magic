using System.Drawing;
using System.Numerics;
using Magic.DeferredRendering;
using Magic.Ecs.Components;
using Magic.Graphics.Api;
using Magic.Graphics.Graph;
using Magic.Graphics.Steps;
using Magic.Graphics.Views;
using Magic.Graphics.Worlds;
using Magic.Media;
using Magic.Utils;

namespace Magic.Sky;

/// <summary>
/// Draws the world's sky with Godot's ProceduralSkyMaterial: once a frame into the sky cube, which it filters into the
/// light that the surfaces get from the sky, and behind each view.
/// </summary>
/// <remarks>
/// <para>
/// A port of <c>ProceduralSkyMaterial</c> in scene/resources/3d/sky_material.cpp of Godot, commit 7c97c297, MIT
/// (THIRD-PARTY-NOTICES.md): its setters, which turn the params into the shader's uniforms, and their defaults. The
/// shader is <c>Sky/ProceduralSky.slang</c>. The sky behind a view is a port of Bevy's skybox,
/// <c>Sky/Skybox.slang</c>. The sky cube and its filter are in <see cref="SkyLight"/>.
/// </para>
/// <para>
/// The params of the world's sky material set Godot's fields, by the names of Godot's properties in camel case. A
/// param that the material leaves out takes Godot's default. Colours are linear, as Magic's colours are; Godot's
/// defaults are sRGB, and the defaults here are their linear values.
/// </para>
/// <para>
/// The sky is in nits. A colour of 1 is Godot's background intensity in physical light units, 30 000 nits, times the
/// Sky component's brightness. At night the sky darkens with the light that lights the world: the sky is multiplied by
/// the luminance of the world's directional light over that of the full sun, 120 000 lux. Godot's sky has no day and
/// night of its own. With no directional light, the sky is black.
/// </para>
/// <para>
/// The sun or the moon draws its disc in its luminance: its illuminance over the solid angle of its disc. The sky cube
/// has no disc, as the directional light gives that light.
/// </para>
/// </remarks>
public sealed class Renderer : IRender<GpuWorld, EnvironmentLight>, IRenderFrom<SkyDrawInputs>
{
    /// <summary>
    /// What a frame lacks when the sky's material does not load or is not a sky: the line of the failure banner.
    /// </summary>
    private const string NotDrawn = "The sky is not drawn";

    /// <summary>
    /// Godot's default background intensity of an environment in physical light units, in nits.
    /// </summary>
    private const float BackgroundIntensityNits = 30000;

    /// <summary>
    /// The illuminance of the full sun, in lux, as <see cref="DirectionalLightMode.Sun"/> has it. Magic\'s own round
    /// value, a little under the solar illuminance constant of about 128 000 lux (Wikipedia, "Sunlight").
    /// </summary>
    private const float FullSunLux = 120000;

    private readonly Assets _assets;

    private readonly AssetHandle<Shader> _shader;

    private readonly AssetHandle<Material> _defaultMaterial;

    /// <summary>
    /// The shaders of the sky behind a view. The triangle is at depth 0, so the test lets it draw only where the
    /// prepass found no surface.
    /// </summary>
    private readonly DrawShaders _shaders;

    private readonly SkyLight _light;

    /// <summary>
    /// The material whose load was started last.
    /// </summary>
    private AssetHandle<Material> _asked;

    /// <summary>
    /// The load of <see cref="_asked"/>, or null before the first ask.
    /// </summary>
    private Task<Result<Material>>? _material;

    /// <summary>
    /// What the load of <see cref="_asked"/> gave, once it ended, with the text of a failure made one time.
    /// </summary>
    private Result<Material>? _loaded;

    /// <summary>
    /// The constants that <see cref="CreateConstants"/> made last, and what it made them from: the material, the
    /// version of its params, the sky's brightness and the sun.
    /// </summary>
    private (SkyConstants Constants, Material Material, long Params, float Brightness, Sun? Sun)? _made;

    internal Renderer(Assets assets)
    {
        _assets = assets;
        _shader = assets.Find<Shader>("Sky/ProceduralSky.slang");
        _defaultMaterial = assets.Find<Material>("Sky/Materials/Sky.mat");
        _shaders = DrawShaders.CreateFullscreen(assets, "Sky/Skybox", "DrawSkyboxPixel") with
        {
            Depth = DepthMode.Test,
        };
        _light = new SkyLight(assets);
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
    /// The cube step: the sky in all directions, filtered into the light that the surfaces get from the sky. It draws
    /// and filters again only when the sky or its light changed, or the sun turned by a texel of the cube.
    /// </summary>
    /// <returns>
    /// The sky's light, or none without a sky, while its material or a shader loads, or when what it writes is not
    /// made.
    /// </returns>
    public EnvironmentLight? Render(in RenderFrame frame, RenderGraph graph, in GpuWorld world) =>
        TryCreateConstants(frame, world, out SkyConstants constants) ? _light.Render(frame, graph, constants) : null;

    /// <summary>
    /// The draw step: the sky over the view's lit picture, where the prepass found no surface.
    /// </summary>
    public void Render(in RenderFrame frame, RenderGraph graph, in SkyDrawInputs input)
    {
        if (!graph.IsReady(frame, _shaders.Vertex, _shaders.Pixel))
            return;

        if (!TryCreateConstants(frame, input.World, out SkyConstants constants))
            return;

        GBuffer gbuffer = input.GBuffer;
        RenderView view = gbuffer.View;
        GpuBuffer buffer = graph.GetConstants(frame, SkyResources.SkyConstants, constants);
        if (frame.LacksResource)
            return;

        // The lit picture of the view, and its prepass depth to test against.
        GpuRenderTargets targets = new()
        {
            Colors = gbuffer.FinalTargets,
            Depth = new GpuTarget { Texture = gbuffer.Depth },
        };
        // A capture view has no disc: the directional light gives its light to what the capture lights.
        uint drawsDisc = view.CaptureOf is null ? 1u : 0u;
        GpuConstants header = new(buffer.Id, view.Row.Id, drawsDisc);
        graph
            .Draw("Draw sky", _shaders, targets, header, DeferredStage.Background)
            .Reads(buffer, view.Row)
            .DrawTriangle(new Rectangle(Point.Empty, view.Size));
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
    /// Godot's uniforms of <paramref name="material"/>, as the setters of <c>ProceduralSkyMaterial</c> write them, and
    /// the light of the sky and of <paramref name="sun"/>.
    /// </summary>
    private static SkyConstants CreateConstants(Material material, float brightness, Sun? sun)
    {
        float skyEnergy = GetScalar(material, "skyEnergyMultiplier", 1);
        float groundEnergy = GetScalar(material, "groundEnergyMultiplier", 1);

        // The part of the full sun's light that the world's directional light gives: 1 at full sun and near 0 at night.
        // The sky darkens with it, which Godot's sky does not do (a change from the source).
        float dayShare = sun is { } light ? Sun.GetLuminance(light.Illuminance) / FullSunLux : 0;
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
            LuminanceMultiplier = BackgroundIntensityNits * brightness * dayShare,
        };

        // A light alone is nothing in the sky: only the sun and the moon draw their disc and halo.
        if (sun is not { Mode: not DirectionalLightMode.Default } disc)
            return constants;

        // The disc's solid angle is 2 pi (1 - cos half) = 4 pi sin^2(half / 2), which keeps its precision for a small
        // disc.
        float half = disc.AngularSize / 2;
        float sinQuarter = MathF.Sin(half / 2);
        float solidAngle = 4 * MathF.PI * sinQuarter * sinQuarter;
        float luminance = Sun.GetLuminance(disc.Illuminance);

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
    /// The sky's constants for <paramref name="world"/>, without the cube, or false without a sky and while its
    /// material loads. A material that failed or is not a procedural sky tells the frame.
    /// </summary>
    private bool TryCreateConstants(in RenderFrame frame, in GpuWorld world, out SkyConstants constants)
    {
        constants = default;
        if (world.Frame.Sky is not { } sky)
            return false;

        // With no material, the sky is Godot's default. The first ask of a material starts to load it.
        AssetHandle<Material> handle = sky.Material == AssetHandle<Material>.None ? _defaultMaterial : sky.Material;
        if (_material is null || handle != _asked)
        {
            _asked = handle;
            _material = _assets.LoadAsync(handle, null, CancellationToken.None);
            _loaded = null;
        }

        if (_loaded is not { } loaded)
        {
            Task<Result<Material>> load = _material;
            if (!load.IsCompleted)
                return false;

            if (load.IsCompletedSuccessfully)
                loaded = load.Result;
            else
                loaded = Result.Failure($"its load threw: {load.Exception?.GetBaseException().Message}");

            _loaded = loaded;
        }

        if (!loaded.Ok)
        {
            frame.Fail(RenderFailure.Resource, NotDrawn, loaded.Error);

            return false;
        }

        if (loaded.Value.Shader != _shader)
        {
            frame.Fail(RenderFailure.Pass, NotDrawn, "its material's shader is not Sky/ProceduralSky.");

            return false;
        }

        // The constants change only with the material's params, the brightness or the sun, and two steps ask for them.
        Material material = loaded.Value;
        long version = material.Params.Version;
        if (
            _made is not { } made
            || !ReferenceEquals(made.Material, material)
            || made.Params != version
            || made.Brightness != sky.Brightness
            || made.Sun != world.Sun
        )
        {
            made = (CreateConstants(material, sky.Brightness, world.Sun), material, version, sky.Brightness, world.Sun);
            _made = made;
        }

        constants = made.Constants;

        return true;
    }
}

/// <summary>
/// What the sky behind a view takes: the G-buffer of the view, which the renderer drew, and the world for its sky and
/// its sun.
/// </summary>
public readonly record struct SkyDrawInputs(GBuffer GBuffer, GpuWorld World);
