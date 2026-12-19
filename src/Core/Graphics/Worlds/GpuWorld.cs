using System.Numerics;
using Magic.Graphics.Api;
using Magic.Media;

namespace Magic.Graphics.Worlds;

/// <summary>
/// The world on the GPU this frame, which Core makes once a frame: its meshes, its instances, the batches that draw
/// them, its materials and its sun.
/// </summary>
/// <remarks>
/// The lists are Core's own, good until the next frame's world. A batch draws its instances with one material
/// shader and one pipeline. Each instance is one draw: the culling writes the draws of a batch at its
/// <see cref="DrawBatch.FirstDraw"/>.
/// </remarks>
public readonly record struct GpuWorld
{
    /// <summary>
    /// The most levels of detail a mesh has: each draw group has a draw for each.
    /// </summary>
    public const int MaxLevels = 8;

    /// <summary>
    /// The world's constants, as <c>World/World.slang</c>'s <c>WorldConstants</c>.
    /// </summary>
    public required GpuBuffer Constants { get; init; }

    /// <summary>
    /// The world as the game thread handed it for this frame: its cameras, its lights, its post processing and its sky.
    /// </summary>
    public required WorldFrame Frame { get; init; }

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
    public required ReadOnlyMemory<WorldMesh> MeshList { get; init; }

    /// <summary>
    /// Counts the changes of <see cref="MeshList"/>: when it changes, a mesh came, or an index holds a different mesh
    /// or none.
    /// </summary>
    public int MeshesVersion { get; init; }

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

    public required ReadOnlyMemory<DrawBatch> Batches { get; init; }

    /// <summary>
    /// The draws of all the batches together: one for each instance.
    /// </summary>
    public required int DrawCount { get; init; }

    /// <summary>
    /// The directional light that lights the world, if one does.
    /// </summary>
    public required Sun? Sun { get; init; }

    /// <summary>
    /// The light that the brightest directional light gives the ground, in lux, which an ambient floor can follow.
    /// </summary>
    public required float Illuminance { get; init; }

    /// <summary>
    /// Counts the frames that the world on the GPU was made in.
    /// </summary>
    public required uint FrameCount { get; init; }

    /// <summary>
    /// How each mesh of <see cref="MeshList"/> is drawn, by the index of the mesh: its count of instances, the first of
    /// them, and that instance's batch. Empty for a mesh past the end, which no instance draws.
    /// </summary>
    public ReadOnlyMemory<MeshUse> MeshUses { get; init; }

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

    /// <summary>
    /// Whether each mesh of <see cref="MeshList"/> waits for Core to bake the occlusion of its vertices, by the index
    /// of the mesh. Empty for a mesh past the end.
    /// </summary>
    internal ReadOnlyMemory<bool> PendingOcclusion { get; init; }

    /// <summary>
    /// Whether Core still bakes the occlusion of the vertices (<see cref="Vertex.Occlusion"/>) of the mesh of index
    /// <paramref name="mesh"/> of <see cref="MeshList"/>. A gem that bakes something of a mesh from its vertices
    /// waits until it is false.
    /// </summary>
    /// <remarks>
    /// Core bakes the occlusion of a porous mesh that an opaque or masked material draws, one mesh a frame, before the
    /// passes of this frame that read the vertices.
    /// </remarks>
    public bool IsOcclusionPending(int mesh) =>
        (uint)mesh < (uint)PendingOcclusion.Length && PendingOcclusion.Span[mesh];
}
