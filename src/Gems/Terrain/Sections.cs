using System.Buffers;
using System.Globalization;
using System.Linq;
using System.Numerics;
using System.Runtime.CompilerServices;
using Magic.Debugging;
using Magic.Media;
using Magic.Media.Pipeline;
using Magic.Utils;

namespace Magic.Terrain;

/// <summary>
/// Cuts a model whose <c>.meta</c> has the tag <c>terrain</c> into its sections: square columns of all heights on a
/// grid of the domain's frame, named <c>&lt;section size&gt;/&lt;x&gt;_&lt;z&gt;</c> by their width in metres and their
/// place, counted in sections along x and z.
/// </summary>
/// <remarks>
/// <para>
/// A section holds each triangle of the model whose centre is in its column, with the vertices that it uses, relative
/// to the column's corner at height 0. The model's frame is the domain's. A mesh of the model gives the section a mesh
/// for each node of a quadtree over tiles of a quarter of the section: a node holds no more than
/// <see cref="TrianglesPerTile"/> triangles, unless it is one tile. Each mesh keeps the material slot of its mesh.
/// </para>
/// <para>
/// The root of the tree, the whole section, is always split, so the meshes of a section share their borders. The
/// levels of detail keep a border that two meshes of a model share (meshopt_SimplifyLockBorder), so two sections at
/// different levels do not crack apart. A section that is one mesh keeps no border, and the log says so.
/// </para>
/// </remarks>
internal sealed class Sections : IAssetGenerator<Model, Model>
{
    /// <summary>
    /// The most triangles that a node of tiles holds before it splits into its quarters, down to one tile. Magic's own value,
    /// with no source: a tile of that many triangles is one cheap draw, and many of them cull well.
    /// </summary>
    private const int TrianglesPerTile = 8192;

    /// <summary>
    /// The tiles along each side of a section. Magic's own value, with no source: 16 tiles let the culling drop the
    /// parts of a section that are out of view.
    /// </summary>
    private const int TilesPerSection = 4;

    /// <summary>
    /// The triangles of each mesh that a section was cut from, by section, so that the next section scans none of them.
    /// </summary>
    private readonly ConditionalWeakTable<Mesh, SectionBuckets> _buckets = [];

    public string Tag => "terrain";

    public int Version => 1;

    /// <summary>
    /// The name of the section of <paramref name="size"/> metres at <paramref name="x"/>, <paramref name="z"/>,
    /// counted in sections.
    /// </summary>
    public static string GetName(float size, int x, int z) =>
        string.Create(CultureInfo.InvariantCulture, $"{size}/{x}_{z}");

    public Result<Model> Generate(Model source, string name)
    {
        if (
            name.Split('/') is not [string sizeText, string place]
            || !float.TryParse(sizeText, NumberStyles.Float, CultureInfo.InvariantCulture, out float size)
            || !float.IsFinite(size)
            || size <= 0
            || place.Split('_') is not [string xs, string zs]
            || !int.TryParse(xs, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out int x)
            || !int.TryParse(zs, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out int z)
        )
            return Result.Failure($"\"{name}\" names no section: a name is <section size>/<x>_<z>.");

        List<Mesh> meshes = [];
        foreach (Mesh mesh in source.Meshes)
        {
            Cut(mesh, (x, z), size, meshes);
        }

        if (meshes.Count == 0)
            return Result.Failure("no triangle of its source has its centre in its column.");

        if (meshes.Count == 1)
            Log.Warn($"The terrain section {name} is one mesh, so its levels of detail do not keep its border.");

        Vector3 corner = new Vector3(x, 0, z) * size;

        return Result.Success(new Model { Meshes = [.. meshes], Origin = source.Origin + corner });
    }

    public void Write(Model value, IBufferWriter<byte> bytes) => value.Write(bytes);

    public Result<Model> Read(ReadOnlySpan<byte> bytes) => Model.Read(bytes);

    /// <summary>
    /// Adds to <paramref name="nodes"/> the triangles of <paramref name="cells"/> in the quarters of the node of
    /// <paramref name="side"/> tiles at <paramref name="x"/>, <paramref name="z"/>.
    /// </summary>
    private static void JoinQuarters(
        List<(int X, int Z)> cells,
        Dictionary<(int X, int Z), List<int>> triangles,
        int x,
        int z,
        int side,
        List<List<int>> nodes
    )
    {
        int half = side / 2;
        for (int quarter = 0; quarter < 4; quarter++)
        {
            int qx = x + (quarter % 2 * half);
            int qz = z + (quarter / 2 * half);
            List<(int X, int Z)> inside = cells.FindAll(cell =>
                cell.X >= qx && cell.X < qx + half && cell.Z >= qz && cell.Z < qz + half
            );
            Join(inside, triangles, qx, qz, half, nodes);
        }
    }

    /// <summary>
    /// The quadtree node of <paramref name="side"/> tiles at <paramref name="x"/>, <paramref name="z"/>: one tile of
    /// all the triangles of its <paramref name="cells"/> when they are few enough or the node is one tile, else its
    /// four quarters.
    /// </summary>
    private static void Join(
        List<(int X, int Z)> cells,
        Dictionary<(int X, int Z), List<int>> triangles,
        int x,
        int z,
        int side,
        List<List<int>> nodes
    )
    {
        if (cells.Count == 0)
            return;

        int count = 0;
        foreach ((int X, int Z) cell in cells)
        {
            count += triangles[cell].Count;
        }

        if (count <= TrianglesPerTile || side == 1)
        {
            List<int> node = [with(count)];
            foreach ((int X, int Z) cell in cells)
            {
                node.AddRange(triangles[cell]);
            }

            nodes.Add(node);

            return;
        }

        JoinQuarters(cells, triangles, x, z, side, nodes);
    }

