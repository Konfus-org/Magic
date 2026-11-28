using System.Collections.Immutable;
using Magic.Assets;
using Magic.Configuration;
using Magic.DeferredRendering;
using Magic.DeferredRendering.View;
using Magic.Ecs;
using Magic.Ecs.Components;
using Magic.Graphics;
using Magic.Threading;
using Magic.Utils;
using Magic.Worlds;

namespace Magic.ProceduralSky;

/// <summary>
/// What the sky's tables are made for: the view.
/// </summary>
public readonly record struct SkyInput(GpuView View);

/// <summary>
/// Makes the sky's tables for each view while an entity has a sky, as the view's <see cref="SkyTables"/>.
/// </summary>
/// <remarks>
/// It hands on the sky's shader type each frame, with no tables while there are none. Shading and the indirect light
/// take them. Without tables, they light the world with the open sky.
/// </remarks>
[System.ComponentModel.Category("ProceduralSky")]
public sealed class Renderer : IRender<SkyInput, SkyTables>, IRender, IHookIntoDomainLoading, IRuntimeState
{
    private static readonly TextureDescription _transmittanceTable = GetTable("Sky transmittance", 256, 64);

    private static readonly TextureDescription _multiScatteringTable = GetTable("Sky multi-scattering", 32, 32);

    private static readonly TextureDescription _viewTable = GetTable("Sky view", 192, 108);

    /// <summary>
    /// Done once the sky's shaders are built or failed.
    /// </summary>
    /// <remarks>
    /// A domain loading waits for it, so a shader that fails is told and logged before the world shows.
    /// </remarks>
    private readonly TaskCompletionSource _built = new(TaskCreationOptions.RunContinuationsAsynchronously);

    private readonly IEcs _ecs;

    private readonly IGraphicsApi _gpu;

    private readonly Mailbox<EcsSnapshot<Sky>> _skies = new();

    private readonly ShaderEntry _transmittanceShader;

    private readonly ShaderEntry _multiScatteringShader;

    private readonly ShaderEntry _viewShader;

    /// <summary>
    /// The atmosphere, the sky's struct that implements <c>ISky</c>.
    /// </summary>
    private readonly ImmutableArray<ShaderTypeArgument> _skyType;

    internal Renderer(AssetManager assets, IEcs ecs, IGraphicsApi gpu)
    {
        _ecs = ecs;
        _gpu = gpu;
        _transmittanceShader = PassShaders.GetEntry(assets, "SkyLuts", "FillSkyTransmittance");
        _multiScatteringShader = PassShaders.GetEntry(assets, "SkyLuts", "FillSkyMultiScattering");
        _viewShader = PassShaders.GetEntry(assets, "SkyLuts", "FillSkyView");
        _skyType = [new ShaderTypeArgument(assets.Find<Shader>("Shaders/Sky/Atmosphere.slang"), "Atmosphere")];
    }

    /// <summary>
    /// What the sky's light is multiplied by: the <c>Brightness</c> of the world's first sky entity, and 1 while no
    /// entity has a sky. Game thread.
    /// </summary>
    /// <remarks>
    /// A tool that lights the same scene reads <c>query ProceduralSky.Brightness</c> instead of reading the entity
    /// files and picking one sky of its own.
    /// </remarks>
    public float Brightness
    {
        get
        {
            EcsSnapshot<Sky> skies = new();
            skies.Fill(_ecs);

            return skies.Count > 0 ? skies.First[0].Brightness : 1;
        }
    }

    /// <summary>
    /// Fills the view's sky tables and writes their row into the view's frame buffer.
    /// </summary>
    /// <remarks>
    /// The brightness is the first sky entity's, so a domain holds one sky.
    /// </remarks>
    /// <returns>
    /// The sky's shader type and the view's tables, the tables none while no entity has a sky, the shaders build, or
    /// the tables are not made. With none, the open sky lights the world.
    /// </returns>
    public SkyTables? Render(in RenderFrame frame, RenderGraph graph, in SkyInput input)
    {
        SkyTables none = new(_skyType, GpuTexture.None, GpuTexture.None, GpuTexture.None);
        if (_skies.TakeNewest() is not { Count: > 0 } skies)
            return none;

        GpuState shaders = _gpu.GetState(_transmittanceShader, _multiScatteringShader, _viewShader);
        if (shaders == GpuState.Failed)
            frame.Fail(RenderFailure.Sky, "Sky is not drawn", "a shader of the sky was not built.");

        if (shaders != GpuState.Ready)
            return none;

        Result<GpuTexture> transmittance = _gpu.GetTexture(_transmittanceTable, frame.View);
        Result<GpuTexture> multiScattering = _gpu.GetTexture(_multiScatteringTable, frame.View);
        Result<GpuTexture> view = _gpu.GetTexture(_viewTable, frame.View);
        if (Result.FindFailure(transmittance, multiScattering, view) is { Ok: false } failed)
        {
            frame.Fail(RenderFailure.Resource, "Sky is not drawn", failed.Error);

            return none;
        }

        // Not staged: nothing is recorded, and the frame's row stays the view's 0, which the shaders read as no sky.
        GpuView gpu = input.View;
        GpuSkyTables row = new()
        {
            Transmittance = transmittance.Value.Id,
            MultiScattering = multiScattering.Value.Id,
            View = view.Value.Id,
            Brightness = skies.First[0].Brightness,
        };
        if (!graph.Upload(gpu.Frame, [row], GpuSkyTables.Offset))
            return none;

        // Each table filled over its texels, from the ones before it. The multi-scattering table takes a group for
        // each texel, whose threads share its directions.
        GpuConstants header = new(gpu.Frame.Id);
        GpuConstants viewHeader = SkyCalibration.GetViewHeader(gpu.Frame.Id);
        graph
            .Compute("Sky: transmittance", _transmittanceShader, header, RenderStage.Prepare)
            .Reads(gpu.Frame)
            .Writes(transmittance.Value)
            .DispatchOver(_transmittanceTable.Width, _transmittanceTable.Height);
        graph
            .Compute("Sky: multi-scattering", _multiScatteringShader, header, RenderStage.Prepare)
            .Reads(gpu.Frame, transmittance.Value)
            .Writes(multiScattering.Value)
            .Dispatch((uint)_multiScatteringTable.Width, (uint)_multiScatteringTable.Height);
        graph
            .Compute("Sky: view", _viewShader, viewHeader, RenderStage.Prepare)
            .Reads(gpu.Frame, transmittance.Value, multiScattering.Value)
            .Writes(view.Value)
            .DispatchOver(_viewTable.Width, _viewTable.Height);

        return new SkyTables(_skyType, transmittance.Value, multiScattering.Value, view.Value);
    }

    /// <summary>
    /// Asks for every shader of the sky each frame, with or without a sky, so each is built or failed before a domain
    /// shows.
    /// </summary>
    public void Render(in RenderFrame frame, RenderGraph graph)
    {
        if (!_gpu.IsAnyLoading(_transmittanceShader, _multiScatteringShader, _viewShader))
            _built.TrySetResult();
    }

    public Task OnDomainLoadingAsync(ImmutableArray<ImmutableArray<IComponent>> entities, CancellationToken cancel) =>
        _built.Task.WaitAsync(cancel);

    /// <summary>
    /// Publishes the world's skies for the frame's tables.
    /// </summary>
    internal void PublishSkies()
    {
        _skies.Back.Fill(_ecs);
        _skies.Publish();
    }

    private static TextureDescription GetTable(string name, int width, int height) =>
        new(name, width, height, GpuFormat.R16G16B16A16Sfloat);
}
