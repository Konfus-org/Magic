using System.Drawing;
using System.Numerics;
using Magic.Assets;
using Magic.Graphics;

namespace Magic.ForwardRendering;

// The records that the rendering gems pass to each other. The forward renderer defines each one, and its summary
// names the gem that makes it. Its handles are good for the frame that it was made in.

/// <summary>
/// The world on the GPU this frame, which the forward renderer makes once a frame: its meshes, its instances, the
/// batches that draw them, its materials and its lights.
/// </summary>
/// <remarks>
/// The lists are the renderer's own, good until the next frame's scene. A batch draws its instances with one material
/// shader and one pipeline. Each instance is one draw: the culling writes the draws of a batch at its
/// <see cref="SceneBatch.FirstDraw"/>.
/// </remarks>
public readonly record struct GpuScene
{
    /// <summary>
    /// The scene's constants, as <c>ForwardRendering/Scene.slang</c>'s <c>SceneConstants</c>.
    /// </summary>
    public required GpuBuffer Constants { get; init; }

    public required GpuBuffer Vertices { get; init; }

    /// <summary>
    /// The 32-bit indices of every mesh, which the draws read with each mesh's first index and vertex offset.
    /// </summary>
    public required GpuBuffer Indices { get; init; }

    /// <summary>
    /// A <c>GpuMesh</c> row for each mesh.
    /// </summary>
    public required GpuBuffer Meshes { get; init; }

    /// <summary>
    /// A <c>GpuInstance</c> row for each instance.
    /// </summary>
    public required GpuBuffer Instances { get; init; }

    public required int InstanceCount { get; init; }

    /// <summary>
    /// Each mesh of <see cref="Meshes"/>, by its index: the model it is of, and its place in the model.
    /// </summary>
    public required ReadOnlyMemory<SceneMesh> MeshList { get; init; }

    /// <summary>
    /// The rows of the materials, at the byte offsets that the instances name.
    /// </summary>
    public required GpuBuffer Materials { get; init; }

    /// <summary>
    /// The failure table: the kind and the text of each failure that a mesh shows.
    /// </summary>
    public required GpuBuffer Failures { get; init; }

    /// <summary>
    /// A <c>GpuBatch</c> row for each of <see cref="Batches"/>, in the same order.
    /// </summary>
    public required GpuBuffer BatchRows { get; init; }

    /// <summary>
    /// The mesh of each draw group, by its index: the instances of one batch and one mesh, which draw together.
    /// </summary>
    public required GpuBuffer Groups { get; init; }

    /// <summary>
    /// The draw groups: <see cref="DrawCount"/> is <see cref="MeshLods.MaxLevels"/> draws for each.
    /// </summary>
    public required int GroupCount { get; init; }

    public required ReadOnlyMemory<SceneBatch> Batches { get; init; }

    /// <summary>
    /// The draws of all the batches together: one for each instance.
    /// </summary>
    public required int DrawCount { get; init; }

    /// <summary>
    /// A <c>ClusteredLight</c> row for each point and spot light, the point lights first.
    /// </summary>
    public required GpuBuffer Lights { get; init; }

    public required ReadOnlyMemory<SceneLight> LightList { get; init; }

    /// <summary>
    /// The directional light that lights the world, if one does.
    /// </summary>
    public required SceneSun? Sun { get; init; }

    /// <summary>
    /// The world's sky, if it has one.
    /// </summary>
    public required SceneSky? Sky { get; init; }

    /// <summary>
    /// Counts the frames that the scene was made in.
    /// </summary>
    public required uint FrameCount { get; init; }

    /// <summary>
    /// Whether the world was replaced, so that what gems keep across frames starts again.
    /// </summary>
    public required bool IsWorldNew { get; init; }

    /// <summary>
    /// How each mesh of <see cref="MeshList"/> is drawn, by the index of the mesh: its count of instances, the first of
    /// them, and that instance's batch. Empty for a mesh past the end, which no instance draws.
    /// </summary>
    public ReadOnlyMemory<SceneMeshUse> MeshUses { get; init; }

    /// <summary>
    /// Counts the times that the instances were made again: when it changes, <see cref="MeshUses"/> may have changed.
    /// </summary>
    public uint InstancesVersion { get; init; }

    /// <summary>
    /// Counts the frames in which an instance moved: when it changes, something that a gem keeps across frames from
    /// the instances' places may be out of date.
    /// </summary>
    public uint MovedVersion { get; init; }

    /// <summary>
    /// The least corner of the world box around the instances that moved in the frame that
    /// <see cref="MovedVersion"/> last counted, where they were and where they are. A gem that keeps something of a
    /// part of the world makes it again only when this box reaches that part.
    /// </summary>
    public Vector3 MovedMin { get; init; }

    /// <summary>
    /// The greatest corner of that box.
    /// </summary>
    public Vector3 MovedMax { get; init; }
}

