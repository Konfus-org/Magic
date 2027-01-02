using System.Drawing;
using System.Numerics;
using Magic.Graphics.Api;
using Magic.Graphics.Features;
using Magic.Graphics.Gpu;
using Magic.Graphics.Graph;
using Magic.Graphics.Views;
using Magic.Graphics.Worlds;
using Magic.Media;

namespace Magic.DeferredRendering;

/// <summary>
/// Bevy's deferred lighting of a view: the clusters and the lights of the view, the constants that the shading reads,
/// and one full-screen pass that lights each surface that the prepass drew.
/// </summary>
/// <remarks>
/// The source is <c>deferred/deferred_lighting.wesl</c>
/// (https://github.com/bevyengine/bevy/blob/v0.20.1/crates/bevy_pbr/src/deferred/deferred_lighting.wesl), Bevy v0.20.1,
/// MIT or Apache-2.0 (THIRD-PARTY-NOTICES.md). Render thread.
/// </remarks>
internal sealed class Lighting(Assets assets)
{
    // The table that the rect lights read: Bevy's area_light_luts. Its first layer holds the inverse matrix
    // of the linearly transformed cosine that fits the GGX lobe, and its second the size of the lobe and its Fresnel
    // term. x is the perceptual roughness and y is the square root of 1 - n·v.
    private readonly GpuLookupTable _areaLightTable = new(
        assets,
        "DeferredRendering/Luts/ltc.ktx2",
        DeferredRenderingResources.AreaLightLuts,
        "The rect lights give no light"
    );

    private readonly DrawShaders _shaders = DrawShaders.CreateFullscreen(
        assets,
        "DeferredRendering/Lighting",
        "DrawDeferredLightingPixel"
    );

    private readonly List<Clusters> _clusters = [];

