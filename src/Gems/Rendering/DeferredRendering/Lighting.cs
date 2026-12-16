using System.Drawing;
using System.Numerics;
using Magic.Graphics.Api;
using Magic.Graphics.Graph;
using Magic.Graphics.Resources;
using Magic.Graphics.Steps;
using Magic.Graphics.Views;
using Magic.Graphics.Worlds;
using Magic.Media;

namespace Magic.DeferredRendering;

/// <summary>
/// Bevy's deferred lighting of a view: the clusters and the lights of the view, the constants that the shading reads,
/// and one full-screen pass that lights each surface that the prepass drew.
/// </summary>
/// <remarks>
/// Render thread.
/// </remarks>
internal sealed class Lighting(Assets assets, DeferredRenderingSettings settings)
{
    /// <summary>
    /// The table that the rect lights read: Bevy's <c>area_light_luts</c>. Its first layer holds the inverse matrix
    /// of the linearly transformed cosine that fits the GGX lobe, and its second the size of the lobe and its Fresnel
    /// term. x is the perceptual roughness and y is the square root of 1 - n·v.
    /// </summary>
    private readonly GpuLookupTable _areaLightTable = new(
        assets,
        "Luts/ltc.ktx2",
        "Area light LUTs",
        "The rect lights give no light"
    );

    private readonly List<Clusters> _clusters = [];

    /// <summary>
    /// The shaders of the pass that lights the surfaces.
    /// </summary>
    public DrawShaders Shaders { get; } =
        DrawShaders.CreateFullscreen(assets, "DeferredRendering/Lighting", "DrawDeferredLightingPixel");

    /// <summary>
    /// Lights the surfaces of the view of <paramref name="input"/> with the view's constants
    /// <paramref name="constants"/>, and returns what the shading of its other passes reads.
    /// </summary>
    /// <remarks>
    /// While the table of the rect lights is not on the GPU, the clusters hold no rect light, and the other lights
    /// light the view.
    /// </remarks>
    /// <returns>None when an ask of the step failed, which the frame is told.</returns>
    public LitSurfaces? Draw(in RenderFrame frame, RenderGraph graph, in LightInputs input, ShadingConstants constants)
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
        GpuFrustum frustum = GpuFrustum.FromClipFromWorld(view.Matrices.ClipFromWorld);
        clusters.Assign(
            view.Matrices.ViewFromWorld,
            view.Matrices.ClipFromView,
            new Vector2(view.Size.Width, view.Size.Height),
            frustum.AsSpan(),
            lightList,
            areaLightLuts is not null
        );
        int clusterCount = clusters.ClusterCount;
        int indexCount = Math.Max(clusters.IndexCount, 1);
        GpuBuffer offsets = graph.GetBuffer(
            frame,
            BufferDescription.CreateGrowing("Cluster offsets and counts", (long)clusterCount * 2 * 16)
        );
        GpuBuffer indices = graph.GetBuffer(
            frame,
            BufferDescription.CreateGrowing("Cluster indices", (long)indexCount * 4)
        );
        GpuSampler tableSampler = graph.GetSampler(frame, Samplers.LinearClamp);
        if (frame.LacksResource)
            return null;

        // The clusters write their rows in place, so this upload has its own check.
        Span<UInt4> offsetRows = graph.Upload<UInt4>(offsets, clusterCount * 2);
        Span<uint> indexRows = graph.Upload<uint>(indices, indexCount);
        if (offsetRows.IsEmpty || indexRows.IsEmpty)
            return null;

