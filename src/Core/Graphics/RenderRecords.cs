using System.Numerics;

namespace Magic.Graphics;

// The records that the rendering gems pass to each other: the contracts of the layers of the renderer. Core defines each
// one, and its summary names the kind of gem that makes it. No gem knows another: each takes the records that it needs
// and gives its own. Its handles are good for the frame that it was made in.

/// <summary>
/// The surfaces of one of Core's views, which a renderer makes: the targets of its prepass, the G-buffer.
/// </summary>
public readonly record struct GBuffer
{
    /// <summary>
    /// Core's view: its targets, its row and its matrices.
    /// </summary>
    public required RenderView View { get; init; }

    /// <summary>
    /// The prepass normal, as n * 0.5 + 0.5, and in alpha 1 for a porous instance (<see cref="InstanceBits.Porous"/>).
    /// </summary>
    public required GpuTexture Normals { get; init; }

    /// <summary>
    /// The prepass motion, in UV units since the last frame.
    /// </summary>
    public required GpuTexture Motion { get; init; }

    /// <summary>
    /// The prepass's first word of the G-buffer: the base colour in sRGB and the perceptual roughness.
    /// </summary>
    public required GpuTexture SurfaceBase { get; init; }

    /// <summary>
    /// The prepass's third word of the G-buffer: the reflectance, the metallic and the occlusion, and in
    /// alpha 1 where the surface is not solid in the depths: a porous instance, or a stand-in such as a proxy. A pass
    /// that rebuilds the surfaces from the depths leaves those pixels.
    /// </summary>
    public required GpuTexture SurfaceProperties { get; init; }

    /// <summary>
    /// The targets of a pass that draws surfaces into the G-buffer: the targets of <c>PrepassTargets</c> of
    /// <c>Shading/GBuffer.slang</c>, the emissive light into the view's picture, and the depth.
    /// </summary>
    public GpuRenderTargets GetTargets(TargetLoad load) =>
        new()
        {
            Colors =
            [
                new GpuTarget { Texture = Normals, Load = load },
                new GpuTarget { Texture = Motion, Load = load },
                new GpuTarget { Texture = SurfaceBase, Load = load },
                new GpuTarget { Texture = SurfaceProperties, Load = load },
                new GpuTarget { Texture = View.Color, Load = load },
            ],
            Depth = new GpuTarget { Texture = View.Depth, Load = load },
        };
}

/// <summary>
/// The surfaces of a view that a renderer drew into its G-buffer, with their depth into the view's depth
/// and their emissive light into the view's picture. A step that lights them takes it, so that it runs only on a view
/// whose surfaces were drawn.
/// </summary>
/// <param name="Constants">The constants that the prepass read, a <see cref="DrawConstants"/> row.</param>
/// <param name="Layers">The transparency's layers, or none when the view has no transparent surface.</param>
public readonly record struct DrawnSurfaces(GpuBuffer Constants, TransparencyLayers? Layers)
{
    /// <summary>
    /// The heap id of the layers' constants, which <c>LoadLayerPoint</c> takes; 0 when the view has no layers.
    /// </summary>
    public uint LayersId => Layers?.Constants.Id ?? 0;

    /// <summary>
    /// What a pass that reads the layers reads; nothing when the view has no layers.
    /// </summary>
    public ReadOnlySpan<GpuResource> LayerReads => Layers is { } layers ? layers.Reads.Span : [];
}

/// <summary>
/// The transparency's layers of a view, which a renderer resolves after its prepass, for a gem that writes
/// a layer of an image of <see cref="SurfaceImages"/>: <c>LoadLayerPoint</c> of <c>Shading/Layers.slang</c>
/// reads the surface of each layer.
/// </summary>
/// <param name="Constants">The layers' constants, a <see cref="TransparencyConstants"/> row, which
/// <c>LoadLayerPoint</c> takes.</param>
/// <param name="Reads">What a pass that reads the layers reads.</param>
public readonly record struct TransparencyLayers(GpuBuffer Constants, ReadOnlyMemory<GpuResource> Reads);

