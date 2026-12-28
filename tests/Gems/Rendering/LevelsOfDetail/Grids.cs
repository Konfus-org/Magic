using System.Linq;
using System.Numerics;
using Magic.Media;

namespace Magic.LevelsOfDetail.Tests;

/// <summary>
/// Makes the models that the tests give to the levels of detail.
/// </summary>
internal static class Grids
{
    /// <summary>
    /// A model of meshes that stand side by side along X, each a wavy square of 16 by 16 cells of a meter.
    /// </summary>
    /// <remarks>
    /// With a <paramref name="gap"/> of 0, each mesh shares the edge between them with the next.
    /// </remarks>
    public static Model Create(int meshes, float gap = 0) =>
        new() { Meshes = [.. Enumerable.Range(0, meshes).Select(mesh => CreateMesh(mesh * (16 + gap)))] };

    /// <summary>
    /// A model of a mesh of <paramref name="count"/> triangles that touch no other, each small in the mesh.
    /// </summary>
    public static Model CreateLeaves(int count)
    {
        Vertex[] vertices = new Vertex[count * 3];
        for (int i = 0; i < count; i++)
        {
            Vector3 corner = new(i % 20 * 5, i / 20 * 5, 0);
            vertices[i * 3].Position = corner;
            vertices[(i * 3) + 1].Position = corner + Vector3.UnitX;
            vertices[(i * 3) + 2].Position = corner + Vector3.UnitY;
        }

        return new Model
        {
            Meshes =
            [
                new Mesh
                {
                    Vertices = vertices,
                    Indices = Enumerable.Range(0, vertices.Length).Select(static index => (uint)index).ToArray(),
                },
            ],
        };
    }

    private static Mesh CreateMesh(float left)
    {
        const int Cells = 16;
        const int Row = Cells + 1;
        Vertex[] vertices = new Vertex[Row * Row];
        for (int i = 0; i < vertices.Length; i++)
        {
            float x = left + (i % Row);
            float z = i / Row;
            vertices[i].Position = new Vector3(x, 0.2f * MathF.Sin(x) * MathF.Cos(z), z);
        }

        List<uint> indices = [];
        for (uint z = 0; z < Cells; z++)
        {
            for (uint x = 0; x < Cells; x++)
            {
                uint corner = (z * Row) + x;
                indices.AddRange(corner, corner + Row, corner + 1, corner + 1, corner + Row, corner + Row + 1);
            }
        }

        return new Mesh { Vertices = vertices, Indices = indices.ToArray() };
    }
}
