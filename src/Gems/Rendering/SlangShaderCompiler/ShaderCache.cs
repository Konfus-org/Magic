using System.Buffers;
using System.Buffers.Binary;
using System.Collections.Immutable;
using System.IO.Hashing;
using System.Runtime.InteropServices;
using System.Text;
using Magic.Graphics.Shaders;
using Magic.Media;
using Magic.Utils;

namespace Magic.SlangShaderCompiler;

/// <summary>
/// What the gem keeps in <see cref="AssetCache"/>: the key and the version of each compiled shader and each reflection,
/// and their bytes.
/// </summary>
/// <remarks>
/// A key names what was asked. A version is a hash of the compiler's tag and of the text of each module that the answer
/// was made from, so an entry is dirty after an edit of one of its modules and after a build with a new compiler.
/// </remarks>
internal sealed class ShaderCache : IAssetCacheFormat<CompiledShader>, IAssetCacheFormat<Reflection>
{
    /// <summary>
    /// Raised when the bytes written change shape, and when the compiler's options change.
    /// </summary>
    public int Version => 4;

    /// <summary>
    /// Gets the key of one compile from the entry, its stage, its type arguments and the optimization level.
    /// </summary>
    public static ulong GetKey(
        string entryPath,
        in ShaderEntry entry,
        List<(string Path, string Type)> typeArguments,
        ShaderOptimization optimization
    )
    {
        XxHash64 hash = new();
        Append(hash, entryPath);
        Append(hash, entry.Name);
        Append(hash, (int)entry.Stage);
        Append(hash, (int)optimization);
        foreach ((string path, string type) in typeArguments)
        {
            Append(hash, path);
            Append(hash, type);
        }

        return hash.GetCurrentHashAsUInt64();
    }

    /// <summary>
    /// Gets the key of one reflection from the path of the module, the struct and the <paramref name="constant"/>
    /// asked of it, which is empty for the fields.
    /// </summary>
    public static ulong GetReflectionKey(string path, string type, string constant)
    {
        XxHash64 hash = new();
        Append(hash, path);
        hash.Append("\n"u8);
        Append(hash, type);
        hash.Append("\n"u8);
        Append(hash, constant);

        return hash.GetCurrentHashAsUInt64();
    }

    /// <summary>
    /// Gets the version of what a compile or a reflection is made from: the tag of the compiler, then the name and the
    /// text of each module, in order.
    /// </summary>
    public static ulong GetVersion(ImmutableArray<SlangModule> modules)
    {
        XxHash64 hash = new();
        // The tag of the compiler that the gem was built with: a new compiler makes each cached shader dirty.
        Append(hash, BuildInfo.SlangTag);
        foreach (SlangModule module in modules)
        {
            Append(hash, module.Name);
            Append(hash, module.Source);
        }

        return hash.GetCurrentHashAsUInt64();
    }

    public void Write(CompiledShader value, IBufferWriter<byte> bytes)
    {
        // The threads per group, the length of the entry's name, the name, then the SPIR-V.
        int nameBytes = Encoding.UTF8.GetByteCount(value.EntryPoint);
        Span<byte> header = bytes.GetSpan(16 + nameBytes);
        BinaryPrimitives.WriteUInt32LittleEndian(header, value.GroupSize.X);
        BinaryPrimitives.WriteUInt32LittleEndian(header[4..], value.GroupSize.Y);
        BinaryPrimitives.WriteUInt32LittleEndian(header[8..], value.GroupSize.Z);
        BinaryPrimitives.WriteInt32LittleEndian(header[12..], nameBytes);
        Encoding.UTF8.GetBytes(value.EntryPoint, header[16..]);
        bytes.Advance(16 + nameBytes);
        bytes.Write(value.Spirv.Span);
    }

    public Result<CompiledShader> Read(ReadOnlySpan<byte> bytes)
    {
        // Bytes cut short throw from a slice, which the caches take as a dirty entry.
        int nameBytes = BinaryPrimitives.ReadInt32LittleEndian(bytes[12..]);

        return Result.Success(
            new CompiledShader
            {
                GroupSize = (
                    BinaryPrimitives.ReadUInt32LittleEndian(bytes),
                    BinaryPrimitives.ReadUInt32LittleEndian(bytes[4..]),
                    BinaryPrimitives.ReadUInt32LittleEndian(bytes[8..])
                ),
                EntryPoint = Encoding.UTF8.GetString(bytes.Slice(16, nameBytes)),
                Spirv = bytes[(16 + nameBytes)..].ToArray(),
            }
        );
    }

