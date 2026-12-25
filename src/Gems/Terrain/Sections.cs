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
/// <para>
/// Core packs the positions of each mesh on a grid of its own, whose step along an axis is a power of two (<see
/// cref="Mesh.GetPositionStep"/>). Two meshes draw a vertex that they share at one place only when it is on the coarser
/// grid of the two. So each vertex on the border of a tile goes to the nearest point of a grid that the grid of each
/// mesh holds: its step is the step of a mesh as wide as half the section, or as high as the model when that is more. A
/// vertex inside a tile stays where the model has it. The corner of a section must be on that grid, which it is when
/// the section's size is a whole number of metres.
/// </para>
/// </remarks>
internal sealed class Sections : IAssetGenerator<Model, Model>
{
    /// <summary>
    /// The tag in the <c>.meta</c> of a model that terrain is cut from.
    /// </summary>
    internal const string TerrainTag = "terrain";

    // The most triangles that a node of tiles holds before it splits into its quarters, down to one tile. Magic's own
    // value, with no source: a tile of that many triangles is one cheap draw, and many of them cull well.
    private const int TrianglesPerTile = 8192;

    // The tiles along each side of a section. Magic's own value, with no source: 16 tiles let the culling drop the
    // parts of a section that are out of view.
    private const int TilesPerSection = 4;

    // The triangles of each mesh that a section was cut from, by section, so that the next section scans none of them.
    private readonly ConditionalWeakTable<Mesh, SectionBuckets> _buckets = [];

    public string Tag => TerrainTag;

    public int Version => 3;

    /// <summary>
    /// The name of the section of <paramref name="size"/> metres at <paramref name="x"/>, <paramref name="z"/>,
    /// counted in sections.
    /// </summary>
    public static string GetName(float size, int x, int z) =>
        string.Create(CultureInfo.InvariantCulture, $"{size}/{x}_{z}");

    public Result<Model> Generate(Model source, string sourceName, string name)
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
        {
            return Result.Failure($"\"{name}\" names no section: a name is <section size>/<x>_<z>.");
        }

        List<Mesh> meshes = [];
        foreach (Mesh mesh in source.Meshes)
        {
            Cut(mesh, (x, z), size, meshes);
        }

        if (meshes.Count == 0)
            return Result.Failure("no triangle of its source has its centre in its column.");

        if (meshes.Count == 1)
            ProcessLog.One.Warn(
                $"The terrain section {name} is one mesh, so its levels of detail do not keep its border."
            );

        Vector3 corner = new Vector3(x, 0, z) * size;