    /// <summary>
    /// Lights the surfaces of the view of <paramref name="input"/> with the view's constants
    /// <paramref name="constants"/>, and returns what the shading of its other passes reads.
    /// </summary>
    /// <remarks>
    /// While the table of the rect lights is not on the GPU, the clusters hold no rect light, and the other lights
    /// light the view.
    /// </remarks>
    /// <returns>None when an ask of the feature failed, which the frame is told.</returns>
    public LitSurfaces? Draw(
        in RenderFrame frame,
        RenderGraph graph,
        in LightInputs input,
        ShadingConstants constants,
        GpuTexture roomLight
    )
    {
        GBuffer gbuffer = input.GBuffer;
        RenderView view = gbuffer.View;
        GpuWorld world = input.World;
        while (_clusters.Count <= view.Index)
        {
            _clusters.Add(new Clusters());
        }

        // The table of the rect lights, which only a world with a rect light asks for. The rect lights are the last
        // rows of the list.
        ReadOnlySpan<GpuLight> lightList = input.Lights.List.Span;
        bool hasRectLights = !lightList.IsEmpty && lightList[^1].IsRect;
        GpuTexture? areaLightLuts = hasRectLights ? _areaLightTable.Get(frame, graph) : null;

        // The clusters of the view, and its Lights: the directional light, the ambient light and the cluster tables.
        Clusters clusters = _clusters[view.Index];
        (UInt3 dimensions, Vector4 factors, int assignedCount) = clusters.Assign(
            view.Matrices.ViewFromWorld,
            view.Matrices.ClipFromView,
            new Vector2(view.Size.Width, view.Size.Height),
            GpuFrustum.FromClipFromWorld(view.Matrices.ClipFromWorld),
            lightList,
            areaLightLuts is not null
        );
        int clusterCount = (int)(dimensions.X * dimensions.Y * dimensions.Z);
        int indexCount = Math.Max(assignedCount, 1);
        GpuBuffer offsets = graph.GetBuffer(
            frame,
            BufferDescription.CreateGrowing(
                DeferredRenderingResources.ClusterOffsetsAndCounts,
                (long)clusterCount * 2 * 16
            )
        );
        GpuBuffer indices = graph.GetBuffer(
            frame,
            BufferDescription.CreateGrowing(DeferredRenderingResources.ClusterIndices, (long)indexCount * 4)
        );
        GpuSampler tableSampler = graph.GetSampler(frame, Samplers.LinearClamp);
        if (frame.LacksResource)
            return null;

        // The clusters write their rows in place, so this upload has its own check.
        Span<UInt4> offsetRows = graph.Upload<UInt4>(frame, offsets, clusterCount * 2);
        Span<uint> indexRows = graph.Upload<uint>(frame, indices, indexCount);
        if (offsetRows.IsEmpty || indexRows.IsEmpty)
            return null;

        clusters.Write(dimensions, offsetRows, indexRows);
        GpuLights lightsRow = new()
        {
            Ambiance = GpuAmbiance.Create(world.Frame.Ambiance),
            Illuminance = world.Illuminance,
            ClusterDimensionsX = dimensions.X,
            ClusterDimensionsY = dimensions.Y,
            ClusterDimensionsZ = dimensions.Z,
            ClusterCount = (uint)clusterCount,
            ClusterFactors = factors,
            ClusteredLights = input.Lights.Rows,
            ClusterOffsetsAndCounts = offsets,
            ClusterableObjectIndexLists = indices,
            AreaLightLuts = areaLightLuts ?? GpuTexture.None,
            AreaLightLutsSampler = tableSampler,
        };
        if (world.Sun is { } sun)
        {
            lightsRow.DirectionalLight = GpuDirectionalLight.Create(sun);
            lightsRow.DirectionalLightCount = 1;
        }

        GpuBuffer lights = graph.GetConstants(frame, DeferredRenderingResources.GpuLights, lightsRow);

        ShadingImages images = ShadingImages.Read(frame, graph);
        constants = constants with
        {
            Lights = lights,
            Environment = input.Environment?.Constants ?? GpuBuffer.None,
            ReflectionProbes = input.Probes?.Constants ?? GpuBuffer.None,
            EnvironmentVisibility = images.EnvironmentVisibility,
            AmbientLight = images.AmbientLight,
            AmbientFloor = images.AmbientFloor,
            DirectionalVisibility = images.DirectionalVisibility,
            LocalLightVisibility = images.LocalLightVisibility,
            SurfaceOcclusion = images.SurfaceOcclusion,
            Depth = gbuffer.Depth,
            Normal = gbuffer.Normal,
            Albedo = gbuffer.Albedo,
            Metalness = gbuffer.Metalness,
            Emissive = gbuffer.Emissive,
        };
        GpuBuffer buffer = graph.GetConstants(frame, DeferredRenderingResources.ShadingConstants, constants);
        if (frame.LacksResource)
            return null;

        // What the shading of a surface reads: the view, the lights, the world and its failures, the slots of the
        // draws, the table of the rect lights when the view has it, the environment light, the room light and the
        // probes.
        graph.Link(
            buffer,
            view.Row,
            lights,
            world.Failures,
            input.Lights.Rows,
            input.Draws.Slots,
            world.Constants,
            input.Environment?.Constants ?? GpuBuffer.None,
            areaLightLuts ?? GpuTexture.None,
            roomLight,
            input.Probes?.Constants ?? GpuBuffer.None
        );

        // Bevy's deferred lighting: one triangle lights each surface that the prepass drew, and adds the emissive
        // light of the prepass. It is the first draw into the lit picture, so it clears it. While its shaders are not
        // built, the frame leaves the draw out and still clears the picture.
        GpuConstants header = new(buffer.Id);
        DrawPass light = graph
            .Draw(
                "Light surfaces",
                _shaders,
                new GpuRenderTargets { Colors = gbuffer.ClearedFinalTargets },
                header,
                DeferredStage.Opaque
            )
            .Reads(buffer, gbuffer.Depth, gbuffer.Normal, gbuffer.Albedo, gbuffer.Metalness, gbuffer.Emissive);
        images.DeclareOn(light).DrawTriangle(new Rectangle(Point.Empty, view.Size));

        return new LitSurfaces(constants, buffer, graph.IsReady(frame, _shaders.Vertex, _shaders.Pixel));
    }
}