    // Adds the UTF-8 bytes of text to hash.
    // The bytes go through a buffer of the stack or of the pool, because the text of a module is long and each
    // compile hashes every module.
    private static void Append(XxHash64 hash, string text)
    {
        int maxBytes = Encoding.UTF8.GetMaxByteCount(text.Length);
        byte[]? rented = maxBytes > 512 ? ArrayPool<byte>.Shared.Rent(maxBytes) : null;
        Span<byte> utf8 = rented is null ? stackalloc byte[512] : rented.AsSpan();
        hash.Append(utf8[..Encoding.UTF8.GetBytes(text, utf8)]);
        if (rented is not null)
            ArrayPool<byte>.Shared.Return(rented);
    }

    // Adds the four bytes of value to hash, as the machine holds them.
    private static void Append(XxHash64 hash, int value) =>
        hash.Append(MemoryMarshal.AsBytes(new ReadOnlySpan<int>(in value)));

    // Writes text as its length in bytes, then its UTF-8 bytes.
    private static void WriteText(IBufferWriter<byte> bytes, string text)
    {
        int textBytes = Encoding.UTF8.GetByteCount(text);
        Span<byte> into = bytes.GetSpan(4 + textBytes);
        BinaryPrimitives.WriteInt32LittleEndian(into, textBytes);
        Encoding.UTF8.GetBytes(text, into[4..]);
        bytes.Advance(4 + textBytes);
    }

    // Reads what WriteText wrote at the start of bytes, and moves past it.
    private static string ReadText(ref ReadOnlySpan<byte> bytes)
    {
        int length = BinaryPrimitives.ReadInt32LittleEndian(bytes);
        string text = Encoding.UTF8.GetString(bytes.Slice(4, length));
        bytes = bytes[(4 + length)..];

        return text;
    }

    void IAssetCacheFormat<Reflection>.Write(Reflection value, IBufferWriter<byte> bytes)
    {
        // Whether the constant is declared and its value, the number of fields, then each field.
        Span<byte> header = bytes.GetSpan(13);
        header[0] = value.Constant is null ? (byte)0 : (byte)1;
        BinaryPrimitives.WriteInt64LittleEndian(header[1..], value.Constant ?? 0);
        BinaryPrimitives.WriteInt32LittleEndian(header[9..], value.Fields.Length);
        bytes.Advance(13);
        foreach (ShaderField field in value.Fields)
        {
            Span<byte> sizes = bytes.GetSpan(8);
            BinaryPrimitives.WriteUInt32LittleEndian(sizes, field.Offset);
            BinaryPrimitives.WriteUInt32LittleEndian(sizes[4..], field.Bytes);
            bytes.Advance(8);
            WriteText(bytes, field.Name);
            WriteText(bytes, field.Struct);
        }
    }

    Result<Reflection> IAssetCacheFormat<Reflection>.Read(ReadOnlySpan<byte> bytes)
    {
        // Bytes cut short throw from a slice, which the caches take as a dirty entry.
        long? constant = bytes[0] == 0 ? null : BinaryPrimitives.ReadInt64LittleEndian(bytes[1..]);
        int count = BinaryPrimitives.ReadInt32LittleEndian(bytes[9..]);
        bytes = bytes[13..];
        ImmutableArray<ShaderField>.Builder fields = ImmutableArray.CreateBuilder<ShaderField>(count);
        for (int i = 0; i < count; i++)
        {
            uint offset = BinaryPrimitives.ReadUInt32LittleEndian(bytes);
            uint size = BinaryPrimitives.ReadUInt32LittleEndian(bytes[4..]);
            bytes = bytes[8..];
            string name = ReadText(ref bytes);
            fields.Add(new ShaderField(name, offset, size, ReadText(ref bytes)));
        }

        return Result.Success(new Reflection(fields.MoveToImmutable(), constant));
    }
}
