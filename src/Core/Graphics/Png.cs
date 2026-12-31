using System.Buffers.Binary;
using System.IO;
using System.IO.Compression;
using System.IO.Hashing;

namespace Magic.Graphics;

/// <summary>
/// Writes a picture as a PNG file.
/// </summary>
internal static class Png
{
    private static ReadOnlySpan<byte> Signature => [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];

    /// <summary>
    /// The PNG file of the picture of <paramref name="width"/> by <paramref name="height"/> whose texels are
    /// <paramref name="rgba"/>: four bytes each, from the top row down.
    /// </summary>
    public static byte[] Encode(ReadOnlySpan<byte> rgba, int width, int height)
    {
        using MemoryStream file = new();
        file.Write(Signature);

        // The size, then 8 bits for each of red, green, blue and alpha, with no interlace.
        Span<byte> header = stackalloc byte[13];
        BinaryPrimitives.WriteInt32BigEndian(header, width);
        BinaryPrimitives.WriteInt32BigEndian(header[4..], height);
        header[8] = 8;
        header[9] = 6;
        WriteChunk(file, "IHDR"u8, header);

        // Each row starts with the byte of its filter: 0, no filter.
        using MemoryStream packed = new();
        using (ZLibStream rows = new(packed, CompressionLevel.Optimal, leaveOpen: true))
        {
            for (int y = 0; y < height; y++)
            {
                rows.WriteByte(0);
                rows.Write(rgba.Slice(y * width * 4, width * 4));
            }
        }

        WriteChunk(file, "IDAT"u8, packed.GetBuffer().AsSpan(0, (int)packed.Length));
        WriteChunk(file, "IEND"u8, []);

        return file.ToArray();
    }

    // A chunk is the length of its data, its type, its data, and the CRC of the type and the data.
    private static void WriteChunk(MemoryStream file, ReadOnlySpan<byte> type, ReadOnlySpan<byte> data)
    {
        Span<byte> number = stackalloc byte[4];
        BinaryPrimitives.WriteInt32BigEndian(number, data.Length);
        file.Write(number);
        file.Write(type);
        file.Write(data);

        Crc32 crc = new();
        crc.Append(type);
        crc.Append(data);
        BinaryPrimitives.WriteUInt32BigEndian(number, crc.GetCurrentHashAsUInt32());
        file.Write(number);
    }
}
