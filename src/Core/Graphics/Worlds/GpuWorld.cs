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
    /// The most levels of detail a mesh has, its own indices included (<see cref="WorldMesh.LevelCount"/>).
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
    /// Counts the changes of <see cref="MeshList"/>: when it changes, a mesh came, or an index holds a different mesh,
    /// one that looks different (<see cref="WorldMesh"/>) or none.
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
    /// A <c>GpuDraw</c> row for each draw, by its index: the mesh and the level of detail that it draws.
    /// </summary>
    /// <remarks>
    /// The instances of one batch and one mesh are a draw group, which has a draw for each level of detail of the mesh,
    /// from the instance's first draw on.
    /// </remarks>
    public required GpuBuffer Draws { get; init; }

    public required ReadOnlyMemory<DrawBatch> Batches { get; init; }

    /// <summary>
    /// The draws of all the batches together: one for each level of detail of each draw group.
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
    public required uint FrameIndex { get; init; }

    /// <summary>
    /// How each mesh of <see cref="MeshList"/> is drawn, by the index of the mesh: its count of instances, the first of
    /// them, and that instance's batch.
    /// </summary>
    /// <remarks>
    /// It has no entry for a mesh past the end, which no instance draws.
    /// </remarks>
    public ReadOnlyMemory<MeshUse> MeshUses { get; init; }

    /// <summary>
    /// Counts the times that the instances were made again: when it changes, <see cref="MeshUses"/> may have changed,
    /// or the file of a material, a shader or a texture that they draw with.
    /// </summary>
    public uint InstancesVersion { get; init; }

    /// <summary>
    /// Counts the frames in which an instance moved: when it changes, something that a gem keeps across frames from
    /// the instances' places may be out of date.
    /// </summary>
    public uint MovedVersion { get; init; }

    /// <summary>
    /// The least corner of the world box around the instances that moved in the frame that <see cref="MovedVersion"/>
    /// last counted, where they were and where they are.
    /// </summary>
    /// <remarks>
    /// A gem that keeps something of a part of the world makes it again only when this box reaches that part.
    /// </remarks>
    public Vector3 MovedMin { get; init; }

    /// <summary>
    /// The greatest corner of that box.
    /// </summary>
    public Vector3 MovedMax { get; init; }

    /// <summary>
    /// Whether each mesh of <see cref="MeshList"/> waits for Core to bake the occlusion of its vertices, by the index
    /// of the mesh.
    /// </summary>
    /// <remarks>
    /// It has no entry for a mesh past the end.
    /// </remarks>
    internal ReadOnlyMemory<bool> PendingOcclusion { get; init; }

    /// <summary>
    /// Whether an instance moved since the caller last looked, and where.
    /// </summary>
    /// <remarks>
    /// <paramref name="seenVersion"/> is the <see cref="MovedVersion"/> that the caller last took in, and is set to the
    /// current one.
    /// </remarks>
    /// <returns>
    /// False when nothing moved. True when something moved: <paramref name="isPlaceKnown"/> is true when
    /// <see cref="MovedMin"/> and <see cref="MovedMax"/> hold the place of all the moves, and false when the caller
    /// missed a frame, so a move can be anywhere.
    /// </returns>
    public bool TakeMoves(ref uint seenVersion, out bool isPlaceKnown)
    {
        isPlaceKnown = true;
        if (seenVersion == MovedVersion)
            return false;

        // The box tells only where the last move was.
        isPlaceKnown = MovedVersion - seenVersion <= 1;
        seenVersion = MovedVersion;

        return true;
    }

    /// <summary>
    /// Whether Core still bakes the occlusion of the vertices (<see cref="Vertex.Occlusion"/>) of the mesh of index
    /// <paramref name="mesh"/> of <see cref="MeshList"/>.
    /// </summary>
    /// <remarks>
    /// A gem that bakes something of a mesh from its vertices waits until it is false. Core bakes the occlusion of a
    /// porous mesh that an opaque or masked material draws, one mesh at a time, before the passes of this frame that read
    /// the vertices.
    /// </remarks>
    public bool IsOcclusionPending(int mesh) =>
        (uint)mesh < (uint)PendingOcclusion.Length && PendingOcclusion.Span[mesh];
}
