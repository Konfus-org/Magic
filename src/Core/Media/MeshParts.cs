using System.Collections.Immutable;
using System.Numerics;
using System.Runtime.InteropServices;

namespace Magic.Media;

/// <summary>
/// The parts of a mesh's triangles: the sets of triangles that share the positions of their corners, such as each
/// needle or leaf of a tree.
/// </summary>
/// <param name="TriangleParts">The part of each triangle, from 0 to the count of parts - 1.</param>
/// <param name="Areas">The area of each part.</param>
/// <param name="Centres">The centre of each part: the centroid of its triangles, weighted by their areas. A part with
/// no area has its first corner as its centre.</param>
/// <param name="Radii">The distance from each part's centre to its farthest corner.</param>
/// <param name="Radius">Half the diagonal of the box around the triangles.</param>
public sealed record MeshParts(
    ImmutableArray<int> TriangleParts,
    ImmutableArray<double> Areas,
    ImmutableArray<Vector3> Centres,
    ImmutableArray<float> Radii,
    float Radius
)
{
    /// <summary>
    /// The fewest small parts of a mesh made of small parts, such as a tree's crown.
    /// </summary>
    public const int MinSmallParts = 256;

    /// <summary>
    /// The largest radius of a small part, as a part of the mesh's radius.
    /// </summary>
    public const float MaxSmallRatio = 0.05f;

    public int Count => Areas.Length;

    /// <summary>
    /// The parts of the triangles of <paramref name="indices"/>, by a union-find over the positions of their corners.
    /// </summary>
    public static MeshParts Find(ReadOnlySpan<Vertex> vertices, ReadOnlySpan<uint> indices)
    {
        int[] positionIds = GetPositionIds(vertices, out int positionCount);
        int[] parents = new int[positionCount];
        for (int i = 0; i < positionCount; i++)
        {
            parents[i] = i;
        }

        int triangleCount = indices.Length / 3;
        for (int triangle = 0; triangle < triangleCount; triangle++)
        {
            int a = FindRoot(parents, positionIds[indices[triangle * 3]]);
            int b = FindRoot(parents, positionIds[indices[(triangle * 3) + 1]]);
            parents[b] = a;
            parents[FindRoot(parents, positionIds[indices[(triangle * 3) + 2]])] = a;
        }

        int[] partOfRoot = new int[positionCount];
        Array.Fill(partOfRoot, -1);
        int[] triangleParts = new int[triangleCount];
        int partCount = 0;
        for (int triangle = 0; triangle < triangleCount; triangle++)
        {
            int root = FindRoot(parents, positionIds[indices[triangle * 3]]);
            if (partOfRoot[root] < 0)
                partOfRoot[root] = partCount++;

            triangleParts[triangle] = partOfRoot[root];
        }

        double[] areas = new double[partCount];
        Vector3[] centres = new Vector3[partCount];
        Vector3 min = new(float.MaxValue);
        Vector3 max = new(float.MinValue);
        for (int triangle = 0; triangle < triangleCount; triangle++)
        {
            Vector3 a = vertices[(int)indices[triangle * 3]].Position;
            Vector3 b = vertices[(int)indices[(triangle * 3) + 1]].Position;
            Vector3 c = vertices[(int)indices[(triangle * 3) + 2]].Position;
            float area = Vector3.Cross(b - a, c - a).Length() * 0.5f;
            int part = triangleParts[triangle];
            areas[part] += area;
            centres[part] += (a + b + c) / 3 * area;
            min = Vector3.Min(min, Vector3.Min(a, Vector3.Min(b, c)));
            max = Vector3.Max(max, Vector3.Max(a, Vector3.Max(b, c)));
        }

        bool[] isPlaced = new bool[partCount];
        for (int triangle = 0; triangle < triangleCount; triangle++)
        {
            int part = triangleParts[triangle];
            if (isPlaced[part])
                continue;

            // A part with no area has its first corner as its centre, so that it does not grow toward the origin.
            isPlaced[part] = true;
            centres[part] =
                areas[part] > 0 ? centres[part] / (float)areas[part] : vertices[(int)indices[triangle * 3]].Position;
        }

        float[] radii = new float[partCount];
        for (int i = 0; i < triangleCount * 3; i++)
        {
            int part = triangleParts[i / 3];
            radii[part] = Math.Max(radii[part], Vector3.Distance(vertices[(int)indices[i]].Position, centres[part]));
        }

        return new MeshParts(
            ImmutableCollectionsMarshal.AsImmutableArray(triangleParts),
            ImmutableCollectionsMarshal.AsImmutableArray(areas),
            ImmutableCollectionsMarshal.AsImmutableArray(centres),
            ImmutableCollectionsMarshal.AsImmutableArray(radii),
            Vector3.Distance(min, max) * 0.5f
        );
    }

    /// <summary>
    /// A number for each vertex, the same for vertices at one position, from 0 to <paramref name="count"/> - 1.
    /// </summary>
    public static int[] GetPositionIds(ReadOnlySpan<Vertex> vertices, out int count)
    {
        Dictionary<Vector3, int> ids = [];
        int[] positionIds = new int[vertices.Length];
        for (int i = 0; i < vertices.Length; i++)
        {
            if (!ids.TryGetValue(vertices[i].Position, out int id))
            {
                id = ids.Count;
                ids[vertices[i].Position] = id;
            }

            positionIds[i] = id;
        }

        count = ids.Count;

        return positionIds;
    }

    /// <summary>
    /// Whether the part is small, such as a needle or a leaf, and not a branch or a trunk.
    /// </summary>
    public bool IsSmall(int part) => Radii[part] <= Radius * MaxSmallRatio;

    /// <summary>
    /// Whether the mesh is made of at least <see cref="MinSmallParts"/> small parts with area, such as a tree's crown.
    /// </summary>
    public bool HasManySmallParts()
    {
        int count = 0;
        for (int part = 0; part < Count; part++)
        {
            if (IsSmall(part) && Areas[part] > 0)
                count++;
        }

        return count >= MinSmallParts;
    }

    /// <summary>
    /// The root of <paramref name="node"/>'s set in a union-find forest, with path halving.
    /// </summary>
    private static int FindRoot(int[] parents, int node)
    {
        while (parents[node] != node)
        {
            parents[node] = parents[parents[node]];
            node = parents[node];
        }

        return node;
    }
}
