using System.Drawing;
using System.Numerics;
using Magic.DeferredRendering;
using Magic.Graphics.Api;
using Magic.Graphics.Features;
using Magic.Graphics.Graph;
using Magic.Graphics.Views;
using Magic.Graphics.Worlds;
using Magic.Media;
using Magic.Media.Pipeline;
using Magic.Resources.Components;
using Magic.Utils;

namespace Magic.ProceduralSky;

/// <summary>
/// Draws the world's sky with Godot's ProceduralSkyMaterial, behind each view and into the light that the surfaces get
/// from the sky.
/// </summary>
/// <remarks>
/// <para>
/// A port of <c>ProceduralSkyMaterial</c> in scene/resources/3d/sky_material.cpp of Godot
/// (https://github.com/godotengine/godot), commit 7c97c297, MIT (THIRD-PARTY-NOTICES.md): its setters, which turn the
/// params into the shader's uniforms, and their defaults. The shader is <c>Sky/ProceduralSky.slang</c>. The sky behind
/// a view is a port of Bevy's skybox, <c>Sky/Skybox.slang</c>. Once a frame the sky goes into the sky cube, which
/// <see cref="SkyLight"/> draws and filters.
/// </para>
/// <para>
/// The params of the world's sky material set Godot's fields, by the names of Godot's properties in camel case. A
/// param that the material leaves out takes Godot's default. Colors are linear, as Magic's colors are; Godot's
/// defaults are sRGB, and the defaults here are their linear values.
/// </para>
/// <para>
/// The sky is in nits. A color of 1 is Godot's background intensity in physical light units, 30 000 nits, times the
/// Sky component's brightness. At night the sky darkens with the light that lights the world: the sky is multiplied by
/// the luminance of the world's directional light over that of the full sun, 120 000 lux. Godot's sky has no day and
/// night of its own. With no directional light, the sky is black.
/// </para>
/// <para>
/// The sun or the moon draws its disc in its luminance: its illuminance over the solid angle of its disc. The sky cube
/// has no disc, as the directional light gives that light.
/// </para>
/// </remarks>
internal sealed class Renderer
{
    // What a frame lacks when the sky's material does not load or is not a sky: the line of the failure banner.
    private const string NotDrawn = "The sky was not drawn";

    // Godot's default background intensity of an environment in physical light units, in nits.
    private const float BackgroundIntensityNits = 30000;

    // The illuminance of the full sun, in lux, as DirectionalLightMode.Sun has it. Magic's own round
    // value, a little under the solar illuminance constant of about 128 000 lux (Wikipedia, "Sunlight",
    // https://en.wikipedia.org/wiki/Sunlight).
    private const float FullSunLux = 120000;

    private readonly Assets _assets;

    private readonly AssetHandle<Shader> _shader;

    private readonly AssetHandle<Material> _defaultMaterial;

    // The shaders of the sky behind a view. The triangle is at depth 0, so the test lets it draw only where the
    // prepass found no surface.
    private readonly DrawShaders _shaders;

    private readonly SkyLight _light;

    // The material whose load was started last.
    private AssetHandle<Material> _asked;

    // The file of _asked as the last load found it, before the load, so that a change during the load is seen. The
    // assets give a file that changed as another object, so a frame sees a change without an ask that allocates.
    private IndexedFile? _file;

    // The load of _asked that runs, or null when it ended.
    private Task<Result<Material>>? _load;

    // The last load of _asked that gave a material, else what the last one gave; null before the first one ended.
    private Result<Material>? _loaded;

    public Renderer(Assets assets)
    {
        _assets = assets;
        _shader = assets.Find<Shader>("ProceduralSky/ProceduralSky.slang");
        _defaultMaterial = assets.Find<Material>("ProceduralSky/Materials/Sky.mat");
        _shaders = DrawShaders.CreateFullscreen(assets, "ProceduralSky/Skybox", "DrawSkyboxPixel") with
        {
            Depth = DepthMode.Test,
        };
        _light = new SkyLight(assets);
    }

    // Godot's default sky_top_color, linear.
    private static Vector3 DefaultSkyTopColor => new(0.1226f, 0.17391f, 0.26327f);

