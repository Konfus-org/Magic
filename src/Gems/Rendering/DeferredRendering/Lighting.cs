using System.Drawing;
using System.Numerics;
using System.Runtime.InteropServices;
using Magic.Graphics;
using Magic.Media;
using Magic.Utils;

namespace Magic.DeferredRendering;

/// <summary>
/// Bevy's deferred lighting of a view: the clusters and the lights of the view, the constants that the shading reads,
/// and one full-screen pass that lights each surface that the prepass drew.
/// </summary>
/// <remarks>
/// Render thread.
/// </remarks>
internal sealed class Lighting(Assets assets, IGraphicsApi gpu, DeferredRenderingSettings settings)
{
    /// <summary>
    /// The part of the adapted middle grey that the ambient floor is, when it follows the eye's adaptation
    /// (<see cref="DeferredRenderingSettings.IsAmbientFloorAdapted"/>).
    /// </summary>
    private const float AdaptedAmbientFloor = 0.15f;

    private readonly ShaderEntry _deferredLighting = PassShaders.GetEntry(
        assets,
        "DeferredRendering/Lighting",
        "DrawDeferredLightingPixel",
        ShaderStage.Pixel
    );

    private readonly Fullscreen _fullscreen = new(assets, gpu);

    private readonly List<Clusters> _clusters = [];

    /// <summary>
    /// What the shading of each view reads, by the view's index, kept so that a frame makes no new array.
    /// </summary>
    private readonly List<GpuResource[]> _reads = [];

    /// <summary>
    /// Lights the surfaces of the view of <paramref name="input"/> with the view's constants
    /// <paramref name="constants"/>, and returns what the shading of its other passes reads.
    /// </summary>
    public Result<LitSurfaces> Draw(RenderGraph graph, in LightInputs input, DrawConstants constants)
    {
        RenderView view = input.GBuffer.View;
        GpuScene scene = input.Scene;
        while (_clusters.Count <= view.Index)
        {
            _clusters.Add(new Clusters());
            _reads.Add([]);
        }

        // The clusters of the view, and its Lights: the directional light, the ambient light and the cluster tables.
        Clusters clusters = _clusters[view.Index];
        FrustumPlanes frustum = FrustumPlanes.FromClipFromWorld(view.Matrices.ClipFromWorld);
        clusters.Assign(
            view.Matrices.ViewFromWorld,
            view.Matrices.ClipFromView,
            new Vector2(view.Size.Width, view.Size.Height),
            frustum.AsSpan(),
            scene.LightList.Span
        );
        int clusterCount = Math.Max(clusters.ClusterCount, 1);
        int indexCount = Math.Max(clusters.IndexCount, 1);
        Result<GpuBuffer> offsets = gpu.GetBuffer(
            new BufferDescription(
                "Cluster offsets and counts",
                (long)BitOperations.RoundUpToPowerOf2((ulong)clusterCount * 2 * 16)
            ),
            view.Index
        );
        Result<GpuBuffer> indices = gpu.GetBuffer(
            new BufferDescription("Cluster indices", (long)BitOperations.RoundUpToPowerOf2((ulong)indexCount * 4)),
            view.Index
        );
        Result<GpuBuffer> lights = gpu.GetBuffer(
            new BufferDescription("View lights", Marshal.SizeOf<GpuLights>()),
            view.Index
        );
        Result<GpuBuffer> buffer = gpu.GetBuffer(
            new BufferDescription("Draw constants", Marshal.SizeOf<DrawConstants>()),
            view.Index
        );
        Result found = Result.FindFailure(offsets, indices, lights, buffer);
        if (!found.Ok)
            return Result.Failure(found.Error);

        Span<UInt4> offsetRows = graph.Upload<UInt4>(offsets.Value, clusterCount * 2);
        Span<uint> indexRows = graph.Upload<uint>(indices.Value, indexCount);
        if (offsetRows.IsEmpty || indexRows.IsEmpty)
            return Result.Failure("the upload ring has no room for the clusters.");

        offsetRows.Clear();
        clusters.Write(offsetRows, indexRows);
        UInt3 dimensions = clusters.Dimensions;
        bool isAdapted = settings.IsAmbientFloorAdapted;
        float ambientFloor = isAdapted ? AdaptedAmbientFloor : settings.AmbientFloor;
        float ambient = settings.AmbientLuminance;
        GpuLights lightsRow = new()
        {
            AmbientColor = new Vector4(ambient, ambient, ambient, 1),
            AmbientFloor = new Vector4(
                settings.AmbientFloorColor.R * ambientFloor,
                settings.AmbientFloorColor.G * ambientFloor,
                settings.AmbientFloorColor.B * ambientFloor,
                isAdapted ? 1 : 0
            ),
            AdaptedExposure = isAdapted ? input.Exposure?.Exposure.Id ?? 0 : 0,
            ClusterDimensionsX = dimensions.X,
            ClusterDimensionsY = dimensions.Y,
            ClusterDimensionsZ = dimensions.Z,
            ClusterCount = (uint)clusters.ClusterCount,
            ClusterFactors = clusters.Factors,
            ClusteredLights = scene.Lights.Id,
            ClusterOffsetsAndCounts = offsets.Value.Id,
            ClusterableObjectIndexLists = indices.Value.Id,
        };
        if (scene.Sun is { } sun)
        {
            lightsRow.DirectionalLight = GpuDirectionalLight.From(sun);
            lightsRow.DirectionalLightCount = 1;
        }

        if (!graph.Upload(lights.Value, [lightsRow]))
            return Result.Failure("the upload ring has no room for the lights.");

        GBuffer gbuffer = input.GBuffer;
        ShadingImages images = ShadingImages.Read(graph);
        constants = constants with
        {
            Lights = lights.Value.Id,
            Environment = input.Environment?.Constants.Id ?? 0,
            EnvironmentVisibility = images.Environment,
            AmbientLight = images.AmbientLight,
            AmbientFloor = images.AmbientFloor,
            DirectionalVisibility = images.DirectionalVisibility,
            LocalLightVisibility = images.LocalLightVisibility,
            SurfaceOcclusion = images.Occlusion,
            Depth = view.Depth.Id,
            Normals = gbuffer.Normals.Id,
            SurfaceBase = gbuffer.SurfaceBase.Id,
            SurfaceProperties = gbuffer.SurfaceProperties.Id,
        };
        if (!graph.Upload(buffer.Value, [constants]))
            return Result.Failure("the upload ring has no room for the view's constants.");

        GpuResource[] reads = GetReads(view.Index, input, buffer.Value, lights.Value);

        // Bevy's deferred lighting: one triangle lights each surface that the prepass drew, and adds that light to the
        // emissive light that the prepass wrote into the picture.
        if (!_fullscreen.Prepare(graph))
            return Result.Failure("the upload ring has no room for the indices of the lighting's triangle.");

        GpuConstants header = new(buffer.Value.Id);
        DrawPass light = graph
            .Draw(
                "Light surfaces",
                _fullscreen.GetShaders(_deferredLighting, BlendMode.Additive),
                new GpuRenderTargets { Colors = [new GpuTarget { Texture = view.Color }] },
                header,
                RenderStage.Opaque
            )
            .Reads(reads)
            .Reads(view.Depth, gbuffer.Normals, gbuffer.SurfaceBase, gbuffer.SurfaceProperties);
        images
            .DeclareOn(light)
            .DrawIndexed(_fullscreen.Indices, [Fullscreen.GetDraw(new Rectangle(Point.Empty, view.Size), header)]);

        return Result.Success(new LitSurfaces(constants, reads));
    }