/// <summary>
/// How a mesh of a <see cref="GpuScene"/> is drawn.
/// </summary>
/// <param name="InstanceCount">The instances that draw it.</param>
/// <param name="FirstInstance">The index of the first of them in <see cref="GpuScene.Instances"/>.</param>
/// <param name="Batch">The batch of that instance in <see cref="GpuScene.Batches"/>.</param>
public readonly record struct SceneMeshUse(int InstanceCount, int FirstInstance, int Batch);

/// <summary>
/// A mesh of a <see cref="GpuScene"/>: the model it is of, its index in the model, and its part of the pools.
/// </summary>
public readonly record struct SceneMesh(
    Handle<Model> Model,
    int Index,
    int FirstIndex,
    int IndexCount,
    int VertexOffset
);

/// <summary>
/// One batch of a <see cref="GpuScene"/>: its material shader and pipeline, and its part of the draws.
/// </summary>
/// <param name="Material">The material shader's struct, which the batch's entries are specialised with.</param>
/// <param name="Phase">Where in the frame it draws.</param>
/// <param name="AlphaMode">How its material's alpha mixes it with what is behind it, which picks its blend.</param>
/// <param name="IsDoubleSided">Whether its back faces draw too.</param>
/// <param name="CastsShadows">Whether it draws into the shadow maps.</param>
/// <param name="FirstDraw">The index of its first draw in each list of draws.</param>
/// <param name="MaxDraws">Its draws: its draw groups times <see cref="MeshLods.MaxLevels"/>, one for each level of
/// detail of each mesh.</param>
public readonly record struct SceneBatch(
    ShaderTypeArgument Material,
    BatchPhase Phase,
    AlphaMode AlphaMode,
    bool IsDoubleSided,
    bool CastsShadows,
    int FirstDraw,
    int MaxDraws
);

/// <summary>
/// Where in the frame a batch draws: Bevy's <c>RenderPhaseType</c>, from its material's alpha mode and transmission.
/// </summary>
public enum BatchPhase : byte
{
    Opaque,

    /// <summary>
    /// Opaque, with what is under the material's alpha cutoff cut out.
    /// </summary>
    Masked,

    /// <summary>
    /// Light goes through it: it draws over the opaque picture and refracts it, each instance on its own, back to
    /// front.
    /// </summary>
    Transmissive,

    /// <summary>
    /// It blends over what is behind it, each instance on its own, back to front.
    /// </summary>
    Transparent,
}

/// <summary>
/// A point or spot light of the scene, at its index in <see cref="GpuScene.Lights"/>.
/// </summary>
/// <param name="Position">Its position in the world.</param>
/// <param name="Direction">The direction that a spot light shines in; zero for a point light.</param>
/// <param name="Range">Metres that its light reaches.</param>
/// <param name="OuterAngle">Radians from a spot light's axis to its edge; 0 for a point light.</param>
/// <param name="CastsShadows">Whether it casts shadows.</param>
public readonly record struct SceneLight(
    Vector3 Position,
    Vector3 Direction,
    float Range,
    float OuterAngle,
    bool CastsShadows
)
{
    public bool IsSpot => OuterAngle > 0;
}

