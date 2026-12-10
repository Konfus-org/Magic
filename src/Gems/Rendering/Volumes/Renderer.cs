using System.Runtime.InteropServices;
using Magic.Graphics;
using Magic.Media;
using Magic.Utils;

namespace Magic.Volumes;

/// <summary>
/// The renderer of the volumes: it keeps the point effects of the world's volumes on the GPU, and writes their effects
/// at each surface of a view into the images that the shading reads.
/// </summary>
/// <remarks>
/// It has two render steps: the scene, once a frame, which collects the effects of the volumes in Core's scene; and
/// the view, which uploads the effects that a view sees and writes them into <see cref="SurfaceImages.EnvironmentVisibility"/>,
/// <see cref="SurfaceImages.AmbientLight"/> and <see cref="SurfaceImages.AmbientFloor"/>. It is the first to write
/// them when a project lists it before the other gems that write them. The steps run on the render thread.
/// </remarks>
public sealed class Renderer : IRenderFrom<VolumesSceneInputs>, IRenderFrom<VolumesViewInputs>
{
    private readonly IGraphicsApi _gpu;

    private readonly PointEffects _pointEffects;

    /// <summary>
    /// The module of the point effect that scales the sky's light.
    /// </summary>
    private readonly Handle<Shader> _skyOcclusionEffect;

    /// <summary>
    /// The module of the point effect that sets the ambient light.
    /// </summary>
    private readonly Handle<Shader> _ambientEffect;

    private readonly ShaderEntry _surfaceVolumes;

    internal Renderer(IGraphicsApi gpu, GpuMaterials materials, Assets assets)
    {
        _gpu = gpu;
        _pointEffects = new PointEffects(gpu, materials);
        _skyOcclusionEffect = assets.Find<Shader>("Shaders/Volumes/SkyOcclusionEffect.slang");
        _ambientEffect = assets.Find<Shader>("Shaders/Volumes/AmbientEffect.slang");
        _surfaceVolumes = PassShaders.GetEntry(assets, "Volumes/Surfaces", "cs_surface_volumes");
    }

    /// <summary>
    /// The scene step: collects the effects of the volumes, which each view then keeps what it sees of.
    /// </summary>
    public void Render(in RenderFrame frame, RenderGraph graph, in VolumesSceneInputs input) =>
        _pointEffects.Collect(input.Scene.Frame);

    /// <summary>
    /// The view step: uploads the point effects that the view sees, and writes the images of each effect that it sees.
    /// </summary>
    public void Render(in RenderFrame frame, RenderGraph graph, in VolumesViewInputs input)
    {
        RenderView view = input.GBuffer.View;
        FrustumPlanes frustum = FrustumPlanes.FromClipFromWorld(view.Matrices.ClipFromWorld);
        GpuBuffer rows = _pointEffects.Upload(graph, view.Index, frustum, out string? error);
        if (error is not null)
            frame.Fail(RenderFailure.Resource, "The effects of the volumes are not applied", error);

        GpuPointEffects sky = _pointEffects.Find(rows, _skyOcclusionEffect);
        GpuPointEffects ambient = _pointEffects.Find(rows, _ambientEffect);
        if (sky.Count == 0 && ambient.Count == 0)
            return;

        Result<GpuBuffer> buffer = _gpu.GetBuffer(
            new BufferDescription("Surface volumes constants", Marshal.SizeOf<SurfaceVolumesConstants>()),
            view.Index
        );
        if (!buffer.Ok)
        {
            frame.Fail(RenderFailure.Resource, "The effects of the volumes are not applied", buffer.Error);

            return;
        }

        ImageRef skyVisibility =
            sky.Count > 0 ? graph.Write(SurfaceImages.EnvironmentVisibility, view.Size) : ImageRef.None;
        ImageRef ambientLight = ImageRef.None;
        ImageRef ambientFloor = ImageRef.None;
        if (ambient.Count > 0)
        {
            ambientLight = graph.Write(SurfaceImages.AmbientLight, view.Size);
            ambientFloor = graph.Write(SurfaceImages.AmbientFloor, view.Size);
            if (ambientLight.IsNone || ambientFloor.IsNone)
                ambientLight = ambientFloor = ImageRef.None;
        }

        SurfaceVolumesConstants constants = new()
        {
            View = view.Row.Id,
            Depth = view.Depth.Id,
            Width = (uint)view.Size.Width,
            Height = (uint)view.Size.Height,
            Layers = input.Surfaces.LayersId,
            SkyEffects = sky,
            AmbientEffects = ambient,
            EnvironmentVisibility = skyVisibility,
            AmbientLight = ambientLight,
            AmbientFloor = ambientFloor,
        };
        if (!graph.Upload(buffer.Value, [constants]))
        {
            frame.FailUpload("The effects of the volumes are not applied");

            return;
        }

        graph
            .Compute(
                "Volumes of the surfaces",
                _surfaceVolumes,
                new GpuConstants(buffer.Value.Id),
                RenderStage.Lighting
            )
            .Reads(buffer.Value, view.Row, view.Depth, rows)
            .Reads(input.Surfaces.LayerReads)
            .Writes(skyVisibility)
            .Writes(ambientLight)
            .Writes(ambientFloor)
            .DispatchOver(view.Size.Width, view.Size.Height);
    }
}

/// <summary>
/// What the scene step takes: Core's scene of the frame.
/// </summary>
public readonly record struct VolumesSceneInputs(GpuScene Scene);

/// <summary>
/// What the view step takes: the G-buffer of one of Core's views, and the surfaces that the prepass drew, with the
/// transparency's layers.
/// </summary>
public readonly record struct VolumesViewInputs(GBuffer GBuffer, DrawnSurfaces Surfaces);

/// <summary>
/// The twin of <c>SurfaceVolumesConstants</c> in <c>Volumes/Surfaces.slang</c>.
/// </summary>
[StructLayout(LayoutKind.Sequential, Pack = 4)]
internal record struct SurfaceVolumesConstants
{
    public uint View;
    public uint Depth;
    public uint Width;
    public uint Height;
    public uint Layers;
    public GpuPointEffects SkyEffects;
    public GpuPointEffects AmbientEffects;
    public ImageRef EnvironmentVisibility;
    public ImageRef AmbientLight;
    public ImageRef AmbientFloor;
}
