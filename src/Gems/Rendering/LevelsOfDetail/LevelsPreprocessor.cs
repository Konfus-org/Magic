using System.Buffers;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Magic.Assets;
using Magic.Assets.Pipeline;
using Magic.Debugging;
using Magic.ForwardRendering;
using Magic.Utils;
using static Magic.LevelsOfDetail.meshoptimizer;

namespace Magic.LevelsOfDetail;

/// <summary>
/// Makes the levels of detail of each mesh of a model with meshoptimizer's <c>meshopt_simplify</c>, as the model loads.
/// </summary>
/// <remarks>
/// <see cref="AssetManager"/> caches the levels under the model's version, so a model is simplified once for each change
/// to its file. The chain follows meshoptimizer's README, "Simplification": each level is made from the level before,
/// with about half its indices, and the chain stops when the simplifier can remove no more triangles. Foliage, whose
/// leaves are many small parts each with its own border, keeps most of its triangles under a locked border: as the
/// README advises, the simplifier prunes the parts that it would make too small (meshopt_SimplifyPrune), and a step
/// that still keeps more than <see cref="StallRatio"/> of the level before is made again with
/// meshopt_simplifySloppy, which ignores the topology.
/// <para>
/// A mesh that shares a vertex position with another mesh of its model, as the tiles of a cut mesh do, is joined to it
/// along its border. Both meshoptimizer's pruning and meshopt_simplifySloppy without a lock move or remove the border
/// (meshoptimizer.h: the pruning works "regardless of the topological restrictions"), and then the meshes crack apart.
/// So a joined mesh is simplified with its border locked and nothing more, and each of its levels must keep each edge of
/// its border: a level that does not stops the chain, and the log says so.
/// </para>
/// </remarks>
internal sealed class LevelsPreprocessor : IAssetPreprocessor<Model, ModelLevels>
{
    /// <summary>
    /// The part of the level before that a step of meshopt_simplify keeps, above which it stalled and the step is made
    /// with meshopt_simplifySloppy.
    /// </summary>
    private const float StallRatio = 0.8f;

    /// <summary>
    /// Raised when the bytes written change shape, or the levels are made in a different way.
    /// </summary>
    public int Version => 3;

    public ModelLevels Preprocess(Model asset)
    {
        List<LevelRange> levels = [];
        List<uint> indices = [];

        // A mesh is joined when it shares a vertex position with another mesh. This is the mesh that holds each
        // position, or -1 when more than one does.
        bool[] isJoined = new bool[asset.Meshes.Length];
        Dictionary<Vector3, int> owners = [];
        for (int mesh = 0; mesh < asset.Meshes.Length; mesh++)
        {
            foreach (Vertex vertex in asset.Meshes[mesh].Vertices.Span)
            {
                if (owners.TryAdd(vertex.Position, mesh))
                    continue;

                int owner = owners[vertex.Position];
                if (owner == mesh)
                    continue;

                if (owner >= 0)
                    isJoined[owner] = true;

                isJoined[mesh] = true;
                owners[vertex.Position] = -1;
            }
        }

        int joined = 0;
        int joinedLevels = 0;
        for (int mesh = 0; mesh < asset.Meshes.Length; mesh++)
        {
            int before = levels.Count;
            AddLevels(asset.Meshes[mesh], mesh, isJoined[mesh], levels, indices);
            if (isJoined[mesh])
            {
                joined++;
                joinedLevels += levels.Count - before;
            }
        }

        if (joined > 0)
        {
            Log.Info(
                $"{joined} of the model's {asset.Meshes.Length} meshes share their border, and each of their {joinedLevels} levels kept it."
            );
        }

        return new ModelLevels([.. levels], [.. indices]);
    }

    public void Write(ModelLevels value, IBufferWriter<byte> bytes)
    {
        MemoryMarshal.Write(
            bytes.GetSpan(Unsafe.SizeOf<Header>()),
            new Header(value.Levels.Length, value.Indices.Length)
        );
        bytes.Advance(Unsafe.SizeOf<Header>());
        bytes.Write(MemoryMarshal.AsBytes(value.Levels.AsSpan()));
        bytes.Write(MemoryMarshal.AsBytes(value.Indices.AsSpan()));
    }

    public Result<ModelLevels> Read(ReadOnlySpan<byte> bytes)
    {
        if (!MemoryMarshal.TryRead(bytes, out Header header))
            return Result.Failure("the entry is cut short.");

        bytes = bytes[Unsafe.SizeOf<Header>()..];
        int levelBytes = header.LevelCount * Unsafe.SizeOf<LevelRange>();
        int indexBytes = header.IndexCount * sizeof(uint);
        if (header.LevelCount < 0 || header.IndexCount < 0 || bytes.Length < (long)levelBytes + indexBytes)
            return Result.Failure("the entry is cut short.");

        LevelRange[] levels = MemoryMarshal.Cast<byte, LevelRange>(bytes[..levelBytes]).ToArray();
        uint[] indices = MemoryMarshal.Cast<byte, uint>(bytes.Slice(levelBytes, indexBytes)).ToArray();
        foreach (LevelRange level in levels)
        {
            if (
                level.FirstIndex < 0
                || level.IndexCount < 0
                || (long)level.FirstIndex + level.IndexCount > indices.Length
            )
                return Result.Failure("a level's indices are past the end of the indices.");
        }

        return Result.Success(new ModelLevels(levels, indices));
    }