/// <summary>
/// The directional light that lights the world.
/// </summary>
/// <param name="DirectionToLight">The unit direction from the world towards the light.</param>
/// <param name="Illuminance">Its colour times its lux, as it reaches the world.</param>
/// <param name="AngularSize">Radians across its disc.</param>
/// <param name="Mode">Whether it is the sun, the moon or a light alone.</param>
/// <param name="CastsShadows">Whether it casts shadows.</param>
/// <param name="ShadowDepthBias">The metres that a receiver moves towards the light before its shadow test.</param>
/// <param name="ShadowNormalBias">
/// The texels that a receiver moves along its normal before its shadow test, before the shading's sqrt(2) for a
/// diagonal.
/// </param>
public readonly record struct SceneSun(
    Vector3 DirectionToLight,
    Vector3 Illuminance,
    float AngularSize,
    Ecs.Components.DirectionalLightMode Mode,
    bool CastsShadows,
    float ShadowDepthBias,
    float ShadowNormalBias
);

/// <summary>
/// The world's sky: the material that draws it and what its light is multiplied by.
/// </summary>
public readonly record struct SceneSky(Handle<Material> Material, float Brightness);

/// <summary>
/// One view of the frame, which the forward renderer makes for each camera: its targets and its matrices.
/// </summary>
/// <remarks>
/// The world draws at <see cref="Size"/>. The view's picture goes out at <see cref="OutputSize"/>, which a gem that
/// upscales takes it to.
/// </remarks>
public readonly record struct ForwardView
{
    /// <summary>
    /// Which view it is, as <see cref="RenderFrame.View"/>.
    /// </summary>
    public required int Index { get; init; }

    public required Size Size { get; init; }

    public required Size OutputSize { get; init; }

    /// <summary>
    /// The view's row, as <c>ForwardRendering/View.slang</c>'s <c>GpuView</c>.
    /// </summary>
    public required GpuBuffer View { get; init; }

    /// <summary>
    /// The prepass depth, reversed: 1 at the near plane and 0 at infinity.
    /// </summary>
    public required GpuTexture Depth { get; init; }

    /// <summary>
    /// The prepass normal, as n * 0.5 + 0.5.
    /// </summary>
    public required GpuTexture Normals { get; init; }

    /// <summary>
    /// The prepass motion, in UV units since the last frame.
    /// </summary>
    public required GpuTexture Motion { get; init; }

    /// <summary>
    /// The prepass's first word of Bevy's deferred gbuffer: the base colour in sRGB and the perceptual roughness.
    /// </summary>
    public required GpuTexture DeferredBase { get; init; }

    /// <summary>
    /// The prepass's third word of Bevy's deferred gbuffer: the reflectance, the metallic and the occlusion.
    /// </summary>
    public required GpuTexture DeferredProperties { get; init; }

    /// <summary>
    /// The lit picture, HDR, with the camera's exposure.
    /// </summary>
    public required GpuTexture Color { get; init; }

    public required ViewMatrices Matrices { get; init; }

    /// <summary>
    /// The camera's exposure: what the light is multiplied by, as Bevy's <c>Exposure::exposure</c>.
    /// </summary>
    public required float Exposure { get; init; }

    /// <summary>
    /// Whether the view has no history: its first frame, or one after a cut, so what gems keep for it starts again.
    /// </summary>
    public required bool IsReset { get; init; }

    public required uint FrameCount { get; init; }

    /// <summary>
    /// The point effects of the volumes that the view sees. A pass that reads an effect reads their rows.
    /// </summary>
    public required ViewPointEffects PointEffects { get; init; }

    /// <summary>
    /// The pixel effects and the camera effects that hold at the view's camera, for the gems that apply them.
    /// </summary>
    public required ViewCameraEffects CameraEffects { get; init; }
}

