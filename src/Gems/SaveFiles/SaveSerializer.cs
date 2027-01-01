using System.Buffers.Binary;
using System.Text.Json;
using Magic.Debugging;
using Magic.Ecs;
using Magic.Files;
using Magic.Utils;
using Magic.Worlds;

namespace Magic.SaveFiles;

/// <summary>
/// The save serializer: a header, then the changes of the world as JSON.
/// </summary>
/// <remarks>
/// The header is the four bytes <c>MSAV</c> and the version as a little-endian 32-bit number. The JSON names the types
/// of its components, and holds only the components that differ from what the files of the domains and of the spawned
/// prefabs make. A file whose header does not say the version that this class reads is refused with the reason. A
/// component that does not fit its type is left out, and the rest is read.
/// </remarks>
internal sealed class SaveSerializer(JsonFormat json, ComponentTypes types, Log log) : ISaveSerializer
{
    // The version that this class writes and reads. Change it when the JSON changes in a way that an older file does
    // not fit.
    private const int Version = 2;

    private static readonly byte[] _magic = "MSAV"u8.ToArray();

    private static readonly int _headerSize = _magic.Length + sizeof(int);

    /// <inheritdoc/>
    public Result<byte[]> Write(SaveData data)
    {
        try
        {
            byte[] body = JsonSerializer.SerializeToUtf8Bytes(data, json.Options);
            byte[] bytes = new byte[_headerSize + body.Length];
            _magic.CopyTo(bytes, 0);
            BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(_magic.Length), Version);
            body.CopyTo(bytes, _headerSize);

            return Result.Success(bytes);
        }
        catch (Exception ex)
            when (ex is ArgumentException or InvalidOperationException or NotSupportedException or JsonException)
        {
            return Result.Failure(ex.Message);
        }
    }

    /// <inheritdoc/>
    public Result<SaveData> Read(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length < _headerSize || !bytes[.._magic.Length].SequenceEqual(_magic))
            return Result.Failure("it is not a Magic save file: its header is wrong.");

        int version = BinaryPrimitives.ReadInt32LittleEndian(bytes[_magic.Length..]);
        if (version != Version)
        {
            return Result.Failure(
                $"it is a save of format version {version}, and this Magic reads only version {Version}."
            );
        }

        // The options are new for each read, as their converter keeps which types this save has an error for.
        JsonSerializerOptions options = new(json.Options);

        // First, so that it reads the components in place of the converter of the format, which fails on a misfit.
        options.Converters.Insert(0, new SavedComponentsJsonConverter(json, types, log));
        try
        {
            return JsonSerializer.Deserialize(bytes[_headerSize..], options.GetTypeInfo<SaveData>()) is { } data
                ? Result.Success(data)
                : Result.Failure("it is null.");
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or JsonException)
        {
            return Result.Failure(ex.Message);
        }
    }
}
