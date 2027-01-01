using System.Collections;
using System.Collections.Immutable;
using System.Globalization;
using System.Linq;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization.Metadata;
using Magic.Ecs;
using Magic.Ecs.Components;
using Magic.Files;
using Magic.Media;
using Magic.Resources.Components;
using Magic.Utils;

namespace Magic.CLI.BuiltIn;

/// <summary>
/// Reads and writes a value of an entity, named by a CLI path such as <c>player.transform.rotation.y</c>, and the
/// members under any value that such a path names.
/// </summary>
/// <remarks>
/// A path is <c>entity.component.member</c>, to any depth, and <c>entity.component</c> is the whole component. The
/// entity is an id, or the name of a tag, which names each entity with that tag. A component or member is its name in
/// any case, or the initials of its capitals (<c>fov</c> for <c>FieldOfView</c>). The query command of the CLI
/// reads one, and its set command writes one.
/// </remarks>
internal static class EntityPaths
{
    /// <summary>
    /// The value at <paramref name="path"/> on each entity it names, each as the entity's id and the value in JSON, or
    /// why there is none.
    /// </summary>
    public static Result<JsonArray> Read(IEcs ecs, JsonFormat json, string path)
    {
        Result<ImmutableArray<(Entity Entity, IComponent Component)>> found = FindComponents(ecs, path);
        if (!found.Ok)
            return Result.Failure(found.Error);

        JsonArray values = [];
        string[] members = path.Split('.')[2..];
        foreach ((Entity entity, IComponent component) in found.Value)
        {
            Result<JsonNode?> value = ReadNode(json, component, component.GetType(), members);
            if (!value.Ok)
                return Result.Failure(value.Error);

            values.Add(new JsonObject { ["entity"] = entity.Id, ["value"] = value.Value });
        }

        return Result.Success(values);
    }

    /// <summary>
    /// Writes <paramref name="values"/> at <paramref name="path"/> on each entity that it names and that has the
    /// component.
    /// </summary>
    /// <remarks>
    /// A path that names a component and no member of it writes the whole component, as the JSON that
    /// <see cref="Read"/> prints. It returns how many it wrote, or why it wrote none.
    /// </remarks>
    public static Result<int> Write(IEcs ecs, JsonFormat json, string path, ReadOnlySpan<string> values)
    {
        Result<ImmutableArray<(Entity Entity, IComponent Component)>> found = FindComponents(ecs, path);
        if (!found.Ok)
            return Result.Failure(found.Error);

        string[] members = path.Split('.')[2..];
        foreach ((Entity entity, IComponent held) in found.Value)
        {
            IComponent component = held;

            // A path that names no member names the whole component: the values give it as the JSON that query prints.
            if (members.Length == 0)
            {
                Result<object> whole = ValueText.Parse(json, held.GetType(), values);
                if (!whole.Ok)
                    return Result.Failure($"{whole.Error} Put the component's JSON in single quotes.");

                component = (IComponent)whole.Value;
            }
            else
            {
                Result written = WriteMembers(json, held, held.GetType(), members, values);
                if (!written.Ok)
                    return Result.Failure(written.Error);
            }

            ecs.Set(entity, [component]);
        }

        return Result.Success(found.Value.Length);
    }

    /// <summary>
    /// The value at <paramref name="members"/> under <paramref name="owner"/> as JSON, or why there is none.
    /// </summary>
    public static Result<JsonNode?> ReadNode(JsonFormat json, object owner, Type type, string[] members)
    {
        Result<(object Value, Type Type)> member = ReadMembers(json, owner, type, members);

        return member.Ok ? json.WriteNode(member.Value.Value, member.Value.Type) : Result.Failure(member.Error);
    }