/// <summary>
/// The matrices of a view, with row vectors as System.Numerics has them. The projection is reversed and has no far
/// plane.
/// </summary>
/// <param name="ViewFromWorld">The world to the camera, which looks along its +Z.</param>
/// <param name="WorldFromView">The camera to the world.</param>
/// <param name="ClipFromView">The projection, without the jitter.</param>
/// <param name="ClipFromWorld">The world to the clip space, without the jitter.</param>
/// <param name="Position">The camera's position in the world.</param>
/// <param name="Near">Metres from the camera to its near plane.</param>
/// <param name="VerticalFieldOfView">The vertical field of view, in radians.</param>
/// <param name="Jitter">The sub-pixel offset of this frame's projection, in pixels.</param>
public readonly record struct ViewMatrices(
    Matrix4x4 ViewFromWorld,
    Matrix4x4 WorldFromView,
    Matrix4x4 ClipFromView,
    Matrix4x4 ClipFromWorld,
    Vector3 Position,
    float Near,
    float VerticalFieldOfView,
    Vector2 Jitter
);

/// <summary>
/// The draws that the culling kept, which a GPU culling gem makes for each view. A list holds the indirect arguments
/// of each batch at its first draw, and a count for each batch.
/// </summary>
/// <remarks>
/// List 0 holds the draws that the early culling kept, list 1 those that the late culling kept, then one list for each
/// of <see cref="ShadowViews"/> and one for each of <see cref="SkyOcclusionViews"/>. Each argument is five 32-bit
/// integers, as <see cref="DrawPass.DrawIndexedIndirectCount(GpuBuffer, GpuBuffer, GpuBuffer,
/// ReadOnlySpan{IndirectRange}, uint)"/> reads them, and draws with <see cref="Indices"/>.
/// </remarks>
public readonly record struct DrawLists
{
    public const int EarlyList = 0;

    public const int LateList = 1;

    public const int FirstShadowList = 2;

    public const uint ArgumentBytes = 20;

    /// <summary>
    /// The bytes of one impostor draw's arguments: four 32-bit integers, as
    /// <see cref="DrawPass.DrawIndirectCount(GpuBuffer, ulong, GpuBuffer, ulong, uint, uint)"/> reads them.
    /// </summary>
    public const uint ImpostorArgumentBytes = 16;

    public required GpuBuffer Arguments { get; init; }

    public required GpuBuffer Counts { get; init; }

    /// <summary>
    /// The slots of the lists: the index of the instance that each instance id of a draw draws. A draw pass reads it
    /// as <see cref="ForwardConstants.InstanceSlots"/>.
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
    /// One draw of an impostor quad for each batch of each list, by list and then batch: six vertices for each of the
    /// batch's instances past their mesh's impostor distance. An impostor gem's shaders draw it, with no indices.
    /// </summary>
    public GpuBuffer ImpostorArguments { get; init; }

    /// <summary>
    /// The count of impostor draws of each batch of each list: 0 or 1.
    /// </summary>
    public GpuBuffer ImpostorCounts { get; init; }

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
    /// The impostor draw of the <paramref name="index"/>th batch in list <paramref name="list"/>: its arguments' offset
    /// in <see cref="ImpostorArguments"/> and its count's offset in <see cref="ImpostorCounts"/>.
    /// </summary>
    public IndirectRange GetImpostorRange(int list, int index) =>
        new(
            (((ulong)list * (ulong)BatchCount) + (ulong)index) * ImpostorArgumentBytes,
            (((ulong)list * (ulong)BatchCount) + (ulong)index) * sizeof(uint),
            1
        );
}

/// <summary>
/// The views of the lights that cast shadows, which a shadow gem makes for each view: the culling keeps the shadow
/// casters that each one sees.
/// </summary>
/// <param name="ClipFromWorld">The matrix of each view.</param>
/// <param name="Frustums">The frustum of each view, which the culling keeps the casters in: Bevy's frustum of each
/// light view, which a point or spot light ends at its range.</param>
/// <param name="TexelSizes">The metres across a texel of each view's map, for a view of the sun's cascades, which the
/// levels of detail of its casters follow; 0 for a view whose casters follow the camera's levels.</param>
/// <param name="MinCasterRadii">The least radius in metres of a caster's bounding sphere that casts in each view; 0
/// for every caster.</param>
/// <param name="FittedCascades">The cascades of the sun that the shadow gem fits on the GPU in
/// <see cref="ForwardStages.ShadowSetup"/>, a <c>FittedCascade</c> each (<c>ForwardRendering/Lights.slang</c>), whose
/// frustums, texel sizes and least caster radii replace those of the first views; none when it fits none.</param>
/// <param name="FittedCascadeCount">How many of the first views the fitted cascades replace.</param>
/// <param name="MaskedCount">How many of the first views keep only the casters whose shadow can fall on what the
/// camera sees. The views after them keep each caster in their frustum, as a map that outlasts the frame needs.</param>
public readonly record struct ShadowViews(
    ReadOnlyMemory<Matrix4x4> ClipFromWorld,
    ReadOnlyMemory<FrustumPlanes> Frustums,
    ReadOnlyMemory<float> TexelSizes,
    ReadOnlyMemory<float> MinCasterRadii,
    GpuBuffer FittedCascades = default,
    int FittedCascadeCount = 0,
    int MaskedCount = int.MaxValue
);

