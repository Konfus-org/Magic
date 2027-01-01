using System.Buffers;
using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Text;
using System.Text.Json;
using Magic.Resources.Components;

namespace Magic.Ecs.Components;

/// <summary>
/// The sets of values that the <see cref="ScriptValues"/> of one run name, each as JSON by name, such as
/// <c>{ "depth": 0.5 }</c>.
/// </summary>
/// <remarks>
/// <para>
/// No one changes a set. Any thread adds and reads, as the importers run on workers. Only the game thread frees.
/// </para>
/// <para>
/// A file's set lives until the run ends, as the file can be read into a new container at any time, and the sets of
/// equal JSON are one set, so reading the same file again adds none. A set that a save kept lives only while a slot
/// holds it: a save makes one set for each copy that runs, and frees the sets that no slot holds any more.
/// </para>
/// <para>
/// A value is JSON, so a set fits a script in any language, and the gem of the script's language gives it to the
/// script in the way of that language.
/// </para>
/// </remarks>
public sealed class ScriptValueSets
{
    // The sets by their number. 0, no values, is none of them.
    private readonly ConcurrentDictionary<int, ImmutableArray<KeyValuePair<string, JsonElement>>> _byId = [];

    // The number of each set that a file gave, by its JSON, so that one set serves each file of equal values.
    private readonly ConcurrentDictionary<string, int> _ofFiles = [];

    // The numbers of the sets that a save kept, as the keys: the sets that FreeUnheld frees.
    private readonly ConcurrentDictionary<int, byte> _ofSaves = [];

    private int _lastId;

    internal ScriptValueSets() { }

    /// <summary>
    /// Returns the set of <paramref name="values"/> that a file gives, which the run then holds.
    /// </summary>
    public ScriptValues AddFromFile(ReadOnlySpan<KeyValuePair<string, JsonElement>> values)
    {
        if (values.IsEmpty)
            return ScriptValues.None;

        string json = GetJson(values);
        if (_ofFiles.TryGetValue(json, out int shared))
            return new ScriptValues(shared);

        // Another thread can read the same values at the same time; the set that loses the race is held by nothing.
        int made = Store(values);
        shared = _ofFiles.GetOrAdd(json, made);
        if (shared != made)
            _byId.TryRemove(made, out _);

        return new ScriptValues(shared);
    }

    /// <summary>
    /// Returns a set of its own for <paramref name="state"/>, the state that a save keeps of one copy of a script.
    /// </summary>
    /// <remarks>
    /// Put it in a slot with <see cref="ScriptContainer.Keep"/>. A later save frees it once no slot holds it.
    /// </remarks>
    public ScriptValues Add(ReadOnlySpan<KeyValuePair<string, JsonElement>> state)
    {
        if (state.IsEmpty)
            return ScriptValues.None;

        int id = Store(state);
        _ofSaves[id] = 0;

        return new ScriptValues(id);
    }

    /// <summary>
    /// Each value of <paramref name="values"/> by its name in the file, in the order of the file; empty when there are
    /// none.
    /// </summary>
    public ImmutableArray<KeyValuePair<string, JsonElement>> Get(ScriptValues values) =>
        _byId.TryGetValue(values.Id, out ImmutableArray<KeyValuePair<string, JsonElement>> all) ? all : [];

    /// <summary>
    /// Frees each set that a save made and that <paramref name="held"/> does not hold, so the state of a copy that went
    /// goes with it.
    /// </summary>
    /// <remarks>
    /// Call it on the game thread, with the sets of every slot of the world.
    /// </remarks>
    internal void FreeUnheld(IReadOnlySet<ScriptValues> held)
    {
        foreach (int id in _ofSaves.Keys)
        {
            if (held.Contains(new ScriptValues(id)))
                continue;

            _ofSaves.TryRemove(id, out _);
            _byId.TryRemove(id, out _);
        }
    }

    // The JSON object of the values, which tells one set of values from each other set.
    private static string GetJson(ReadOnlySpan<KeyValuePair<string, JsonElement>> values)
    {
        ArrayBufferWriter<byte> json = new();
        using Utf8JsonWriter writer = new(json);
        writer.WriteStartObject();
        foreach ((string name, JsonElement value) in values)
        {
            writer.WritePropertyName(name);
            value.WriteTo(writer);
        }

        writer.WriteEndObject();
        writer.Flush();

        return Encoding.UTF8.GetString(json.WrittenSpan);
    }

    private int Store(ReadOnlySpan<KeyValuePair<string, JsonElement>> values)
    {
        ImmutableArray<KeyValuePair<string, JsonElement>>.Builder set = ImmutableArray.CreateBuilder<
            KeyValuePair<string, JsonElement>
        >(values.Length);
        foreach ((string name, JsonElement value) in values)
        {
            // A clone outlives the document that read it, which the caller frees.
            set.Add(KeyValuePair.Create(name, value.Clone()));
        }

        int id = Interlocked.Increment(ref _lastId);
        _byId[id] = set.MoveToImmutable();

        return id;
    }
}