    /// <summary>
    /// The value at <paramref name="members"/> under <paramref name="owner"/>, and its type; the owner itself for none.
    /// </summary>
    /// <remarks>
    /// <paramref name="type"/> is the type whose members the owner shows: its own, or an interface of it.
    /// </remarks>
    public static Result<(object Value, Type Type)> ReadMembers(
        JsonFormat json,
        object owner,
        Type type,
        ReadOnlySpan<string> members
    )
    {
        if (members.IsEmpty)
            return Result.Success((owner, type));

        if (FindEntries(json, type) is not null)
        {
            return FindEntry(owner, members[0]) is { } entry
                ? ReadMembers(json, entry, entry.GetType(), members[1..])
                : Result.Failure($"the {type.Name} has no entry {members[0]}.");
        }

        if (FindMember(json, type, members[0]) is not { } member)
            return Result.Failure($"{type.Name} has no {members[0]}.");

        if (member.Get?.Invoke(owner) is not { } value)
            return Result.Failure($"{type.Name}.{member.Name} is null.");

        return ReadMembers(json, value, value.GetType(), members[1..]);
    }

    /// <summary>
    /// Writes <paramref name="values"/> at <paramref name="members"/> under <paramref name="owner"/>, a box that it
    /// changes.
    /// </summary>
    /// <remarks>
    /// Each value type on the way is a copy, which it writes into the copy above it after the change.
    /// <paramref name="type"/> is the type whose members the owner shows: its own, or an interface of it.
    /// </remarks>
    public static Result WriteMembers(
        JsonFormat json,
        object owner,
        Type type,
        ReadOnlySpan<string> members,
        ReadOnlySpan<string> values
    )
    {
        if (FindEntries(json, type) is { } entries)
            return WriteEntry(json, owner, entries, members, values);

        if (FindMember(json, type, members[0]) is not { } member)
            return Result.Failure($"{type.Name} has no {members[0]}.");

        // A setter that is not public is the code's own, which the CLI must not reach.
        if (member.Set is not { } write)
            return Result.Failure($"{type.Name}.{member.Name} follows from other values; set those.");

        if (members.Length == 1)
        {
            Result<object> parsed = ValueText.Parse(json, member.PropertyType, values);
            if (!parsed.Ok)
                return Result.Failure(parsed.Error);

            write(owner, parsed.Value);

            return Result.Success();
        }

        if (member.Get?.Invoke(owner) is not { } child)
            return Result.Failure($"{type.Name}.{member.Name} is null.");

        Result written = WriteMembers(json, child, child.GetType(), members[1..], values);
        if (!written.Ok)
            return written;

        write(owner, child);

        return Result.Success();
    }

    /// <summary>
    /// The component that <paramref name="path"/> names on each entity that it names and that has the component, boxed
    /// copies to read or write; or why there is none.
    /// </summary>
    public static Result<ImmutableArray<(Entity Entity, IComponent Component)>> FindComponents(IEcs ecs, string path)
    {
        string[] parts = path.Split('.');
        if (parts.Length < 2 || parts[0].Length == 0)
            return Result.Failure($"{path} is not entity.component, then its members.");

        ImmutableArray<Entity> entities = FindEntities(ecs, parts[0]);
        if (entities.IsEmpty)
            return Result.Failure($"no entity is tagged or numbered {parts[0]}.");

        ImmutableArray<(Entity, IComponent)>.Builder found = ImmutableArray.CreateBuilder<(Entity, IComponent)>();
        foreach (Entity entity in entities)
        {
            IComponent[] components = ecs.GetComponents(entity);
            int index = FindName([.. components.Select(component => component.GetType().Name)], parts[1]);
            if (index >= 0)
                found.Add((entity, components[index]));
        }

        return found.Count == 0
            ? Result.Failure($"no entity {parts[0]} names has a {parts[1]}.")
            : Result.Success(found.ToImmutable());
    }

    // The member of the JSON type of type that name names and that can be read: a public field, or a property
    // with a public getter.
    private static JsonPropertyInfo? FindMember(JsonFormat json, Type type, string name)
    {
        if (json.FindJsonType(type) is not { Ok: true, Value.Kind: JsonTypeInfoKind.Object } jsonType)
            return null;

        JsonPropertyInfo[] members = [.. jsonType.Value.Properties.Where(static member => member.Get is not null)];
        int index = FindName([.. members.Select(member => member.Name)], name);

        return index < 0 ? null : members[index];
    }

