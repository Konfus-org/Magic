using System.Text.Json;
using System.Text.Json.Serialization;
using Magic.Resources.Components;

namespace Magic.Ecs.Components;

/// <summary>
/// Reads and writes the material set of a renderer as JSON, as the array of <see cref="MaterialSlotsJsonConverter"/>.
/// </summary>
/// <remarks>
/// The run keeps each set that it reads.
/// </remarks>
internal sealed class MaterialSetJsonConverter(MaterialSets sets) : JsonConverter<MaterialSet>
{
    public override MaterialSet Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        MaterialSlots slots = JsonSerializer.Deserialize<MaterialSlots>(ref reader, options);

        return sets.AddFromFile(slots);
    }

    public override void Write(Utf8JsonWriter writer, MaterialSet value, JsonSerializerOptions options)
    {
        MaterialSlots slots = default;
        sets.Get(value).AsSpan().CopyTo(slots);
        JsonSerializer.Serialize(writer, slots, options);
    }
}