/// <summary>
/// The views from above from which a sky occlusion gem draws the height of the scene, which such a gem makes for each
/// view: the culling keeps the opaque instances that each one sees.
/// </summary>
/// <param name="ClipFromWorld">The matrix of each view.</param>
/// <param name="Frustums">The frustum of each view, which the culling keeps the instances in.</param>
/// <param name="TexelSizes">The metres across a texel of each view, which the levels of detail of its instances
/// follow.</param>
public readonly record struct SkyOcclusionViews(
    ReadOnlyMemory<Matrix4x4> ClipFromWorld,
    ReadOnlyMemory<FrustumPlanes> Frustums,
    ReadOnlyMemory<float> TexelSizes
);

/// <summary>
/// How much of the sky's light reaches each point, which a sky occlusion gem makes for each view: the constants that
/// <c>ForwardRendering/SkyOcclusion.slang</c> reads, and what the shading reads.
/// </summary>
public readonly record struct SkyOcclusion(GpuBuffer Constants, ReadOnlyMemory<GpuResource> Reads);

/// <summary>
/// The eye's adaptation of a view, which an auto exposure gem keeps: one float in its buffer, the exposure in stops
/// that the gem's tonemap applies, as the frame before left it. The ambient floor follows it when
/// <see cref="ForwardRenderingSettings.IsAmbientFloorAdapted"/> is on.
/// </summary>
public readonly record struct AdaptedExposure(GpuBuffer Exposure);

/// <summary>
/// The impostors of the meshes, which an impostor gem makes once a frame: a row for each mesh, and the shaders that
/// draw the impostor quads of <see cref="DrawLists.ImpostorArguments"/>.
/// </summary>
/// <remarks>
/// A pass that draws impostors puts the forward constants' heap id at its header's x and <see cref="Table"/>'s at its
/// y. The pixel entries take no material: the impostor's atlas gives its surface.
/// </remarks>
/// <param name="Table">The impostor row of each mesh, by the index of the mesh, which the culling reads to send an
/// instance to its impostor.</param>
/// <param name="Vertex">The vertex entry of the quads.</param>
/// <param name="PrepassPixel">The pixel entry of the prepass, with the targets of the prepass.</param>
/// <param name="DepthPixel">The pixel entry of a shadow map, which cuts out the impostor's shape.</param>
/// <param name="Reads">What the entries read beyond the scene: the atlases.</param>
public readonly record struct Impostors(
    GpuBuffer Table,
    ShaderEntry Vertex,
    ShaderEntry PrepassPixel,
    ShaderEntry DepthPixel,
    ReadOnlyMemory<GpuResource> Reads
);

/// <summary>
/// The settings of the screen-space reflections, which a reflections gem makes for each view: the constants that
/// <c>ForwardRendering/ScreenSpaceReflections.slang</c> reads, so that the shading leaves the environment map's
/// specular light to the reflections, and what the shading reads.
/// </summary>
public readonly record struct ScreenSpaceReflections(GpuBuffer Constants, ReadOnlyMemory<GpuResource> Reads);

/// <summary>
/// The shadow maps of a view, which a shadow gem makes: the constants that <c>ForwardRendering/Shadows.slang</c> reads,
/// what the shading reads, and the cascades of the directional light.
/// </summary>
public readonly record struct ShadowMaps(
    GpuBuffer Constants,
    ReadOnlyMemory<GpuResource> Reads,
    ReadOnlyMemory<DirectionalCascade> Cascades
);