        return Result.Success(new Model { Meshes = [.. meshes], Origin = source.Origin + corner });
    }

    public void Write(Model value, IBufferWriter<byte> bytes) => ModelSerializer.Write(value, bytes);

    public Result<Model> Read(ReadOnlySpan<byte> bytes) => ModelSerializer.Read(bytes);

    // The triangles of cells, by the nodes of the quadtree under the node of side tiles at x, z: one node when they are
    // few enough or the node is one tile, else those of its four quarters. The root, the whole section, always splits.
    private static List<List<int>> SplitIntoNodes(
        List<(int X, int Z)> cells,
        Dictionary<(int X, int Z), List<int>> triangles,
        int x,
        int z,
        int side
    )
    {
        if (cells.Count == 0)
            return [];

        List<int> all = [.. cells.SelectMany(cell => triangles[cell])];
        if (side == 1 || (side < TilesPerSection && all.Count <= TrianglesPerTile))
            return [all];

        List<List<int>> nodes = [];
        int half = side / 2;
        for (int quarter = 0; quarter < 4; quarter++)
        {
            int qx = x + (quarter % 2 * half);
            int qz = z + (quarter / 2 * half);
            List<(int X, int Z)> inside = cells.FindAll(cell =>
                cell.X >= qx && cell.X < qx + half && cell.Z >= qz && cell.Z < qz + half
            );
            nodes.AddRange(SplitIntoNodes(inside, triangles, qx, qz, half));
        }

        return nodes;
    }

    // The tile of the section at corner that holds centre. A centre on the
    // column's far side can round into the next tile: it stays in the last one.
    private static (int X, int Z) GetTile(Vector3 centre, Vector3 corner, float size)
    {
        float tile = size / TilesPerSection;
        Vector3 local = centre - corner;

        return (
            Math.Clamp((int)MathF.Floor(local.X / tile), 0, TilesPerSection - 1),
            Math.Clamp((int)MathF.Floor(local.Z / tile), 0, TilesPerSection - 1)
        );
    }

    private static Vector3 Snap(Vector3 position, float step) =>
        new(
            MathF.Round(position.X / step) * step,
            MathF.Round(position.Y / step) * step,
            MathF.Round(position.Z / step) * step
        );

    private static Vector3 GetCentre(ReadOnlySpan<Vertex> vertices, ReadOnlySpan<uint> indices, int first) =>
        (
            vertices[(int)indices[first]].Position
            + vertices[(int)indices[first + 1]].Position
            + vertices[(int)indices[first + 2]].Position
        ) / 3;

    // Sorts all the triangles of mesh into their columns of size metres, so that each section of the mesh reads only its
    // own.
    private static SectionBuckets CreateBuckets(Mesh mesh, float size)
    {
        ReadOnlySpan<Vertex> vertices = mesh.Vertices.Span;
        ReadOnlySpan<uint> indices = mesh.Indices.Span;
        Dictionary<(int X, int Z), List<int>> triangles = [];
        HashSet<Vector3> border = [];

        // The tile of the first triangle at each position. A position is on a border when a triangle of another tile
        // uses it, also through another vertex at the same place.
        Dictionary<Vector3, (int X, int Z)> tiles = [];
        float low = float.MaxValue;
        float high = float.MinValue;
        for (int i = 0; i + 2 < indices.Length; i += 3)
        {
            Vector3 centre = GetCentre(vertices, indices, i);
            (int X, int Z) column = ((int)MathF.Floor(centre.X / size), (int)MathF.Floor(centre.Z / size));
            (int X, int Z) tile = GetTile(centre, new Vector3(column.X, 0, column.Z) * size, size);
            tile = ((column.X * TilesPerSection) + tile.X, (column.Z * TilesPerSection) + tile.Z);
            for (int vertexOfTriangle = 0; vertexOfTriangle < 3; vertexOfTriangle++)
            {
                Vector3 position = vertices[(int)indices[i + vertexOfTriangle]].Position;
                low = MathF.Min(low, position.Y);
                high = MathF.Max(high, position.Y);
                if (tiles.TryAdd(position, tile) || tiles[position] == tile)
                    continue;

                border.Add(position);
            }

            if (!triangles.TryGetValue(column, out List<int>? list))
            {
                list = [];
                triangles[column] = list;
            }

            list.Add(i);
        }

        // No mesh of a section is wider than the section or higher than the model, and none reaches farther from the
        // section's corner than this, so no mesh has a coarser step.
        float step = Mesh.GetPositionStep(
            MathF.Max(size, high - low) / 2,
            MathF.Max(size, MathF.Max(MathF.Abs(low), MathF.Abs(high)))
        );

        return new SectionBuckets(size, step, border, triangles);
    }

    // The mesh of the triangles that start at starts. It uses remap, which holds -1 for each vertex before the call and
    // after it, for the place of each vertex in the new mesh.
    private static Mesh CreateMesh(Mesh mesh, List<int> starts, Vector3 corner, SectionBuckets buckets, int[] remap)
    {
        ReadOnlySpan<Vertex> vertices = mesh.Vertices.Span;
        ReadOnlySpan<uint> indices = mesh.Indices.Span;
        List<Vertex> used = [];
        uint[] tileIndices = new uint[starts.Count * 3];
        for (int i = 0; i < tileIndices.Length; i++)
        {
            int vertex = (int)indices[starts[i / 3] + (i % 3)];
            if (remap[vertex] < 0)
            {
                remap[vertex] = used.Count;
                Vector3 position = vertices[vertex].Position;
                Vector3 local = position - corner;
                used.Add(
                    vertices[vertex] with
                    {
                        Position = buckets.Border.Contains(position) ? Snap(local, buckets.Step) : local,
                    }
                );
            }

            tileIndices[i] = (uint)remap[vertex];
        }

        // The next tile starts from no vertex used.
        foreach (int start in starts)
        {
            remap[indices[start]] = -1;
            remap[indices[start + 1]] = -1;
            remap[indices[start + 2]] = -1;
        }

        return new Mesh
        {
            Vertices = used.ToArray(),
            Indices = tileIndices,
            MaterialSlot = mesh.MaterialSlot,
        };
    }

    // Adds to meshes a mesh for each node of the triangles of mesh whose
    // centre is in the column of size metres at section, each with the vertices
    // that its triangles use, relative to the column's corner at height 0. A vertex on the border of a tile is on
    // the grid that the meshes share.
    private void Cut(Mesh mesh, (int X, int Z) section, float size, List<Mesh> meshes)
    {
        ReadOnlySpan<Vertex> vertices = mesh.Vertices.Span;
        ReadOnlySpan<uint> indices = mesh.Indices.Span;
        Vector3 corner = new Vector3(section.X, 0, section.Z) * size;
        SectionBuckets? buckets;
        // One thread sorts a mesh and the others wait, so that the sort's memory is used one time.
        lock (mesh)
        {
            if (!_buckets.TryGetValue(mesh, out buckets) || buckets.Size != size)
            {
                buckets = CreateBuckets(mesh, size);
                _buckets.AddOrUpdate(mesh, buckets);
            }
        }

        if (!buckets.Triangles.TryGetValue(section, out List<int>? own))
            return;

        // Each triangle is in the column that holds its centre, so each is in one section of the model. The model's
        // triangles are sorted into their sections one time, so a section reads only its own.
        Dictionary<(int X, int Z), List<int>> triangles = [];
        foreach (int i in own)
        {
            (int X, int Z) cell = GetTile(GetCentre(vertices, indices, i), corner, size);
            if (!triangles.TryGetValue(cell, out List<int>? list))
            {
                list = [];
                triangles[cell] = list;
            }

            list.Add(i);
        }

        int[] remap = new int[vertices.Length];
        Array.Fill(remap, -1);
        foreach (List<int> starts in SplitIntoNodes([.. triangles.Keys.Order()], triangles, 0, 0, TilesPerSection))
        {
            meshes.Add(CreateMesh(mesh, starts, corner, buckets, remap));
        }
    }

    // The triangles of a mesh by the column that holds their centre, for the size of the column that was asked last,
    // with the positions on the border of a tile and the step of their grid.
    private sealed record SectionBuckets(
        float Size,
        float Step,
        HashSet<Vector3> Border,
        Dictionary<(int X, int Z), List<int>> Triangles
    );
}