    // Godot's default sky_horizon_color and ground_horizon_color, linear.
    private static Vector3 DefaultHorizonColor => new(0.37529f, 0.3876f, 0.40753f);

    // Godot's default ground_bottom_color, linear.
    private static Vector3 DefaultGroundBottomColor => new(0.0331f, 0.02425f, 0.01593f);

    /// <summary>
    /// The cube feature: the sky in all directions, filtered into the light that the surfaces get from the sky.
    /// </summary>
    /// <remarks>
    /// It draws and filters again only when the sky or its light changed, or the sun turned by a texel of the cube.
    /// </remarks>
    /// <returns>
    /// The sky's light, or none without a sky, while its material or a shader loads, or when what it writes is not
    /// made.
    /// </returns>
    public EnvironmentLight? RenderSkyLight(in RenderFrame frame, RenderGraph graph, in GpuWorld world) =>
        TryCreateConstants(frame, world, out SkyConstants constants) ? _light.Render(frame, graph, constants) : null;

    /// <summary>
    /// The draw feature: the sky over the view's lit picture, where the prepass found no surface.
    /// </summary>
    public void RenderSky(in RenderFrame frame, RenderGraph graph, in SkyDrawInputs input)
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

    // The color param name of material, or fallback.
    private static Vector3 GetColor(Material material, string name, Vector3 fallback) =>
        material.Params.TryGetValue(name, out MaterialParam? param) ? new Vector3(param.R, param.G, param.B) : fallback;

    // The number param name of material, or fallback.
    private static float GetScalar(Material material, string name, float fallback) =>
        material.Params.TryGetValue(name, out MaterialParam? param) ? param.X : fallback;

    // Godot's uniforms of material, as the setters of ProceduralSkyMaterial write them, and
    // the light of the sky and of sun.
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

    // The sky's constants for world, without the cube, or false without a sky and while its
    // material loads. A material that failed or is not a procedural sky tells the frame.
    private bool TryCreateConstants(in RenderFrame frame, in GpuWorld world, out SkyConstants constants)
    {
        constants = default;
        if (world.Frame.Sky is not { } sky)
            return false;

        // With no material, the sky is Godot's default.
        TakeLoad(sky.Material == AssetHandle<Material>.None ? _defaultMaterial : sky.Material);
        if (_loaded is not { } loaded)
            return false;

        if (!loaded.Ok)
        {
            frame.Fail(RenderFailureKind.Resource, NotDrawn, loaded.Error);

            return false;
        }

        if (loaded.Value.Shader != _shader)
        {
            frame.Fail(RenderFailureKind.Pass, NotDrawn, "its material's shader is not ProceduralSky/ProceduralSky.");

            return false;
        }

        constants = CreateConstants(loaded.Value, sky.Brightness, world.Sun);

        return true;
    }

    // Starts a load of material when it is another one than before, or when its file changed since the last load, and
    // takes in a load that ended. A material whose file changed stays in use until the new one loaded, and when the
    // new one does not load.
    private void TakeLoad(AssetHandle<Material> material)
    {
        if (material != _asked)
        {
            _asked = material;
            _load = null;
            _loaded = null;
        }

        if (_load is null)
        {
            IndexedFile? file = _assets.GetPath(material) is { } path ? _assets.FindFile(path) : null;
            if (_loaded is null || !ReferenceEquals(file, _file))
            {
                _file = file;
                _load = _assets.LoadAsync(material, null, CancellationToken.None);
            }
        }

        if (_load is not { IsCompleted: true } load)
            return;

        _load = null;

        // The run ends, which is no fault of the file.
        if (load.IsCanceled)
            return;

        Result<Material> loaded;
        if (load.IsCompletedSuccessfully)
            loaded = load.Result;
        else
            loaded = Result.Failure($"its load threw: {load.Exception?.GetBaseException().Message}");

        if (loaded.Ok || _loaded is not { Ok: true })
            _loaded = loaded;
    }
}

/// <summary>
/// What the sky behind a view takes: the G-buffer of the view, which the renderer drew, and the world for its sky and
/// its sun.
/// </summary>
internal readonly record struct SkyDrawInputs(GBuffer GBuffer, GpuWorld World);