/// <summary>
/// How a renderer's shading draws a debug view in place of the light (<see cref="DebugView.Surface"/>): its number in
/// the <c>DebugView</c> of <c>Shading/GBuffer.slang</c>, and what the output shows.
/// </summary>
public readonly record struct SurfaceDebugView(uint ShaderView, SurfaceDebugKind Kind)
{
    // The numbers of the shaders' DebugView.
    public const uint Albedo = 1;
    public const uint Normal = 2;
    public const uint Roughness = 3;
    public const uint Metalness = 4;
    public const uint Occlusion = 5;
    public const uint IndirectDiffuse = 6;
    public const uint Emissive = 7;
    public const uint Unlit = 8;
    public const uint LightingOnly = 9;
    public const uint EnvironmentVisibility = 10;
    public const uint SurfaceOcclusion = 12;
    public const uint BentNormal = 13;
    public const uint DirectionalVisibility = 15;
}

/// <summary>
/// What the output shows for a debug view that the shading draws.
/// </summary>
public enum SurfaceDebugKind
{
    /// <summary>
    /// A colour of each surface, which the shading draws in place of the light, encoded for the screen.
    /// </summary>
    Surface,

    /// <summary>
    /// A value of each surface, such as its normal, which the shading draws in place of the light, stored as it is, so
    /// a tool reads it back with no curve.
    /// </summary>
    SurfaceValue,

    /// <summary>
    /// Light, which the shading draws in place of the picture's light, shown as the picture is.
    /// </summary>
    Light,
}

/// <summary>
/// The draws that the culling kept, which a GPU culling gem makes for each view. A list holds the indirect arguments
/// of each batch at its first draw, and a count for each batch.
/// </summary>
/// <remarks>
/// List 0 holds the draws that the early culling kept, list 1 those that the late culling kept, then one list for each
/// of <see cref="CasterViews"/> and one for each of <see cref="AuxiliaryViews"/>. Each argument is five 32-bit
/// integers, as <see cref="DrawPass.DrawIndexedIndirectCount"/> reads them, and draws with <see cref="Indices"/>.
/// </remarks>
public readonly record struct DrawLists
{
    public const int EarlyList = 0;

    public const int LateList = 1;

    public const int FirstCasterList = 2;

    public const uint ArgumentBytes = 20;

    /// <summary>
    /// The bytes of one proxy draw's arguments: four 32-bit integers, as
    /// <see cref="DrawPass.DrawIndirectCount"/> reads them.
    /// </summary>
    public const uint ProxyArgumentBytes = 16;

    public required GpuBuffer Arguments { get; init; }

    public required GpuBuffer Counts { get; init; }

    /// <summary>
    /// The slots of the lists: the index of the instance that each instance id of a draw draws. A draw pass reads it
    /// as <c>DrawConstants.InstanceSlots</c>.
    /// </summary>
    public required GpuBuffer Slots { get; init; }

    /// <summary>
    /// The index buffer that the draws read: the scene's, or the levels of detail's.
    /// </summary>
    public required GpuBuffer Indices { get; init; }

    /// <summary>
    /// The draws of all the batches in one list.
    /// </summary>
    public required int DrawCount { get; init; }

    public required int BatchCount { get; init; }

    /// <summary>
    /// The first list of the <see cref="AuxiliaryViews"/>, after the lists of the <see cref="CasterViews"/>.
    /// </summary>
    public required int FirstAuxiliaryList { get; init; }

    /// <summary>
    /// One draw of a proxy quad for each batch of each list, by list and then batch: six vertices for each of the
    /// batch's instances past their mesh's proxy distance. A proxy gem's shaders draw it, with no indices.
    /// </summary>
    public GpuBuffer ProxyArguments { get; init; }

    /// <summary>
    /// The count of proxy draws of each batch of each list: 0 or 1.
    /// </summary>
    public GpuBuffer ProxyCounts { get; init; }

    /// <summary>
    /// The range of the draws of <paramref name="batch"/>, the <paramref name="index"/>th batch, in list
    /// <paramref name="list"/>.
    /// </summary>
    public IndirectRange GetRange(int list, int index, in SceneBatch batch) =>
        new(
            (((ulong)list * (ulong)DrawCount) + (ulong)batch.FirstDraw) * ArgumentBytes,
            (((ulong)list * (ulong)BatchCount) + (ulong)index) * sizeof(uint),
            (uint)batch.MaxDraws
        );

    /// <summary>
    /// The proxy draw of the <paramref name="index"/>th batch in list <paramref name="list"/>: its arguments' offset
    /// in <see cref="ProxyArguments"/> and its count's offset in <see cref="ProxyCounts"/>.
    /// </summary>
    public IndirectRange GetProxyRange(int list, int index) =>
        new(
            (((ulong)list * (ulong)BatchCount) + (ulong)index) * ProxyArgumentBytes,
            (((ulong)list * (ulong)BatchCount) + (ulong)index) * sizeof(uint),
            1
        );
}

