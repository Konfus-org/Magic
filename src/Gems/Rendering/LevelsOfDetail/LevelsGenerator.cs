using System.Buffers;
using System.Collections.Immutable;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Magic.Debugging;
using Magic.Graphics.Worlds;
using Magic.Media;
using Magic.Media.Pipeline;
using Magic.Utils;
using static Magic.LevelsOfDetail.meshoptimizer;

namespace Magic.LevelsOfDetail;

/// <summary>
/// Makes the levels of detail of each mesh of a model with meshoptimizer's <c>meshopt_simplify</c>, as the model is
/// imported.
/// </summary>
/// <remarks>
/// <see cref="Assets"/> caches the levels under the model's version, so a model is simplified once for each change
/// to its file. The chain follows the README of meshoptimizer v1.3 (https://github.com/zeux/meshoptimizer),
/// "Simplification": each level is made from the level before, with about half its indices, and the chain stops when a
/// step keeps more than <see cref="StallRatio"/> of the level before. The border of a mesh is free, so the simplifier
/// makes each leaf of a tree from fewer triangles. The chain also stops before a level whose triangles have less than
/// <see cref="MinAreaRatio"/> of the area of the mesh's: such a level has lost or shrunk its leaves, and the tree looks
/// thin (Cook, Halstead, Planck and Ryu, "Stochastic Simplification of Aggregate Detail", SIGGRAPH 2007,
/// https://graphics.pixar.com/library/StochasticSimplification/: a level of many small parts must keep the area that
/// they cover).
/// <para>
/// A mesh of many small parts, such as the needles of a tree, gets few levels from the chain, so more levels come from
/// the stochastic pruning of the same paper where the chain stopped: each level keeps half the small parts of the level
/// before, in a fixed random order, and grows each part that it keeps about its center, so that the parts cover the
/// area of the small parts.
/// The changes from the paper are in the gem's THIRD-PARTY-NOTICES.md, "Stochastic pruning".
/// A grown part needs new vertices, which go after the mesh's own as its extra vertices (Core's
/// <c>IExtraGeometry</c>).
/// </para>
/// <para>
/// A mesh that shares a vertex position with another mesh of its model, as the tiles of a cut mesh do, is joined to it
/// along its border, and a free border lets the meshes crack apart. So a joined mesh is simplified with its border
/// locked (meshopt_SimplifyLockBorder), and each of its levels must keep each edge of its border: a level that does
/// not stops the chain, and the log says so.
/// </para>
/// </remarks>
internal sealed class LevelsGenerator(Log log) : IAssetGenerator<Model, ModelLevels>
{
    // The least part of the area of a mesh's triangles that a level keeps. Magic's own value: no source gives one.
    private const float MinAreaRatio = 0.9f;

    // The part of the level before that a step of meshopt_simplify keeps, above which it stalled and the chain stops.
    // Source: meshoptimizer v1.3 (https://github.com/zeux/meshoptimizer), demo/clusterlod.h, clodDefaultConfig:
    // simplify_threshold 0.85, which "considers clusters that don't reach the threshold stuck".
    private const float StallRatio = 0.85f;

    // The most pruned levels of a mesh. The last keeps 1/16 of the small parts, each grown to 4 times its size; a
    // tree smaller on the screen than that draws as its proxy. Magic's own value, with no source: four steps give a
    // proxy 16 times smaller in the area of its small parts, and a fifth step grows the parts past a leaf.
    private const int MaxPrunedSteps = 4;

    /// <summary>
    /// Raised when the bytes written change shape, or the levels are made in a different way.
    /// </summary>
    public int Version => 16;

    public string Tag => string.Empty;