    /// <summary>
    /// What the shading of a surface reads: the constants, the view, the lights, the scene, the exposure, the slots
    /// of the draws, and what the environment light reads. It is kept for the view.
    /// </summary>
    private GpuResource[] GetReads(int viewIndex, in LightInputs input, GpuBuffer constants, GpuBuffer lights)
    {
        GpuScene scene = input.Scene;
        ReadOnlySpan<GpuResource> own =
        [
            constants,
            input.GBuffer.View.Row,
            lights,
            scene.Constants,
            scene.Vertices,
            scene.Instances,
            scene.Meshes,
            scene.Materials,
            scene.Failures,
            scene.Lights,
            input.Exposure?.Exposure ?? GpuBuffer.None,
            input.Draws.Slots,
        ];
        ReadOnlySpan<GpuResource> environment = input.Environment is { } held ? held.Reads.Span : [];
        GpuResource[] reads = _reads[viewIndex];
        if (reads.Length != own.Length + environment.Length)
        {
            reads = new GpuResource[own.Length + environment.Length];
            _reads[viewIndex] = reads;
        }

        own.CopyTo(reads);
        environment.CopyTo(reads.AsSpan(own.Length));

        return reads;
    }
}

/// <summary>
/// The surfaces of a view that the renderer lit, with what the shading of a pass that draws more surfaces of
/// the view reads.
/// </summary>
/// <param name="Constants">The view's constants that the shading read. A pass that draws more surfaces uploads them
/// with its own fields set, such as the transmission's.</param>
/// <param name="Reads">What the shading reads: the constants, the view, the lights, the scene, and what the gems that
/// fill its seams said it reads.</param>
internal readonly record struct LitSurfaces(DrawConstants Constants, ReadOnlyMemory<GpuResource> Reads);