    /// <summary>
    /// The edges of the triangles of <paramref name="indices"/> by the positions of their ends, each once; with
    /// <paramref name="isBorderOnly"/>, only the edges of one triangle, which are the border.
    /// </summary>
    private static HashSet<long> GetEdges(ReadOnlySpan<uint> indices, int[] positions, bool isBorderOnly)
    {
        Dictionary<long, int> uses = [];
        for (int i = 0; i + 2 < indices.Length; i += 3)
        {
            for (int corner = 0; corner < 3; corner++)
            {
                int a = positions[indices[i + corner]];
                int b = positions[indices[i + ((corner + 1) % 3)]];
                long edge = ((long)Math.Min(a, b) << 32) | (uint)Math.Max(a, b);
                uses[edge] = uses.GetValueOrDefault(edge) + 1;
            }
        }

        HashSet<long> edges = [];
        foreach ((long edge, int count) in uses)
        {
            if (!isBorderOnly || count == 1)
                edges.Add(edge);
        }

        return edges;
    }

    /// <summary>
    /// Adds the levels of <paramref name="mesh"/> after level 0, the mesh itself, to <paramref name="levels"/> and
    /// their indices to <paramref name="indices"/>. A mesh that <paramref name="isJoined"/> to another keeps its border
    /// at each level.
    /// </summary>
    private static unsafe void AddLevels(
        Mesh mesh,
        int index,
        bool isJoined,
        List<LevelRange> levels,
        List<uint> indices
    )
    {
        ReadOnlySpan<Vertex> vertices = mesh.Vertices.Span;
        uint[] previous = mesh.Indices.ToArray();
        uint[] next = new uint[previous.Length];
        int count = previous.Length;
        float error = 0;
        uint options = (uint)(
            isJoined ? meshopt_SimplifyLockBorder : meshopt_SimplifyLockBorder | meshopt_SimplifyPrune
        );

        // A joined mesh compares its levels with its border by positions, the same for vertices at one position, as
        // meshoptimizer joins them.
        int[] positionIds = [];
        HashSet<long> border = [];
        if (isJoined)
        {
            Dictionary<Vector3, int> ids = [];
            positionIds = new int[vertices.Length];
            for (int i = 0; i < vertices.Length; i++)
            {
                if (!ids.TryGetValue(vertices[i].Position, out int id))
                {
                    id = ids.Count;
                    ids[vertices[i].Position] = id;
                }

                positionIds[i] = id;
            }

            border = GetEdges(previous, positionIds, isBorderOnly: true);
        }

        fixed (Vertex* first = vertices)
        {
            // The position is the first 12 bytes of each vertex, as meshoptimizer reads it.
            float* positions = (float*)first;
            float scale = meshopt_simplifyScale(positions, (nuint)vertices.Length, Vertex.Size);
            for (int level = 1; level < MeshLods.MaxLevels; level++)
            {
                float levelError;
                int made;
                fixed (uint* from = previous)
                fixed (uint* to = next)
                {
                    // Half the indices of the level before, in whole triangles, at any error: the error that results
                    // picks the distance of the level. The border stays, so that the meshes of a model do not crack
                    // apart at the edges that they share.
                    made = (int)meshopt_simplify(
                        to,
                        from,
                        (nuint)count,
                        positions,
                        (nuint)vertices.Length,
                        Vertex.Size,
                        (nuint)(count / 6 * 3),
                        float.MaxValue,
                        options,
                        &levelError
                    );

                    // A step that stalled on many small parts, as leaves are, is made again without the topology. A
                    // joined mesh keeps the step: without the topology, its border would move.
                    if (!isJoined && made > count * StallRatio)
                    {
                        made = (int)meshopt_simplifySloppy(
                            to,
                            from,
                            (nuint)count,
                            positions,
                            (nuint)vertices.Length,
                            Vertex.Size,
                            null,
                            (nuint)(count / 6 * 3),
                            float.MaxValue,
                            &levelError
                        );
                    }

                    if (made == 0 || made >= count)
                        return;

                    meshopt_optimizeVertexCache(to, to, (nuint)made, (nuint)vertices.Length);
                }

                if (isJoined && !GetEdges(next.AsSpan(0, made), positionIds, isBorderOnly: false).IsSupersetOf(border))
                {
                    Log.Error(
                        $"Level {level} of mesh {index} lost an edge of the border that it shares with another mesh, so its chain stops at level {level - 1}."
                    );

                    return;
                }

                // Each level is made from the level before, so its error from the mesh is the sum of the errors of
                // the steps (README, "Advanced simplification"). The error is relative to the mesh's extents, and
                // the scale turns it into the mesh's metres.
                error += levelError;
                levels.Add(new LevelRange(index, indices.Count, made, error * scale));
                indices.AddRange(next.AsSpan(0, made));
                (previous, next) = (next, previous);
                count = made;
            }
        }
    }

    /// <summary>
    /// What leads the cached bytes: the counts of what follows, in native byte order like the rest.
    /// </summary>
    private readonly record struct Header(int LevelCount, int IndexCount);
}

/// <summary>
/// The levels of detail of a model's meshes after level 0, as <see cref="LevelsPreprocessor"/> makes them.
/// </summary>
/// <param name="Levels">Each level, by mesh and then from fine to coarse.</param>
/// <param name="Indices">The indices of all the levels, three for each triangle, into the vertices of their mesh.</param>
internal sealed record ModelLevels(LevelRange[] Levels, uint[] Indices);

/// <summary>
/// One level of detail of a mesh.
/// </summary>
/// <param name="Mesh">The index of the mesh in its model.</param>
/// <param name="FirstIndex">Its first index in <see cref="ModelLevels.Indices"/>.</param>
/// <param name="IndexCount">Its count of indices.</param>
/// <param name="Error">How far it can be from the mesh, in the mesh's metres.</param>
[StructLayout(LayoutKind.Sequential, Pack = 4)]
internal readonly record struct LevelRange(int Mesh, int FirstIndex, int IndexCount, float Error);