    public Result<ModelLevels> Generate(Model source, string sourceName, string name)
    {
        List<LevelRange> levels = [];
        List<uint> indices = [];
        List<ExtraVertex> extraVertices = [];
        int[] extraCounts = new int[source.Meshes.Length];

        // A mesh is joined when it shares a vertex position with another mesh. This is the mesh that holds each
        // position, or -1 when more than one does.
        bool[] isJoined = new bool[source.Meshes.Length];
        Dictionary<Vector3, int> owners = [];
        for (int mesh = 0; mesh < source.Meshes.Length; mesh++)
        {
            foreach (Vertex vertex in source.Meshes[mesh].Vertices.Span)
            {
                if (owners.TryAdd(vertex.Position, mesh))
                    continue;

                int owner = owners[vertex.Position];
                if (owner == mesh)
                    continue;

                // The owners before it are marked already when more than one mesh holds the position.
                isJoined[owner >= 0 ? owner : mesh] = true;
                isJoined[mesh] = true;
                owners[vertex.Position] = -1;
            }
        }

        int joined = 0;
        int joinedLevels = 0;
        for (int mesh = 0; mesh < source.Meshes.Length; mesh++)
        {
            int before = levels.Count;
            (uint[] last, float error) = AddLevels(
                source.Meshes[mesh],
                sourceName,
                mesh,
                isJoined[mesh],
                levels,
                indices,
                log
            );
            if (isJoined[mesh])
            {
                joined++;
                joinedLevels += levels.Count - before;
            }

            // A mesh of many small parts goes on by pruning where simplifying stopped. Such a mesh can be joined to
            // another, as needles that touch the bark are, but a part that goes leaves no crack: the parts do not
            // join each other.
            extraCounts[mesh] = AddPrunedLevels(
                source.Meshes[mesh],
                mesh,
                last,
                levels.Count - before + 1,
                error,
                levels,
                indices,
                extraVertices
            );
        }

        if (joined > 0)
        {
            log.Info(
                $"{joined} of the {source.Meshes.Length} meshes of {sourceName} share their border, and each of their {joinedLevels} levels kept it."
            );
        }

        return Result.Success(new ModelLevels([.. levels], [.. indices], [.. extraVertices], extraCounts));
    }

    public void Write(ModelLevels value, IBufferWriter<byte> bytes)
    {
        MemoryMarshal.Write(
            bytes.GetSpan(Unsafe.SizeOf<Header>()),
            new Header(value.Levels.Length, value.Indices.Length, value.Vertices.Length, value.VertexCounts.Length)
        );
        bytes.Advance(Unsafe.SizeOf<Header>());
        bytes.Write(MemoryMarshal.AsBytes(value.Levels.AsSpan()));
        bytes.Write(MemoryMarshal.AsBytes(value.Indices.AsSpan()));
        bytes.Write(MemoryMarshal.AsBytes(value.Vertices.AsSpan()));
        bytes.Write(MemoryMarshal.AsBytes(value.VertexCounts.AsSpan()));
    }

    public Result<ModelLevels> Read(ReadOnlySpan<byte> bytes)
    {
        if (!MemoryMarshal.TryRead(bytes, out Header header))
            return Result.Failure("the entry is cut short.");

        bytes = bytes[Unsafe.SizeOf<Header>()..];
        if (header.LevelCount < 0 || header.IndexCount < 0 || header.VertexCount < 0 || header.MeshCount < 0)
            return Result.Failure("the entry is cut short.");

        long levelBytes = (long)header.LevelCount * Unsafe.SizeOf<LevelRange>();
        long indexBytes = (long)header.IndexCount * sizeof(uint);
        long vertexBytes = (long)header.VertexCount * Unsafe.SizeOf<ExtraVertex>();
        long countBytes = (long)header.MeshCount * sizeof(int);
        if (bytes.Length < levelBytes + indexBytes + vertexBytes + countBytes)
            return Result.Failure("the entry is cut short.");

        LevelRange[] levels = MemoryMarshal.Cast<byte, LevelRange>(bytes[..(int)levelBytes]).ToArray();
        bytes = bytes[(int)levelBytes..];
        uint[] indices = MemoryMarshal.Cast<byte, uint>(bytes[..(int)indexBytes]).ToArray();
        bytes = bytes[(int)indexBytes..];
        ExtraVertex[] vertices = MemoryMarshal.Cast<byte, ExtraVertex>(bytes[..(int)vertexBytes]).ToArray();
        bytes = bytes[(int)vertexBytes..];
        int[] vertexCounts = MemoryMarshal.Cast<byte, int>(bytes[..(int)countBytes]).ToArray();
        long extraVertices = 0;
        foreach (int count in vertexCounts)
        {
            if (count < 0)
                return Result.Failure("a mesh has fewer than no extra vertices.");

            extraVertices += count;
        }

        if (extraVertices != vertices.Length)
            return Result.Failure("the extra vertices of the meshes are not the vertices that the entry holds.");

        foreach (LevelRange level in levels)
        {
            if (level.Mesh < 0)
                return Result.Failure("a level is for no mesh.");

            if (
                level.FirstIndex < 0
                || level.IndexCount < 0
                || (long)level.FirstIndex + level.IndexCount > indices.Length
            )
            {
                return Result.Failure("a level's indices are past the end of the indices.");
            }
        }

        return Result.Success(new ModelLevels(levels, indices, vertices, vertexCounts));
    }

