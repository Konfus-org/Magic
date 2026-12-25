using System.Buffers;
using System.Collections.Immutable;
using System.Numerics;
using System.Runtime.InteropServices;
using Magic.Utils;

namespace Magic.Media;

/// <summary>
/// Writes a <see cref="Model"/> as bytes and reads it back, for a cache entry (<see cref="IAssetCacheFormat{T}"/>) of a
/// model that a gem makes.
/// </summary>
public static class ModelSerializer
{
    /// <summary>
    /// The model that <see cref="Write"/> wrote to <paramref name="bytes"/>, or why they hold none.
    /// </summary>
    public static Result<Model> Read(ReadOnlySpan<byte> bytes)
    {
        int headerSize = Marshal.SizeOf<MeshHeader>();
        if (!MemoryMarshal.TryRead(bytes, out Vector3 origin))
            return Result.Failure("the entry is cut short.");

        bytes = bytes[Marshal.SizeOf<Vector3>()..];
        if (!MemoryMarshal.TryRead(bytes, out int count) || count < 0 || count > bytes.Length / headerSize)
            return Result.Failure("the entry is cut short.");

        bytes = bytes[sizeof(int)..];
        ImmutableArray<Mesh>.Builder meshes = ImmutableArray.CreateBuilder<Mesh>(count);
        for (int i = 0; i < count; i++)
        {
            if (!MemoryMarshal.TryRead(bytes, out MeshHeader header))
                return Result.Failure("the entry is cut short.");

            bytes = bytes[headerSize..];
            long vertexBytes = (long)header.VertexCount * Vertex.Size;
            long indexBytes = (long)header.IndexCount * sizeof(uint);
            if (header.VertexCount < 0 || header.IndexCount < 0 || vertexBytes + indexBytes > bytes.Length)
                return Result.Failure("the entry is cut short.");

            Vertex[] vertices = MemoryMarshal.Cast<byte, Vertex>(bytes[..(int)vertexBytes]).ToArray();
            bytes = bytes[(int)vertexBytes..];
            uint[] indices = MemoryMarshal.Cast<byte, uint>(bytes[..(int)indexBytes]).ToArray();
            bytes = bytes[(int)indexBytes..];
            meshes.Add(
                new Mesh
                {
                    Vertices = vertices,
                    Indices = indices,
                    MaterialSlot = header.MaterialSlot,
                }
            );
        }

        return Result.Success(new Model { Meshes = meshes.MoveToImmutable(), Origin = origin });
    }

    /// <summary>
    /// Writes the origin and the meshes of <paramref name="model"/> to <paramref name="bytes"/>, as <see cref="Read"/>
    /// reads them.
    /// </summary>
    public static void Write(Model model, IBufferWriter<byte> bytes)
    {
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(bytes);

        bytes.Write(MemoryMarshal.AsBytes([model.Origin]));
        bytes.Write(MemoryMarshal.AsBytes([model.Meshes.Length]));
        foreach (Mesh mesh in model.Meshes)
        {
            bytes.Write(
                MemoryMarshal.AsBytes([new MeshHeader(mesh.MaterialSlot, mesh.Vertices.Length, mesh.Indices.Length)])
            );
            bytes.Write(MemoryMarshal.AsBytes(mesh.Vertices.Span));
            bytes.Write(MemoryMarshal.AsBytes(mesh.Indices.Span));
        }
    }

    private readonly record struct MeshHeader(int MaterialSlot, int VertexCount, int IndexCount);
}
