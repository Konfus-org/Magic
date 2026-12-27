using System.Linq;
using System.Numerics;
using System.Text;
using Magic.Ecs.Components;
using Magic.Media;
using Magic.Media.Pipeline;
using Magic.Utils;
using Xunit;

namespace Magic.AssimpModelImporter.Tests;

/// <summary>
/// A model file as a model in the frame of the engine: one mesh for each material, with what a renderer needs.
/// </summary>
public sealed class ImporterTests
{
    // A triangle in the plane z = 1, which its file sees from the front.
    private const string Triangle = """
        v 0 0 1
        v 2 0 1
        v 0 1 1
        f 1 2 3

        """;

    [Fact]
    public async Task ATriangleKeepsItsPlaceWithZTurnedAround()
    {
        Result<Model> model = await ImportAsync(Triangle).ConfigureAwait(true);

        Assert.Equivalent(
            new Vector3[] { new(0, 0, -1), new(2, 0, -1), new(0, 1, -1) },
            GetMesh(model).Vertices.ToArray().Select(static vertex => vertex.Position),
            strict: true
        );
    }

    [Fact]
    public async Task ATriangleTurnsTheWayThatItsNormalPoints()
    {
        Result<Model> model = await ImportAsync(Triangle).ConfigureAwait(true);

        Mesh mesh = GetMesh(model);
        Vertex[] corners = [.. mesh.Indices.ToArray().Select(index => mesh.Vertices.Span[(int)index])];
        Vector3 face = Vector3.Cross(
            corners[1].Position - corners[0].Position,
            corners[2].Position - corners[0].Position
        );
        Assert.Equal((-Vector3.UnitZ, -Vector3.UnitZ), (Vector3.Normalize(face), corners[0].Normal));
    }

    [Fact]
    public async Task AFaceOfFourCornersBecomesTwoTriangles()
    {
        Result<Model> model = await ImportAsync("v 0 0 0\nv 1 0 0\nv 1 1 0\nv 0 1 0\nf 1 2 3 4\n").ConfigureAwait(true);

        Assert.Equal(6, GetMesh(model).Indices.Length);
    }

    [Fact]
    public async Task TheOriginOfTheSettingsBecomesThePlaceZero()
    {
        ModelImport import = new() { Origin = new Vector3(0, 0, -1) };

        Result<Model> model = await ImportAsync(Triangle, import).ConfigureAwait(true);

        Assert.Equivalent(
            new Vector3[] { new(0, 0, 0), new(2, 0, 0), new(0, 1, 0) },
            GetMesh(model).Vertices.ToArray().Select(static vertex => vertex.Position),
            strict: true
        );
    }

    [Fact]
    public async Task AMeshWithNoTextureCoordinatesGetsATileOnEachFourMetersFromAbove()
    {
        Result<Model> model = await ImportAsync("v 0 0 0\nv 8 0 0\nv 0 0 -2\nf 1 2 3\n").ConfigureAwait(true);

        Assert.Equivalent(
            new Vector2[] { new(0, 0), new(2, 0), new(0, 0.5f) },
            GetMesh(model).Vertices.ToArray().Select(static vertex => vertex.Uv),
            strict: true
        );
    }

    [Fact]
    public async Task EachMaterialIsAMeshInTheOrderOfItsFirstUse()
    {
        const string Text = """
            v 0 0 0
            v 1 0 0
            v 0 1 0
            v 5 0 0
            v 6 0 0
            v 5 1 0
            usemtl wood
            f 1 2 3
            usemtl brass
            f 4 5 6

            """;

        Result<Model> model = await ImportAsync(Text).ConfigureAwait(true);

        Assert.Equal(
            [(0, 0f), (1, 5f)],
            model.Value?.Meshes.Select(static mesh =>
                (mesh.MaterialSlot, mesh.Vertices.ToArray().Min(static vertex => vertex.Position.X))
            )
        );
    }

    [Fact]
    public async Task AFileOfMoreMaterialsThanARendererHasSlotsFails()
    {
        StringBuilder text = new("v 0 0 0\nv 1 0 0\nv 0 1 0\n");
        text.AppendJoin(
            string.Empty,
            Enumerable.Range(0, MaterialSlots.Capacity + 1).Select(static index => $"usemtl m{index}\nf 1 2 3\n")
        );

        Result<Model> model = await ImportAsync(text.ToString()).ConfigureAwait(true);

        Assert.Contains($"more than {MaterialSlots.Capacity} materials", model.Error, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AFileWithNoTriangleFails()
    {
        Result<Model> model = await ImportAsync("v 0 0 0\nv 1 0 0\nl 1 2\n").ConfigureAwait(true);

        Assert.Contains("no triangles", model.Error, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AFileThatTheLibraryCannotReadFailsWithItsReason()
    {
        Result<Model> model = await ImportAsync("{ \"asset\": ", path: "Table.gltf").ConfigureAwait(true);

        Assert.Contains("No suitable reader", model.Error, StringComparison.Ordinal);
    }

    [Fact]
    public async Task FilesThatFailAtTheSameTimeEachGetTheirOwnReason()
    {
        // The library keeps the reason of its last failure in one place for the whole process.
        (string Text, string Path, string Reason)[] files =
        [
            ("{ \"asset\": ", "Table.gltf", "No suitable reader"),
            ("Kaydara FBX Binary  \0", "Table.fbx", "file is too short"),
        ];
        int[] order = [.. Enumerable.Range(0, 256).Select(index => index % files.Length)];

        Result<Model>[] models = await Task.WhenAll(
                order.Select(index => Task.Run(() => ImportAsync(files[index].Text, path: files[index].Path)))
            )
            .ConfigureAwait(true);

        Assert.Equal(
            order.Select(index => files[index].Reason),
            models.Select(model =>
                files
                    .Select(file => file.Reason)
                    .FirstOrDefault(reason => model.Error?.Contains(reason, StringComparison.Ordinal) == true)
                ?? model.Error
            )
        );
    }

    [Fact]
    public async Task AnEmptyFileFailsWithItsOwnReasonAfterAnotherFileFailed()
    {
        await ImportAsync("{ \"asset\": ", path: "Table.gltf").ConfigureAwait(true);

        Result<Model> model = await ImportAsync("").ConfigureAwait(true);

        Assert.Equal("the file is empty.", model.Error);
    }

    private static Task<Result<Model>> ImportAsync(
        string text,
        ModelImport? import = null,
        string path = "Table.obj"
    ) =>
        new Importer().ImportAsync(
            new AssetFile(1, path, Encoding.UTF8.GetBytes(text), import ?? new ModelImport()),
            null,
            CancellationToken.None
        );

    private static Mesh GetMesh(Result<Model> model) => Assert.Single(model.Value?.Meshes ?? []);
}
