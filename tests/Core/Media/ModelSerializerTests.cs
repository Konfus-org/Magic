using System.Buffers;
using System.Numerics;
using Magic.Media;
using Magic.Utils;
using Xunit;

namespace Magic.Tests.Media;

/// <summary>
/// The bytes of a model in the cache.
/// </summary>
public sealed class ModelSerializerTests
{
    [Fact]
    public void AModelIsReadWithTheOriginThatItWasWrittenWith()
    {
        byte[] bytes = Write(CreateModel());

        Result<Model> read = ModelSerializer.Read(bytes);

        Assert.Equal(new Vector3(1, 2, 3), read.Value?.Origin);
    }

    [Theory]
    [InlineData(0, 4, 5f)]
    [InlineData(1, 6, 7f)]
    public void EachMeshIsReadWithItsSlotAndItsVertices(int mesh, int slot, float height)
    {
        byte[] bytes = Write(CreateModel());

        Result<Model> read = ModelSerializer.Read(bytes);

        Mesh? held = read.Value?.Meshes[mesh];
        Assert.Equal((slot, height), (held?.MaterialSlot, held?.Vertices.Span[0].Position.Y));
    }

    [Fact]
    public void AMeshIsReadWithItsIndices()
    {
        byte[] bytes = Write(CreateModel());

        Result<Model> read = ModelSerializer.Read(bytes);

        Assert.Equal([0, 0, 0], read.Value?.Meshes[1].Indices.ToArray());
    }

    [Theory]
    [InlineData(1)]
    [InlineData(80)]
    [InlineData(160)]
    public void BytesThatAreCutShortFail(int missing)
    {
        byte[] bytes = Write(CreateModel());

        Result<Model> read = ModelSerializer.Read(bytes.AsSpan(0, bytes.Length - missing));

        Assert.False(read.Ok);
    }

    // Two meshes of one vertex each, which differ in each value.
    private static Model CreateModel() =>
        new() { Origin = new Vector3(1, 2, 3), Meshes = [CreateMesh(4, 5), CreateMesh(6, 7)] };

    private static Mesh CreateMesh(int slot, float height) =>
        new()
        {
            MaterialSlot = slot,
            Vertices = new[] { new Vertex { Position = new Vector3(0, height, 0) } },
            Indices = new uint[] { 0, 0, 0 },
        };

    private static byte[] Write(Model model)
    {
        ArrayBufferWriter<byte> bytes = new();
        ModelSerializer.Write(model, bytes);

        return bytes.WrittenSpan.ToArray();
    }
}