/// <summary>
/// Views from the lights, which a gem makes for each view, such as for shadow maps: the culling keeps the casters
/// that each one sees.
/// </summary>
/// <param name="ClipFromWorld">The matrix of each view.</param>
/// <param name="Frustums">The frustum of each view, which the culling keeps the casters in: Bevy's frustum of each
/// light view, which a point or spot light ends at its range.</param>
/// <param name="TexelSizes">The metres across a texel of each view's map, which the levels of detail of its casters
/// follow; 0 for a view whose casters follow the camera's levels, and for a GPU view, whose own row holds it.</param>
/// <param name="GpuViews">The views that the gem writes on the GPU in <see cref="RenderStage.LightViewSetup"/>, a
/// <see cref="GpuCullView"/> each, whose frustums, texel sizes and least radii replace those of the first views. None
/// when it writes none.</param>
/// <param name="GpuViewCount">How many of the first views the GPU views replace. They keep only the casters whose
/// shadow can fall on what the camera sees. The views after them keep each caster in their frustum, as a map that
/// outlasts the frame needs.</param>
public readonly record struct CasterViews(
    ReadOnlyMemory<Matrix4x4> ClipFromWorld,
    ReadOnlyMemory<FrustumPlanes> Frustums,
    ReadOnlyMemory<float> TexelSizes,
    GpuBuffer GpuViews = default,
    int GpuViewCount = 0
);

/// <summary>
/// Other views of the opaque scene, which a gem makes for each view and draws into, such as a view from above: the
/// culling keeps the opaque instances that each one sees.
/// </summary>
/// <param name="ClipFromWorld">The matrix of each view.</param>
/// <param name="Frustums">The frustum of each view, which the culling keeps the instances in.</param>
/// <param name="TexelSizes">The metres across a texel of each view, which the levels of detail of its instances
/// follow.</param>
public readonly record struct AuxiliaryViews(
    ReadOnlyMemory<Matrix4x4> ClipFromWorld,
    ReadOnlyMemory<FrustumPlanes> Frustums,
    ReadOnlyMemory<float> TexelSizes
);

/// <summary>
/// The eye's adaptation of a view, which an auto exposure gem keeps: one float in its buffer, the exposure in stops
/// that the gem's tonemap applies, as the frame before left it. A renderer's ambient floor can follow it.
/// </summary>
public readonly record struct AdaptedExposure(GpuBuffer Exposure);

