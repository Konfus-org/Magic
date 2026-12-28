using System.Text.Json;
using System.Text.Json.Serialization;
using Magic.Files;

namespace Magic.Ecs.Components;

/// <summary>
/// Refuses a type that only a run can read and write, so that code with no run cannot lose a value.
/// </summary>
/// <remarks>
/// It is a type whose value is only the number of what the run holds, or <see cref="IComponent"/>, whose types the
/// gems of the run declare. The type names this converter. The <see cref="JsonDialect"/> of a run has the converter
/// that reads and writes it.
/// </remarks>
internal sealed class RunOnlyJsonConverter<T> : JsonConverter<T>
{
    public override T Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
        throw CreateRefusal();

    public override void Write(Utf8JsonWriter writer, T value, JsonSerializerOptions options) => throw CreateRefusal();

    private static NotSupportedException CreateRefusal() =>
        new($"A {typeof(T).Name} is read and written only with the {nameof(JsonDialect)} that the run provides.");
}
