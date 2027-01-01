using System.Collections.Immutable;
using System.Text.Json;
using System.Text.Json.Serialization;
using Magic.Utils;

namespace Magic.Ecs;

/// <summary>
/// Reads and writes a list of component types as JSON: the id of each, such as <c>[ 7018, 7002 ]</c>.
/// </summary>
/// <remarks>
/// The id is the id of the <see cref="Media.Component"/> asset of the type, so the JSON outlives a new name of the
/// struct. An id that no gem declares is left out of the read, as its type is gone. A type with no id fails the write.
/// </remarks>
internal sealed class ComponentTypeListJsonConverter(ComponentTypes types) : JsonConverter<ImmutableArray<Type>>
{
    public override ImmutableArray<Type> Read(
        ref Utf8JsonReader reader,
        Type typeToConvert,
        JsonSerializerOptions options
    )
    {
        if (reader.TokenType != JsonTokenType.StartArray)
            throw new JsonException("The component types are a list of their ids.");

        ImmutableArray<Type>.Builder read = ImmutableArray.CreateBuilder<Type>();
        while (reader.Read() && reader.TokenType != JsonTokenType.EndArray)
        {
            if (types.Find(reader.GetUInt64()) is { Ok: true, Value: { } declared })
                read.Add(declared.Type);
        }

        return read.ToImmutable();
    }

    public override void Write(Utf8JsonWriter writer, ImmutableArray<Type> value, JsonSerializerOptions options)
    {
        writer.WriteStartArray();
        foreach (Type type in value)
        {
            Result<ulong> id = types.FindId(type);
            if (!id.Ok)
                throw new JsonException(id.Error);

            writer.WriteNumberValue(id.Value);
        }

        writer.WriteEndArray();
    }
}