/// <summary>
/// Cheap stand-ins that draw a mesh far away, which a gem makes once a frame: the size of each
/// mesh's stand-in for the culling, and the shaders that draw the quads of <see cref="DrawLists.ProxyArguments"/>.
/// </summary>
/// <remarks>
/// A pass that draws proxies puts the draw constants' heap id at its header's x and <see cref="Table"/>'s at its
/// y. The pixel entries take no material: the gem's table gives the surface.
/// </remarks>
/// <param name="Texels">A float for each mesh, by its index: the texels across a view of its proxy, or 0 for a mesh
/// with none. The culling draws an instance as its proxy when it covers fewer pixels than that, so a proxy is never
/// magnified.</param>
/// <param name="Table">The gem's own row of each mesh, which only its shaders read.</param>
/// <param name="Vertex">The vertex entry of the quads.</param>
/// <param name="DepthPixel">The pixel entry of a shadow map, which cuts out the proxy's shape.</param>
/// <param name="Reads">What the entries read beyond the scene.</param>
public readonly record struct MeshProxies(
    GpuBuffer Texels,
    GpuBuffer Table,
    ShaderEntry Vertex,
    ShaderEntry DepthPixel,
    ReadOnlyMemory<GpuResource> Reads
);

/// <summary>
/// The light of the environment, filtered, which a gem makes from the <see cref="EnvironmentCube"/>: the constants that
/// <c>Shading/EnvironmentLight.slang</c> reads, and what the shading reads.
/// </summary>
public readonly record struct EnvironmentLight(GpuBuffer Constants, ReadOnlyMemory<GpuResource> Reads);

/// <summary>
/// The lit picture of a view, which a renderer makes when it has drawn and lit the surfaces of the view.
/// </summary>
/// <param name="Color">HDR, with the camera's exposure, at the view's <see cref="RenderView.Size"/>.</param>
public readonly record struct LitPicture(GpuTexture Color);

/// <summary>
/// The levels of detail of the scene's meshes, which a level of detail gem makes once a frame from the
/// <see cref="GpuScene"/>: for each mesh, its levels in an index buffer of their own, coarser and coarser.
/// </summary>
/// <remarks>
/// <see cref="Levels"/> holds a <c>GpuMeshLods</c> row for each mesh of the scene, by the mesh's index: its count of
/// levels, and for each level its
/// first index and index count in <see cref="Indices"/> and its error in the mesh's own metres. Level 0 is the mesh
/// itself. The indices are into the scene's vertex pool, with each mesh's vertex offset.
/// </remarks>
/// <param name="Levels">The <c>GpuMeshLods</c> rows, by mesh.</param>
/// <param name="Indices">The 32-bit indices of every level of every mesh.</param>
public readonly record struct MeshLods(GpuBuffer Levels, GpuBuffer Indices);

/// <summary>
/// Core's part of one of its views for the post effects: the camera effects that hold at its camera.
/// </summary>
public readonly record struct CameraView
{
    /// <summary>
    /// Core's view: its targets, its row and its matrices.
    /// </summary>
    public required RenderView View { get; init; }

    /// <summary>
    /// The pixel effects and the camera effects that hold at the view's camera, for the gems that apply them.
    /// </summary>
    public required ViewCameraEffects CameraEffects { get; init; }
}

/// <summary>
/// The environment in all directions, which a gem makes once a frame: six square faces side by side in one texture, in
/// Bevy's <c>CUBEMAP_TYPE_SEQUENCE_HORIZONTAL</c> order (+X, -X, +Y, -Y, -Z, +Z).
/// </summary>
/// <param name="Texture">The faces, HDR, without the camera's exposure.</param>
/// <param name="FaceSize">Texels along an edge of a face.</param>
/// <param name="Version">Changes each time the environment changes.</param>
public readonly record struct EnvironmentCube(GpuTexture Texture, int FaceSize, uint Version);

/// <summary>
/// The picture of a view after a resolve, at the view's <see cref="RenderView.OutputSize"/>, HDR with the
/// camera's exposure.
/// </summary>
public readonly record struct ResolvedPicture(GpuTexture Color);

/// <summary>
/// The picture of a view for the display, which a post effects gem makes: tonemapped, linear, at the view's
/// <see cref="RenderView.OutputSize"/>. Core's output encodes it for the window.
/// </summary>
public readonly record struct DisplayPicture(GpuTexture Color);