    // The JSON type of type when it is a dictionary of values by text keys, whose entries a path names by their keys.
    private static JsonTypeInfo? FindEntries(JsonFormat json, Type type) =>
        json.FindJsonType(type) is { Ok: true, Value: { Kind: JsonTypeInfoKind.Dictionary } entries }
        && entries.KeyType == typeof(string)
            ? entries
            : null;

    // The entry of a dictionary that WriteEntry writes, or null when it has none with the key.
    private static object? FindEntry(object owner, string key) =>
        owner switch
        {
            MaterialParamDictionary held => held.TryGetValue(key, out MaterialParam? param) ? param : null,
            IDictionary dictionary => dictionary.Contains(key) ? dictionary[key] : null,
            _ => null,
        };

    // The key is as the asset's file writes it, letter for letter, and a key that the dictionary does not have is
    // added. An entry is written whole, because nothing changes a value such as a param of a material in its place.
    private static Result WriteEntry(
        JsonFormat json,
        object owner,
        JsonTypeInfo entries,
        ReadOnlySpan<string> members,
        ReadOnlySpan<string> values
    )
    {
        if (members.Length > 1)
        {
            return Result.Failure(
                $"{members[0]} of a {entries.Type.Name} is set whole, so leave {string.Join('.', members[1..].ToArray())} out of the path and give the whole value in JSON."
            );
        }

        if (entries.ElementType is not { } element)
            return Result.Failure($"a {entries.Type.Name} names no type of its entries.");

        Result<object> parsed = ValueText.Parse(json, element, values);
        if (!parsed.Ok)
            return Result.Failure($"{parsed.Error} Put the value's JSON in single quotes.");

        // The params of a material take only a MaterialParam, so they are no IDictionary, which takes any object.
        switch (owner)
        {
            case MaterialParamDictionary held:
                held[members[0]] = (MaterialParam)parsed.Value;

                return Result.Success();
            case IDictionary { IsReadOnly: false } dictionary:
                dictionary[members[0]] = parsed.Value;

                return Result.Success();
            default:
                return Result.Failure($"a {entries.Type.Name} cannot take an entry by a key.");
        }
    }

    // The entity numbered selector, or every entity tagged it.
    private static ImmutableArray<Entity> FindEntities(IEcs ecs, string selector)
    {
        if (int.TryParse(selector, NumberStyles.None, CultureInfo.InvariantCulture, out int id))
            return FindEntities(ecs, id);

        ImmutableArray<Entity>.Builder found = ImmutableArray.CreateBuilder<Entity>();
        Tag tag = Tag.Create(selector);
        foreach (EcsChunk<Tags> chunk in ecs.Query<Tags>())
        {
            for (int i = 0; i < chunk.Entities.Length; i++)
            {
                if (!chunk.First[i].Has(tag))
                    continue;

                found.Add(chunk.Entities[i]);
            }
        }

        return found.ToImmutable();
    }

    // The alive entity with id, or none: only one holds an id at a time.
    private static ImmutableArray<Entity> FindEntities(IEcs ecs, int id)
    {
        foreach (EcsChunk chunk in ecs.Query())
        {
            foreach (Entity entity in chunk.Entities)
            {
                if (entity.Id != id)
                    continue;

                return [entity];
            }
        }

        return [];
    }

    // Returns the index in names of the name that name names, or -1 for none.
    // It matches the name in any case first, then the initials: the first letter and each capital after it.
    private static int FindName(string[] names, string name)
    {
        int index = Array.FindIndex(names, named => string.Equals(named, name, StringComparison.OrdinalIgnoreCase));

        return index >= 0
            ? index
            : Array.FindIndex(
                names,
                named =>
                    string.Equals(
                        string.Concat(named.Where((letter, i) => i == 0 || char.IsUpper(letter))),
                        name,
                        StringComparison.OrdinalIgnoreCase
                    )
            );
    }
}