/// <summary>
/// One cascade of the directional light's shadow: Bevy's <c>DirectionalCascade</c>.
/// </summary>
public readonly record struct DirectionalCascade(Matrix4x4 ClipFromWorld, float TexelSize, float FarBound);

/// <summary>
/// The ambient occlusion of a view, which an ambient occlusion gem makes: the constants that
/// <c>ForwardRendering/AmbientOcclusion.slang</c> reads, and what the shading reads.
/// </summary>
public readonly record struct AmbientOcclusion(GpuBuffer Constants, ReadOnlyMemory<GpuResource> Reads);

/// <summary>
/// The light of the sky, filtered, which a sky light gem makes: the constants that
/// <c>ForwardRendering/EnvironmentMap.slang</c> reads, and what the shading reads.
/// </summary>
public readonly record struct SkyLight(GpuBuffer Constants, ReadOnlyMemory<GpuResource> Reads);

/// <summary>
/// The sky in all directions, which a sky gem makes once a frame: six square faces side by side in one texture, in
/// Bevy's <c>CUBEMAP_TYPE_SEQUENCE_HORIZONTAL</c> order (+X, -X, +Y, -Y, -Z, +Z).
/// </summary>
/// <param name="Texture">The faces, HDR, without the camera's exposure.</param>
/// <param name="FaceSize">Texels along an edge of a face.</param>
/// <param name="Version">Changes each time the sky changes.</param>
public readonly record struct SkyCube(GpuTexture Texture, int FaceSize, uint Version);

/// <summary>
/// How a temporal gem asks the views to draw, which it makes once a frame: the jitter of this frame's projection, and
/// the part of the picture's size that the world draws at.
/// </summary>
/// <param name="Offset">The jitter in pixels, each axis from -0.5 to 0.5.</param>
/// <param name="RenderScale">The part of the output's size that the world draws at; 1 when it does not upscale.</param>
/// <param name="MipBias">What the materials add to the level of each texture sample.</param>
public readonly record struct TemporalJitter(Vector2 Offset, float RenderScale, float MipBias);

/// <summary>
/// The lit picture of a view, which the forward renderer makes when it has drawn the view.
/// </summary>
/// <param name="Color">HDR, with the camera's exposure, at the view's <see cref="ForwardView.Size"/>.</param>
public readonly record struct LitPicture(GpuTexture Color);

/// <summary>
/// The picture of a view after a temporal gem, at the view's <see cref="ForwardView.OutputSize"/>, HDR with the
/// camera's exposure.
/// </summary>
public readonly record struct ResolvedPicture(GpuTexture Color);

/// <summary>
/// The picture of a view for the display, which a post effects gem makes: tonemapped, linear, at the view's
/// <see cref="ForwardView.OutputSize"/>. The forward renderer encodes it for the window.
/// </summary>
public readonly record struct DisplayPicture(GpuTexture Color);

/// <summary>
/// The levels of detail of the scene's meshes, which a level of detail gem makes once a frame from the
/// <see cref="GpuScene"/>: for each mesh, its levels in an index buffer of their own, coarser and coarser.
/// </summary>
/// <remarks>
/// <see cref="Levels"/> holds a <c>GpuMeshLods</c> row for each mesh of the scene, by the mesh's index: its count of
/// levels, the distance beyond which an impostor draws it in place of its levels (0 for none), and for each level its
/// first index and index count in <see cref="Indices"/> and its error in the mesh's own metres. Level 0 is the mesh
/// itself. The indices are into the scene's vertex pool, with each mesh's vertex offset.
/// </remarks>
/// <param name="Levels">The <c>GpuMeshLods</c> rows, by mesh.</param>
/// <param name="Indices">The 32-bit indices of every level of every mesh.</param>
public readonly record struct MeshLods(GpuBuffer Levels, GpuBuffer Indices)
{
    /// <summary>
    /// The most levels a mesh has.
    /// </summary>
    public const int MaxLevels = 8;
}