    // The sum of the areas of the triangles of indices.
    private static double GetArea(ReadOnlySpan<Vertex> vertices, ReadOnlySpan<uint> indices)
    {
        double area = 0;
        for (int i = 0; i + 2 < indices.Length; i += 3)
        {
            Vector3 first = vertices[(int)indices[i]].Position;
            Vector3 second = vertices[(int)indices[i + 1]].Position;
            Vector3 third = vertices[(int)indices[i + 2]].Position;
            area += Vector3.Cross(second - first, third - first).Length() * 0.5;
        }

        return area;
    }

    // A fixed random number for value: next() of splitmix64.c with value as its state, Sebastiano Vigna, 2015, public
    // domain (https://prng.di.unimi.it/splitmix64.c).
    private static ulong Hash(ulong value)
    {
        unchecked
        {
            value += 0x9E3779B97F4A7C15UL;
            value = (value ^ (value >> 30)) * 0xBF58476D1CE4E5B9UL;
            value = (value ^ (value >> 27)) * 0x94D049BB133111EBUL;

            return value ^ (value >> 31);
        }
    }

    // The edges of the triangles of indices by the positions of their ends, each once; with
    // isBorderOnly, only the edges of one triangle, which are the border.
    private static HashSet<long> GetEdges(ReadOnlySpan<uint> indices, int[] positions, bool isBorderOnly)
    {
        Dictionary<long, int> uses = [];
        for (int i = 0; i + 2 < indices.Length; i += 3)
        {
            for (int corner = 0; corner < 3; corner++)
            {
                int from = positions[indices[i + corner]];
                int to = positions[indices[i + ((corner + 1) % 3)]];
                long edge = ((long)Math.Min(from, to) << 32) | (uint)Math.Max(from, to);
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

    // Adds the levels of mesh after level 0, the mesh itself, to levels and
    // their indices to indices. A mesh that isJoined to another keeps its border
    // at each level.
    // Returns: The indices of the last level, which is the mesh itself when it has no other, and its error in the
    // mesh's metres.
    private static unsafe (uint[] Indices, float Error) AddLevels(
        Mesh mesh,
        string model,
        int index,
        bool isJoined,
        List<LevelRange> levels,
        List<uint> indices,
        Log log
    )
    {
        ReadOnlySpan<Vertex> vertices = mesh.Vertices.Span;
        uint[] previous = mesh.Indices.ToArray();
        uint[] next = new uint[previous.Length];
        int count = previous.Length;
        float error = 0;
        uint options = isJoined ? meshopt_SimplifyLockBorder : 0u;
        double minArea = GetArea(vertices, previous) * MinAreaRatio;

        // A joined mesh compares its levels with its border by positions, the same for vertices at one position, as
        // meshoptimizer joins them.
        int[] positionIds = [];
        HashSet<long> border = [];
        if (isJoined)
        {
            positionIds = MeshParts.GetPositionIds(vertices, out _);
            border = GetEdges(previous, positionIds, isBorderOnly: true);
        }

        fixed (Vertex* first = vertices)
        {
            // The position is the first 12 bytes of each vertex, as meshoptimizer reads it.
            float* positions = (float*)first;
            float scale = meshopt_simplifyScale(positions, (nuint)vertices.Length, Vertex.Size);
            for (int level = 1; level < GpuWorld.MaxLevels; level++)
            {
                float levelError;
                int made;
                fixed (uint* from = previous)
                fixed (uint* to = next)
                {
                    // Half the indices of the level before, in whole triangles, at any error: the error that results
                    // picks the distance of the level. The border of a joined mesh stays (options), so that the
                    // meshes of a model do not crack apart at the edges that they share.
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

                    if (made == 0 || made > count * StallRatio)
                        return (previous[..count], error * scale);

                    meshopt_optimizeVertexCache(to, to, (nuint)made, (nuint)vertices.Length);
                }

                if (GetArea(vertices, next.AsSpan(0, made)) < minArea)
                    return (previous[..count], error * scale);

                if (isJoined && !GetEdges(next.AsSpan(0, made), positionIds, isBorderOnly: false).IsSupersetOf(border))
                {
                    log.Warn(
                        $"Level {level} of mesh {index} of {model} lost an edge of the border that it shares with another mesh, so its chain stops at level {level - 1}."
                    );

                    return (previous[..count], error * scale);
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

            return (previous[..count], error * scale);
        }
    }

    // Adds the pruned levels of mesh after the level of source, the last that
    // simplifying made, to levels, their indices to indices, and the vertices of
    // their grown parts to extraVertices (Cook et al. 2007, "Stochastic pruning").
    // A part is the triangles of source that share positions with each other. A small part, such
    // as a needle or a leaf, can go; a large part, such as a branch, stays as it is in each level.
    // Returns: How many extra vertices the mesh's levels added: none for a mesh of too few small parts.
    private static unsafe int AddPrunedLevels(
        Mesh mesh,
        int index,
        uint[] source,
        int firstLevel,
        float sourceError,
        List<LevelRange> levels,
        List<uint> indices,
        List<ExtraVertex> extraVertices
    )
    {
        ReadOnlySpan<Vertex> vertices = mesh.Vertices.Span;
        int triangleCount = source.Length / 3;
        if (triangleCount < MeshParts.MinSmallParts)
            return 0;

        MeshParts parts = MeshParts.Create(vertices, source);
        ImmutableArray<int> triangleParts = parts.TriangleParts;
        ImmutableArray<double> areas = parts.Areas;
        ImmutableArray<Vector3> centers = parts.Centers;
        int partCount = parts.Count;

        // The triangles of each part one part after the other (a counting sort).
        int[] firstTriangles = new int[partCount + 1];
        foreach (int part in triangleParts)
        {
            firstTriangles[part + 1]++;
        }

        for (int part = 0; part < partCount; part++)
        {
            firstTriangles[part + 1] += firstTriangles[part];
        }

        int[] partTriangles = new int[triangleCount];
        int[] placed = firstTriangles[..partCount];
        for (int triangle = 0; triangle < triangleCount; triangle++)
        {
            partTriangles[placed[triangleParts[triangle]]++] = triangle;
        }

        // The small parts can go, in a fixed random order, so that the same mesh makes the same levels and each level
        // keeps the parts of the level after it (the paper's "pruning order"). The large parts stay in each level.
        List<int> smallParts = [];
        List<int> largeParts = [];
        double smallArea = 0;
        float smallRadius = 0;
        for (int part = 0; part < partCount; part++)
        {
            if (!parts.IsSmall(part))
            {
                largeParts.Add(part);

                continue;
            }

            smallParts.Add(part);
            smallArea += areas[part];
            smallRadius = Math.Max(smallRadius, parts.Radii[part]);
        }

        if (smallParts.Count < MeshParts.MinSmallParts || smallArea <= 0)
            return 0;

        int[] order = [.. smallParts];
        ulong[] keys = new ulong[order.Length];
        for (int i = 0; i < order.Length; i++)
        {
            keys[i] = Hash((ulong)order[i]);
        }

        Array.Sort(keys, order);

        int firstExtra = extraVertices.Count;
        int[] grown = new int[vertices.Length];
        uint[] levelIndices = new uint[source.Length];
        for (int step = 1; step <= MaxPrunedSteps && firstLevel + step - 1 < GpuWorld.MaxLevels; step++)
        {
            // The small parts that stay grow by the square root of the area lost, so that they cover the small parts'
            // area.
            int kept = order.Length >> step;
            double keptArea = 0;
            for (int i = 0; i < kept; i++)
            {
                keptArea += areas[order[i]];
            }

            if (keptArea <= 0)
                break;

            float scale = (float)Math.Sqrt(smallArea / keptArea);

            // Each vertex of a kept small part gets one grown copy in this level, after the mesh's vertices. A large
            // part keeps the mesh's own vertices.
            Array.Fill(grown, -1);
            int count = 0;
            foreach (int part in largeParts)
            {
                ReadOnlySpan<int> triangles = partTriangles.AsSpan(firstTriangles[part]..firstTriangles[part + 1]);
                count += CopyTriangles(source, triangles, levelIndices.AsSpan(count));
            }

            foreach (int part in order.AsSpan(0, kept))
            {
                ReadOnlySpan<int> triangles = partTriangles.AsSpan(firstTriangles[part]..firstTriangles[part + 1]);
                Span<uint> corners = levelIndices.AsSpan(count, triangles.Length * 3);
                count += CopyTriangles(source, triangles, corners);
                GrowPart(corners, vertices, centers[part], scale, grown, firstExtra, extraVertices);
            }

            fixed (uint* levelFirst = levelIndices)
            {
                meshopt_optimizeVertexCache(
                    levelFirst,
                    levelFirst,
                    (nuint)count,
                    (nuint)(vertices.Length + extraVertices.Count - firstExtra)
                );
            }

            // A small part that goes or grows moves the surface by about its size: the largest small part's radius,
            // grown. It adds to the error of the level that the pruning starts from.
            levels.Add(new LevelRange(index, indices.Count, count, sourceError + (smallRadius * scale)));
            indices.AddRange(levelIndices.AsSpan(0, count));
        }

        return extraVertices.Count - firstExtra;
    }

    // Copies the indices of triangles, which number the triangles of source, to the start of target.
    // Returns: How many indices it copied.
    private static int CopyTriangles(uint[] source, ReadOnlySpan<int> triangles, Span<uint> target)
    {
        for (int i = 0; i < triangles.Length; i++)
        {
            source.AsSpan(triangles[i] * 3, 3).CopyTo(target[(i * 3)..]);
        }

        return triangles.Length * 3;
    }

    // Turns the corners of a small part, which name vertices of the mesh, into the copies of the vertices in this
    // level, moved away from center by scale. grown holds the copy of each vertex, or -1: a vertex without one gets it
    // here, at the end of extraVertices, where the mesh's own start at firstExtra.
    private static void GrowPart(
        Span<uint> corners,
        ReadOnlySpan<Vertex> vertices,
        Vector3 center,
        float scale,
        int[] grown,
        int firstExtra,
        List<ExtraVertex> extraVertices
    )
    {
        for (int i = 0; i < corners.Length; i++)
        {
            int vertex = (int)corners[i];
            if (grown[vertex] < 0)
            {
                grown[vertex] = vertices.Length + extraVertices.Count - firstExtra;
                extraVertices.Add(new ExtraVertex(vertex, center + ((vertices[vertex].Position - center) * scale)));
            }

            corners[i] = (uint)grown[vertex];
        }
    }

    // What leads the cached bytes: the counts of what follows, in native byte order like the rest.
    private readonly record struct Header(int LevelCount, int IndexCount, int VertexCount, int MeshCount);
}