        clusters.Write(offsetRows, indexRows);
        UInt3 dimensions = clusters.Dimensions;
        float ambientFloor = settings.IsAmbientFloorLit
            ? settings.AmbientFloorShare * world.Illuminance
            : settings.AmbientFloor;
        float ambient = settings.AmbientLuminance;
        GpuLights lightsRow = new()
        {
            AmbientColor = new Vector4(ambient, ambient, ambient, 1),
            AmbientFloor = new Vector4(
                settings.AmbientFloorColor.R * ambientFloor,
                settings.AmbientFloorColor.G * ambientFloor,
                settings.AmbientFloorColor.B * ambientFloor,
                settings.IsAmbientFloorLit ? 0 : 1
            ),
            ClusterDimensionsX = dimensions.X,
            ClusterDimensionsY = dimensions.Y,
            ClusterDimensionsZ = dimensions.Z,
            ClusterCount = (uint)clusterCount,
            ClusterFactors = clusters.Factors,
            ClusteredLights = input.Lights.Rows.Id,
            ClusterOffsetsAndCounts = offsets.Id,
            ClusterableObjectIndexLists = indices.Id,
            AreaLightLuts = areaLightLuts?.Id ?? 0,
            AreaLightLutsSampler = tableSampler.Id,
        };
        if (world.Sun is { } sun)
        {
            lightsRow.DirectionalLight = GpuDirectionalLight.From(sun);
            lightsRow.DirectionalLightCount = 1;
        }

        GpuBuffer lights = graph.GetConstants(frame, "View lights", lightsRow);

        ShadingImages images = ShadingImages.Read(graph);
        constants = constants with
        {
            Lights = lights.Id,
            Environment = input.Environment?.Constants.Id ?? 0,
            EnvironmentVisibility = images.EnvironmentVisibility,
            AmbientLight = images.AmbientLight,
            AmbientFloor = images.AmbientFloor,
            DirectionalVisibility = images.DirectionalVisibility,
            LocalLightVisibility = images.LocalLightVisibility,
            SurfaceOcclusion = images.SurfaceOcclusion,
            Reflections = input.Reflections?.Light.Constants.Id ?? 0,
            ReflectionsDistances = input.Reflections?.Distances.Id ?? 0,
            ReflectionsCentre = input.Reflections?.Centre ?? default,
            ReflectionsFadeRoughness = input.Reflections?.FadePerceptualRoughness ?? 0,
            ReflectionsMaxRoughness = input.Reflections?.MaxPerceptualRoughness ?? 0,
            Depth = gbuffer.Depth.Id,
            Normal = gbuffer.Normal.Id,
            Albedo = gbuffer.Albedo.Id,
            Metallic = gbuffer.Metallic.Id,
            Emission = gbuffer.Emission.Id,
        };
        GpuBuffer buffer = graph.GetConstants(frame, "Draw constants", constants);
        if (frame.LacksResource)
            return null;

        // What the shading of a surface reads: the view, the lights, the world and its failures, the slots of the
        // draws, the table of the rect lights when the view has it, and the environment light.
        graph.Link(
            buffer,
            view.Row,
            lights,
            world.Failures,
            input.Lights.Rows,
            input.Draws.Slots,
            world.Constants,
            input.Environment?.Constants ?? GpuBuffer.None,
            input.Reflections?.Light.Constants ?? GpuBuffer.None,
            input.Reflections?.Distances ?? GpuTexture.None,
            areaLightLuts ?? GpuTexture.None
        );

        // Bevy's deferred lighting: one triangle lights each surface that the prepass drew, and adds the emissive
        // light of the prepass. It is the first draw into the lit picture, so it clears it. While its shaders are not
        // built, the frame leaves the draw out and still clears the picture.
        GpuConstants header = new(buffer.Id);
        DrawPass light = graph
            .Draw(
                "Light surfaces",
                Shaders,
                new GpuRenderTargets { Colors = [new GpuTarget { Texture = gbuffer.Final, Load = TargetLoad.Clear }] },
                header,
                DeferredStage.Opaque
            )
            .Reads(buffer, gbuffer.Depth, gbuffer.Normal, gbuffer.Albedo, gbuffer.Metallic, gbuffer.Emission);
        images.DeclareOn(light).DrawTriangle(new Rectangle(Point.Empty, view.Size));

        return new LitSurfaces(constants, buffer);
    }
}