    private static Vector3 GetCentre(ReadOnlySpan<Vertex> vertices, ReadOnlySpan<uint> indices, int first) =>
        (
            vertices[(int)indices[first]].Position
            + vertices[(int)indices[first + 1]].Position
            + vertices[(int)indices[first + 2]].Position
        ) / 3;

    /// <summary>
    /// The first index of each triangle of <paramref name="mesh"/> whose centre is in the column of
    /// <paramref name="size"/> metres at <paramref name="section"/>. The first ask for a mesh sorts all its triangles
    /// into their columns, so a later ask for another section of the mesh scans none.
    /// </summary>
    private List<int> GetSectionTriangles(Mesh mesh, (int X, int Z) section, float size)
    {
        SectionBuckets buckets = _buckets.GetValue(mesh, _ => new SectionBuckets());
        lock (buckets)
        {
            if (buckets.Size != size)
            {
                buckets.Size = size;
                buckets.Triangles.Clear();
                ReadOnlySpan<Vertex> vertices = mesh.Vertices.Span;
                ReadOnlySpan<uint> indices = mesh.Indices.Span;
                for (int i = 0; i + 2 < indices.Length; i += 3)
                {
                    Vector3 centre = GetCentre(vertices, indices, i);
                    (int X, int Z) column = ((int)MathF.Floor(centre.X / size), (int)MathF.Floor(centre.Z / size));
                    if (!buckets.Triangles.TryGetValue(column, out List<int>? list))
                    {
                        list = [];
                        buckets.Triangles[column] = list;
                    }

                    list.Add(i);
                }
            }

            return buckets.Triangles.TryGetValue(section, out List<int>? found) ? found : [];
        }
    }

    /// <summary>
    /// Adds to <paramref name="meshes"/> a mesh for each node of the triangles of <paramref name="mesh"/> whose
    /// centre is in the column of <paramref name="size"/> metres at <paramref name="section"/>, each with the vertices
    /// that its triangles use, relative to the column's corner at height 0.
    /// </summary>
    private void Cut(Mesh mesh, (int X, int Z) section, float size, List<Mesh> meshes)
    {
        ReadOnlySpan<Vertex> vertices = mesh.Vertices.Span;
        ReadOnlySpan<uint> indices = mesh.Indices.Span;
        Vector3 corner = new Vector3(section.X, 0, section.Z) * size;
        float tile = size / TilesPerSection;

        // Each triangle is in the column that holds its centre, so each is in one section of the model. The model's
        // triangles are sorted into their sections one time, so a section reads only its own.
        Dictionary<(int X, int Z), List<int>> triangles = [];
        int kept = 0;
        foreach (int i in GetSectionTriangles(mesh, section, size))
        {
            Vector3 centre = GetCentre(vertices, indices, i);

            // A centre on the column's far side can round into the next tile: it stays in the last one.
            Vector3 local = centre - corner;
            (int X, int Z) cell = (
                Math.Clamp((int)MathF.Floor(local.X / tile), 0, TilesPerSection - 1),
                Math.Clamp((int)MathF.Floor(local.Z / tile), 0, TilesPerSection - 1)
            );
            if (!triangles.TryGetValue(cell, out List<int>? list))
            {
                list = [];
                triangles[cell] = list;
            }

            list.Add(i);
            kept++;
        }

        if (kept == 0)
            return;

        List<List<int>> nodes = [];
        JoinQuarters([.. triangles.Keys.Order()], triangles, 0, 0, TilesPerSection, nodes);

        // Each triangle must land in one node; a cut that loses one is a fault of the tree.
        int joined = 0;
        foreach (List<int> node in nodes)
        {
            joined += node.Count;
        }

        if (joined != kept)
            throw new InvalidOperationException($"{joined} of the {kept} triangles of a section fell in a tile.");

        int[] remap = new int[vertices.Length];
        Array.Fill(remap, -1);
        foreach (List<int> starts in nodes)
        {
            List<Vertex> used = [];
            uint[] tileIndices = new uint[starts.Count * 3];
            for (int t = 0; t < starts.Count; t++)
            {
                for (int vertexOfTriangle = 0; vertexOfTriangle < 3; vertexOfTriangle++)
                {
                    int vertex = (int)indices[starts[t] + vertexOfTriangle];
                    if (remap[vertex] < 0)
                    {
                        remap[vertex] = used.Count;
                        used.Add(vertices[vertex] with { Position = vertices[vertex].Position - corner });
                    }

                    tileIndices[(t * 3) + vertexOfTriangle] = (uint)remap[vertex];
                }
            }

            // The next tile starts from no vertex used.
            foreach (int start in starts)
            {
                remap[indices[start]] = -1;
                remap[indices[start + 1]] = -1;
                remap[indices[start + 2]] = -1;
            }

            meshes.Add(
                new Mesh
                {
                    Vertices = used.ToArray(),
                    Indices = tileIndices,
                    MaterialSlot = mesh.MaterialSlot,
                }
            );
        }
    }

    /// <summary>
    /// The triangles of a mesh by the column that holds their centre, for the size of the column that was asked last.
    /// </summary>
    private sealed class SectionBuckets
    {
        public float Size;

        public Dictionary<(int X, int Z), List<int>> Triangles { get; } = [];
    }
}
