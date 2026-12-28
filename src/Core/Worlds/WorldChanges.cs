using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using Magic.Ecs;
using Magic.Ecs.Components;
using Magic.Files;
using Magic.Media;
using Magic.Utils;

namespace Magic.Worlds;

/// <summary>
/// What differs in one entity that a prefab made: the components it has now, and the types that it lost.
/// </summary>
/// <param name="Set">The components that the entity gained or changed, by type name.</param>
/// <param name="Removed">The type names of the components that the entity lost.</param>
public sealed record EntityChange(IReadOnlyDictionary<string, IComponent> Set, ImmutableArray<string> Removed);

/// <summary>
/// How a world differs from the entities that the files of its domains and its spawned prefabs make, in memory: no JSON
/// is made to find it or to apply it.
/// </summary>
/// <remarks>
/// The entities that a domain placed and those that the game spawned from a prefab are the placed entities, by their
/// key. A spawned entity always differs, as only it says what it was spawned from and where. A component is the same
/// when its type says it is equal, so a type with an equality that is too strict only adds a value that did not change.
/// </remarks>
/// <param name="Changed">The placed entities that the base holds and that differ, by key.</param>
/// <param name="Added">The placed entities that the base lacks, by key, with all their components.</param>
/// <param name="Gone">The keys of the placed entities that the base holds and the world lacks.</param>
/// <param name="Made">The entities that no prefab made.</param>
/// <param name="IsPaused">Whether the world is paused.</param>
/// <param name="TimeScale">How fast the world runs.</param>
public sealed record WorldChanges(
    IReadOnlyDictionary<string, EntityChange> Changed,
    IReadOnlyDictionary<string, IReadOnlyDictionary<string, IComponent>> Added,
    ImmutableArray<string> Gone,
    ImmutableArray<IReadOnlyDictionary<string, IComponent>> Made,
    bool IsPaused,
    float TimeScale
)
{
    private static readonly IReadOnlyDictionary<string, IComponent> _noComponents =
        new Dictionary<string, IComponent>();

    /// <summary>
    /// How the placed entities <paramref name="now"/> differ from <paramref name="was"/>, by key, with nothing made, no
    /// pause and a time scale of 1.
    /// </summary>
    /// <remarks>
    /// Call it from any thread. It compares the entities in parallel.
    /// </remarks>
    internal static WorldChanges Compare(
        IReadOnlyDictionary<string, IReadOnlyDictionary<string, IComponent>> was,
        IReadOnlyDictionary<string, IReadOnlyDictionary<string, IComponent>> now
    )
    {
        KeyValuePair<string, IReadOnlyDictionary<string, IComponent>>[] entities = [.. now];
        EntityChange?[] changes = new EntityChange?[entities.Length];
        // The partitioner takes no empty range.
        if (entities.Length > 0)
        {
            Parallel.ForEach(
                Partitioner.Create(0, entities.Length),
                range =>
                {
                    for (int i = range.Item1; i < range.Item2; i++)
                    {
                        if (was.TryGetValue(entities[i].Key, out IReadOnlyDictionary<string, IComponent>? before))
                            changes[i] = Compare(before, entities[i].Value);
                    }
                }
            );
        }

        Dictionary<string, EntityChange> changed = [];
        Dictionary<string, IReadOnlyDictionary<string, IComponent>> added = [];
        for (int i = 0; i < entities.Length; i++)
        {
            if (changes[i] is { } change)
                changed.Add(entities[i].Key, change);
            else if (!was.ContainsKey(entities[i].Key))
                added.Add(entities[i].Key, entities[i].Value);
        }

        ImmutableArray<string>.Builder gone = ImmutableArray.CreateBuilder<string>();
        foreach (string key in was.Keys)
        {
            if (!now.ContainsKey(key))
                gone.Add(key);
        }

        return new WorldChanges(changed, added, gone.ToImmutable(), [], IsPaused: false, TimeScale: 1);
    }

    /// <summary>
    /// These changes to <paramref name="was"/>, for files that now make <paramref name="files"/>: each changed component
    /// takes from the files each field that still holds what it had in <paramref name="was"/>.
    /// </summary>
    /// <remarks>
    /// A component that the files no longer make goes, also when it changed. The scripts of an entity take the values of
    /// the files in the same way, value by value. The fields are the members of the JSON type of the component, so one
    /// that a converter of its own reads, such as the tags, keeps its change as a whole. It writes to the components of
    /// these changes.
    /// </remarks>
    internal WorldChanges TakeFrom(
        IReadOnlyDictionary<string, IReadOnlyDictionary<string, IComponent>> was,
        IReadOnlyDictionary<string, IReadOnlyDictionary<string, IComponent>> files,
        JsonDialect json,
        ScriptValueSets sets
    )
    {
        Dictionary<string, EntityChange> changed = [];
        foreach ((string key, EntityChange change) in Changed)
        {
            if (!files.TryGetValue(key, out IReadOnlyDictionary<string, IComponent>? file))
                continue;

            Dictionary<string, IComponent> set = [];
            foreach ((string type, IComponent component) in change.Set)
            {
                // The game gave the entity this component, so the files have no say in it.
                if (!was[key].TryGetValue(type, out IComponent? before))
                    set[type] = component;
                else if (file.TryGetValue(type, out IComponent? now))
                {
                    set[type] = component is ScriptContainer scripts
                        ? TakeScripts(in scripts, (ScriptContainer)before, (ScriptContainer)now, sets)
                        : TakeFields(component, before, now, json);
                }
            }

            changed[key] = change with { Set = set };
        }

        return this with
        {
            Changed = changed,
        };
    }

    /// <summary>
    /// The entities that the <paramref name="placed"/> entities make with these changes made on them: the placed first,
    /// then the added, then the made.
    /// </summary>
    /// <remarks>
    /// A change to an entity that <paramref name="placed"/> does not hold, because its files no longer make it, is
    /// skipped. Safe from any thread.
    /// </remarks>
    internal ImmutableArray<ImmutableArray<IComponent>> ApplyTo(
        IReadOnlyDictionary<string, IReadOnlyDictionary<string, IComponent>> placed
    )
    {
        HashSet<string> gone = [.. Gone];
        ImmutableArray<ImmutableArray<IComponent>>.Builder entities = ImmutableArray.CreateBuilder<
            ImmutableArray<IComponent>
        >();
        foreach ((string key, IReadOnlyDictionary<string, IComponent> components) in placed)
        {
            if (gone.Contains(key))
                continue;

            entities.Add(
                Changed.TryGetValue(key, out EntityChange? change) ? Apply(components, change) : [.. components.Values]
            );
        }

        foreach (IReadOnlyDictionary<string, IComponent> components in Added.Values)
        {
            entities.Add([.. components.Values]);
        }

        foreach (IReadOnlyDictionary<string, IComponent> components in Made)
        {
            entities.Add([.. components.Values]);
        }

        return entities.ToImmutable();
    }

    private static EntityChange? Compare(
        IReadOnlyDictionary<string, IComponent> was,
        IReadOnlyDictionary<string, IComponent> now
    )
    {
        Dictionary<string, IComponent>? set = null;
        foreach ((string type, IComponent component) in now)
        {
            if (!was.TryGetValue(type, out IComponent? before) || !before.Equals(component))
                (set ??= [])[type] = component;
        }

        ImmutableArray<string>.Builder? removed = null;
        foreach (string type in was.Keys)
        {
            if (!now.ContainsKey(type))
                (removed ??= ImmutableArray.CreateBuilder<string>()).Add(type);
        }

        return set is null && removed is null
            ? null
            : new EntityChange(set ?? _noComponents, removed?.ToImmutable() ?? []);
    }

    // Sets each field of component that still holds what it has in before to what it has in file. The component is a
    // copy that nothing else holds, in a box that the setters write into.
    private static IComponent TakeFields(IComponent component, IComponent before, IComponent file, JsonDialect json)
    {
        Result<JsonTypeInfo> type = json.FindJsonType(component.GetType());
        foreach (JsonPropertyInfo field in type.Ok ? type.Value.Properties : [])
        {
            if (field is { Get: { } get, Set: { } set } && Equals(get(component), get(before)))
                set(component, get(file));
        }

        return component;
    }

    // The scripts of held with what changed from before to file: the scripts that came and went, and the values. Each
    // script stays in its slot, as containers are equal only slot by slot, and an entity whose scripts are not equal is
    // made again.
    private static ScriptContainer TakeScripts(
        in ScriptContainer held,
        in ScriptContainer before,
        in ScriptContainer file,
        ScriptValueSets sets
    )
    {
        ScriptContainer taken = held;
        foreach (ref ScriptSlot slot in (Span<ScriptSlot>)taken)
        {
            // The game gave the entity this script, or the slot is free.
            if (!before.Has(slot.Script))
                continue;

            if (!file.Has(slot.Script))
            {
                slot = default;

                continue;
            }

            ScriptValues valuesBefore = GetValues(in before, slot.Script);
            ScriptValues valuesNow = GetValues(in file, slot.Script);
            if (valuesNow == valuesBefore)
                continue;

            List<KeyValuePair<string, JsonElement>> both = TakeValues(
                sets.Get(slot.Values),
                sets.Get(valuesBefore),
                sets.Get(valuesNow)
            );
            slot = slot with { Values = sets.Add(CollectionsMarshal.AsSpan(both)) };
        }

        // A script that the file had before and that the entity has no more was taken off by the game.
        foreach (ScriptSlot slot in file)
        {
            if (!before.Has(slot.Script))
                taken.Add(slot.Script, slot.Values);
        }

        return taken;
    }

    // The values that scripts holds for script, or none when it does not hold the script.
    private static ScriptValues GetValues(in ScriptContainer scripts, AssetHandle<Script> script)
    {
        foreach (ScriptSlot slot in scripts)
        {
            if (slot.Script == script)
                return slot.Values;
        }

        return ScriptValues.None;
    }

    // The values of held, with each value that differs between before and file as file has it, unless the script changed
    // it. One that file no longer has goes, so that the next copy starts with its default.
    private static List<KeyValuePair<string, JsonElement>> TakeValues(
        ImmutableArray<KeyValuePair<string, JsonElement>> held,
        ImmutableArray<KeyValuePair<string, JsonElement>> before,
        ImmutableArray<KeyValuePair<string, JsonElement>> file
    )
    {
        Dictionary<string, JsonElement> was = ToByName(before);
        Dictionary<string, JsonElement> coming = ToByName(file);
        List<KeyValuePair<string, JsonElement>> taken = [];
        foreach ((string name, JsonElement value) in held)
        {
            bool isComing = coming.Remove(name, out JsonElement next);
            bool isStated = was.TryGetValue(name, out JsonElement previous);
            bool isSameInFile = isStated == isComing && (!isStated || JsonElement.DeepEquals(previous, next));
            if (isSameInFile || (isStated && !Holds(value, previous)))
                taken.Add(KeyValuePair.Create(name, value));
            else if (isComing)
                taken.Add(KeyValuePair.Create(name, next));
        }

        taken.AddRange(coming);

        return taken;
    }

    // The values by name, whatever the case of its first letter, as a file can write either. The last of two with one
    // name counts, as it does when they are set on a script.
    private static Dictionary<string, JsonElement> ToByName(ImmutableArray<KeyValuePair<string, JsonElement>> values)
    {
        Dictionary<string, JsonElement> byName = [with(StringComparer.OrdinalIgnoreCase)];
        foreach ((string name, JsonElement value) in values)
        {
            byName[name] = value;
        }

        return byName;
    }

    // Whether value, which a script wrote, still holds what a file stated. A file can leave out the parts of a value
    // that have their defaults, and can write a fraction with more digits than the script holds.
    private static bool Holds(JsonElement value, JsonElement stated)
    {
        if (value.ValueKind == JsonValueKind.Object && stated.ValueKind == JsonValueKind.Object)
        {
            foreach (JsonProperty part in stated.EnumerateObject())
            {
                if (!value.TryGetProperty(part.Name, out JsonElement held) || !Holds(held, part.Value))
                    return false;
            }

            return true;
        }

        bool isFraction =
            value.ValueKind == JsonValueKind.Number
            && stated.ValueKind == JsonValueKind.Number
            && !stated.TryGetInt64(out _)
            && !stated.TryGetUInt64(out _);

        return JsonElement.DeepEquals(value, stated) || (isFraction && value.GetSingle().Equals(stated.GetSingle()));
    }

    private static ImmutableArray<IComponent> Apply(
        IReadOnlyDictionary<string, IComponent> components,
        EntityChange change
    )
    {
        ImmutableArray<IComponent>.Builder result = ImmutableArray.CreateBuilder<IComponent>(
            components.Count + change.Set.Count
        );
        foreach ((string type, IComponent component) in components)
        {
            if (!change.Removed.Contains(type) && !change.Set.ContainsKey(type))
                result.Add(component);
        }

        foreach (IComponent component in change.Set.Values)
        {
            result.Add(component);
        }

        return result.ToImmutable();
    }
}
