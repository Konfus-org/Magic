using System.Numerics;
using Magic.Media;

namespace Magic.Graphics;

/// <summary>
/// The world on the GPU this frame, which Core makes once a frame: its meshes, its instances, the batches that draw
/// them, its materials and its lights.
/// </summary>
/// <remarks>
/// The lists are Core's own, good until the next frame's scene. A batch draws its instances with one material
/// shader and one pipeline. Each instance is one draw: the culling writes the draws of a batch at its
/// <see cref="SceneBatch.FirstDraw"/>.
/// </remarks>
public readonly record struct GpuScene
{
    /// <summary>
    /// The most levels of detail a mesh has: each draw group has a draw for each.
    /// </summary>
    public const int MaxLevels = 8;

    /// <summary>
    /// The scene's constants, as <c>Scene/Scene.slang</c>'s <c>SceneConstants</c>.
    /// </summary>
    public required GpuBuffer Constants { get; init; }

    /// <summary>
    /// The world as the game thread handed it for this frame: its cameras, its lights, its volumes and its sky.
    /// </summary>
    public required SceneFrame Frame { get; init; }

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

    public required ReadOnlyMemory<SceneBatch> Batches { get; init; }

    /// <summary>
    /// Each instance of a <see cref="BatchPhase.Transmissive"/> or <see cref="BatchPhase.Transparent"/> batch, which
    /// draws on its own, sorted by its distance from the view.
    /// </summary>
    public required ReadOnlyMemory<SceneSortedInstance> SortedInstances { get; init; }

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
    /// The light that the brightest directional light gives the ground, in lux, which an ambient floor can follow.
    /// </summary>
    public required float WorldIlluminance { get; init; }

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
/// An instance of a <see cref="GpuScene"/> that draws on its own, sorted by its distance from the view.
/// </summary>
/// <param name="Row">The index of its row in <see cref="GpuScene.Instances"/>.</param>
/// <param name="Batch">Its batch in <see cref="GpuScene.Batches"/>.</param>
/// <param name="Mesh">Its mesh in <see cref="GpuScene.MeshList"/>.</param>
/// <param name="Position">The place of its origin in the world.</param>
public readonly record struct SceneSortedInstance(int Row, int Batch, int Mesh, Vector3 Position);

/// <summary>
/// How a mesh of a <see cref="GpuScene"/> is drawn.
/// </summary>
/// <param name="InstanceCount">The instances that draw it.</param>
/// <param name="FirstInstance">The index of the first of them in <see cref="GpuScene.Instances"/>.</param>
/// <param name="Batch">The batch of that instance in <see cref="GpuScene.Batches"/>.</param>
public readonly record struct SceneMeshUse(int InstanceCount, int FirstInstance, int Batch);

/// <summary>
/// One batch of a <see cref="GpuScene"/>: its material shader and pipeline, and its part of the draws.
/// </summary>
/// <param name="Material">The material shader's struct, which the batch's entries are specialised with.</param>
/// <param name="Phase">Where in the frame it draws.</param>
/// <param name="AlphaMode">How its material's alpha mixes it with what is behind it, which picks its blend.</param>
/// <param name="IsDoubleSided">Whether its back faces draw too.</param>
/// <param name="CastsShadows">Whether it draws into the shadow maps.</param>
/// <param name="FirstDraw">The index of its first draw in each list of draws.</param>
/// <param name="MaxDraws">Its draws: its draw groups times <see cref="GpuScene.MaxLevels"/>, one for each level of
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
    /// <summary>
    /// The metres from a point or spot light at which a view of its casters starts, which the light rows hold for the
    /// shading's depth test. What is nearer to the light casts no shadow.
    /// </summary>
    /// <remarks>
    /// Bevy's <c>PointLight::DEFAULT_SHADOW_MAP_NEAR_Z</c> is 0.1. At 0.1 m, the body of a lantern around its own light
    /// cast no shadow, and the parts of it that were farther cast thin pieces of one. With 32-bit depth and the far
    /// plane at 0, the nearer start costs no precision that shows.
    /// </remarks>
    public const float ShadowMapNearZ = 0.02f;

    public bool IsSpot => OuterAngle > 0;
}

/// <summary>
/// The directional light that lights the world.
/// </summary>
/// <param name="DirectionToLight">The unit direction from the world towards the light.</param>
/// <param name="Illuminance">Its colour times its lux, as it reaches the world.</param>
/// <param name="AngularSize">Radians across its disc.</param>
/// <param name="Mode">Whether it is the sun, the moon or a light alone.</param>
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
    float ShadowDepthBias,
    float ShadowNormalBias
);
