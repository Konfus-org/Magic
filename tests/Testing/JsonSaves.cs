using System.Text.Json;
using Magic.Files;
using Magic.Utils;
using Magic.Worlds;

namespace Magic.Testing;

/// <summary>
/// Writes a save as JSON, so that the next run of a test reads only what the save holds.
/// </summary>
public sealed class JsonSaves(JsonDialect json) : ISaveSerializer
{
    public Result<byte[]> Write(SaveData data) =>
        Result.Success(JsonSerializer.SerializeToUtf8Bytes(data, json.Options));

    public Result<SaveData> Read(ReadOnlySpan<byte> bytes) => json.Read<SaveData>(bytes);
}
