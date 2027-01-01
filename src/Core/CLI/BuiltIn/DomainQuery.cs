using System.Collections.Immutable;
using System.Linq;
using System.Numerics;
using System.Text.Json;
using System.Text.Json.Nodes;
using Magic.Debugging;
using Magic.Ecs;
using Magic.Ecs.Components;
using Magic.Files;
using Magic.Media;
using Magic.Projects;
using Magic.Resources.Components;
using Magic.Utils;
using Magic.Worlds;

namespace Magic.CLI.BuiltIn;

/// <summary>
/// <c>query domain</c>: prints the open domain as the engine resolves it, as one JSON object.
/// </summary>
/// <remarks>
/// A tool that draws the same scene reads this file, so that no tool reads a prefab, a material or a <c>.meta</c>
/// itself. The values are Magic's own: left-handed, +Y up, metres, and the units of each component. Every entity of
/// the live world is in it, with its world transform, its components as <c>query</c> prints them, and each handle as
/// its id, path, type and file. A field that holds the default of its type is left out, as a file leaves it out; the
/// components query prints the defaults. With <c>--placed</c>, each entity is as the domain's files placed it: the
/// components of its prefab part at its place in the world, and only the entities that the files placed. A gem that
/// changes an entity as it runs, as Landscape gives a terrain entity its section, then changes nothing that it prints.
/// </remarks>
internal static class DomainQuery
{
    public static Command CreateCommand(
        Project project,
        IFileSystem files,
        Folders folders,
        JsonFormat json,
        Assets assets,
        World world,
        TagNames tagNames,
        Log log
    )
    {
        Parameter<string[]> names = new(
            "--names",
            "Only the entities whose name starts with one of these, as --names Viewpoint Cabin",
            []
        );
        Parameter<string[]> tags = new(
            "--tags",
            "Only the entities that hold one of these tags, as --tags viewpoint spawn",
            []
        );
        Parameter<bool> placed = new(
            "--placed",
            "Each entity as the domain's files placed it, not as the live world holds it, and only those entities",
            false
        );
        Parameter<bool> digest = new(
            "--digest",
            "One short row for each entity that the domain's files place: its kind, a sphere around it and a digest of what draws it",
            false
        );

        return new Command(
            "query domain",
            "Prints the open domain as the engine resolves it, as JSON: the project, and every entity with its world transform, components and materials",
            async (arguments, cancel) =>
                Result.Success<JsonObject?>(
                    await DescribeAsync(
                            project,
                            files,
                            folders,
                            json,
                            assets,
                            world,
                            tagNames,
                            arguments.Get(names),
                            arguments.Get(tags),
                            arguments.Get(placed),
                            arguments.Get(digest),
                            log,
                            cancel
                        )
                        .ConfigureAwait(false)
                )
        )
        {
            Parameters = [names, tags, placed, digest],
        };
    }

    /// <summary>
    /// The box of the vertices of <paramref name="model"/> in its own space; null for a model with no vertex.
    /// </summary>
    internal static (Vector3 Min, Vector3 Max)? GetBox(Model model)
    {
        Vector3 min = new(float.MaxValue);
        Vector3 max = new(float.MinValue);
        foreach (Mesh mesh in model.Meshes)
        {
            foreach (Vertex vertex in mesh.Vertices.Span)
            {
                min = Vector3.Min(min, vertex.Position);
                max = Vector3.Max(max, vertex.Position);
            }
        }

        return min.X <= max.X ? (min, max) : null;
    }

    /// <summary>
    /// Each entity of <paramref name="world"/> with its components, boxed copies to print, and the part that placed
    /// it.
    /// </summary>
    /// <remarks>
    /// Game thread.
    /// </remarks>
    internal static ImmutableArray<Spawned> ReadWorld(World world)
    {
        Dictionary<Owner, PlacedPart> placed = world.GetPlaced();
        List<Entity> alive = [];
        foreach (EcsChunk chunk in world.Entities.Query())
        {
            alive.AddRange(chunk.Entities);
        }

        return
        [
            .. alive.Select(entity =>
            {
                IComponent[] components = world.Entities.GetComponents(entity);
                Owner? owner = components.OfType<Owner>().Select(static owner => (Owner?)owner).FirstOrDefault();

                return new Spawned(
                    entity.Id,
                    [.. components],
                    owner is { } by && placed.TryGetValue(by, out PlacedPart part) ? part : null
                );
            }),
        ];
    }

    /// <summary>
    /// Each object under <paramref name="node"/> that holds the id of an asset, with the id.
    /// </summary>
    /// <remarks>
    /// A handle is any object with an id, so the id of a script that a container holds is found as the id of a
    /// material is. The caller can add fields to an object that it gets.
    /// </remarks>
    internal static IEnumerable<(JsonObject Holder, ulong Id)> FindHandles(JsonNode? node)
    {
        if (node is JsonObject held && held["id"] is JsonValue value && value.TryGetValue(out ulong id))
            yield return (held, id);

        IEnumerable<JsonNode?> under = node switch
        {
            JsonArray items => items,
            JsonObject fields => fields.Select(static field => field.Value).ToArray(),
            _ => [],
        };
        foreach ((JsonObject, ulong) found in under.SelectMany(FindHandles))
        {
            yield return found;
        }
    }

    // The name of each tag of the entity that this run knows, so a tool reads a tag without the hash. A tag that
    // only a saved world holds has no name and is left out; its id stays in the Tags component.
    private static JsonArray DescribeTags(TagNames tagNames, Tags tags)
    {
        JsonArray names = [];
        foreach (Tag tag in tags)
        {
            if (tagNames.Find(tag) is { } name)
                names.Add(name);
        }

        return names;
    }

    // value as a JSON node of its own, with or without the defaults of its type, or null when JSON cannot hold it,
    // which it logs.
    private static JsonNode? WriteNode(JsonFormat json, object value, Type type, bool includesDefaults, Log log)
    {
        Result<JsonElement> written = json.Write(value, type, includesDefaults);
        if (!written.Ok)
        {
            log.Error($"A {type.Name} is left out: {written.Error}");

            return null;
        }

        return JsonNode.Parse(written.Value.GetRawText());
    }

    // value with each field that other holds the same left out; null when the two are the same. A field that the other
    // does not have at all stays.
    private static JsonNode? RemoveSame(JsonNode? value, JsonNode? other)
    {
        if (other is null)
            return value;

        if (value is not JsonObject held || other is not JsonObject theirs)
            return JsonNode.DeepEquals(value, other) ? null : value;

        // The field leaves the value first: what is left holds the nodes of the value itself, and a node has one
        // parent.
        JsonObject left = [];
        foreach (KeyValuePair<string, JsonNode?> pair in held.ToArray())
        {
            held.Remove(pair.Key);
            if (RemoveSame(pair.Value, theirs[pair.Key]) is { } differs)
                left[pair.Key] = differs;
        }

        return left.Count > 0 ? left : null;
    }

    private static async Task<JsonObject> DescribeAsync(
        Project project,
        IFileSystem files,
        Folders folders,
        JsonFormat json,
        Assets assets,
        World world,
        TagNames tagNames,
        string[] named,
        string[] tagged,
        bool isPlaced,
        bool isDigest,
        Log log,
        CancellationToken cancel
    )
    {
        // The ECS is read on this thread; the assets that name and resolve what it holds are loaded after.
        ImmutableArray<Spawned> spawned = ReadWorld(world);
        if (isDigest)
            return await DomainDigest.DescribeAsync(files, json, assets, spawned, log, cancel).ConfigureAwait(false);

        // The entities come first: each material that a slot of theirs holds is resolved while they are walked,
        // and the materials block then holds each one time, however many entities draw with it.
        (JsonArray entities, Dictionary<ulong, Material> used, HashSet<ulong> drawn) = await DescribeEntitiesAsync(
                json,
                assets,
                world.MaterialSets,
                tagNames,
                spawned,
                named,
                tagged,
                isPlaced,
                log,
                cancel
            )
            .ConfigureAwait(false);

        return new JsonObject
        {
            ["project"] = new JsonObject
            {
                ["name"] = project.Name,
                ["path"] = project.Path,
                ["screenshots"] = ScreenshotCommand.GetFolder(folders),
                ["entryPoint"] = DescribeHandle(assets, project.EntryPoint.Id),
                ["domains"] = new JsonArray([.. world.Domains.Select(open => DescribeHandle(assets, open.Id))]),
            },
            ["entities"] = entities,
            ["materials"] = DescribeMaterials(json, assets, used, log),
            ["models"] = await DescribeModelsAsync(json, assets, drawn, log, cancel).ConfigureAwait(false),
        };
    }

    // Each entity that passes the filters, with the materials that their slots name and the models that they draw.
    private static async Task<(
        JsonArray Entities,
        Dictionary<ulong, Material> Used,
        HashSet<ulong> Drawn
    )> DescribeEntitiesAsync(
        JsonFormat json,
        Assets assets,
        MaterialSets materialSets,
        TagNames tagNames,
        ImmutableArray<Spawned> spawned,
        string[] named,
        string[] tagged,
        bool isPlaced,
        Log log,
        CancellationToken cancel
    )
    {
        Dictionary<ulong, Material> used = [];
        HashSet<ulong> drawn = [];

        // The engine hashes each name asked for, so no caller holds a hash of its own.
        Tag[] asked = [.. tagged.Where(tag => tag.Length > 0).Select(tagNames.Add)];
        JsonArray entities = [];
        foreach (Spawned live in spawned)
        {
            PlacedPart? part = live.Placed;
            if (isPlaced && part is null)
                continue;

            // A placed entity is as its prefab part placed it: the part's components, with its transform where the
            // domain put it.
            Spawned entity =
                isPlaced && part is { } from
                    ? live with
                    {
                        Components = [from.At, .. from.Part.Components.Where(component => component is not Transform)],
                    }
                    : live;
            string name = part?.Part.Name ?? string.Empty;
            if (named.Length > 0 && !named.Any(start => name.StartsWith(start, StringComparison.OrdinalIgnoreCase)))
                continue;

            Tags tags = entity.Components.OfType<Tags>().FirstOrDefault();
            if (asked.Length > 0 && !asked.Any(tags.Has))
                continue;

            JsonObject described = new()
            {
                ["id"] = entity.Id,
                ["name"] = name,
                ["components"] = DescribeComponents(json, assets, entity, log),
            };
            if (DescribeTags(tagNames, tags) is { Count: > 0 } known)
                described["tags"] = known;

            if (!isPlaced && part is { } placed && DescribeBase(json, assets, entity, placed, log) is { } held)
                described["base"] = held;

            Renderer? renderer = entity
                .Components.OfType<Renderer>()
                .Select(drawer => (Renderer?)drawer)
                .FirstOrDefault();
            if (renderer is { } drawer && drawer.Model.Id != 0)
                drawn.Add(drawer.Model.Id);

            if (
                renderer is { } slotted
                && await DescribeSlotsAsync(json, assets, materialSets.Get(slotted.Materials), used, log, cancel)
                    .ConfigureAwait(false)
                    is { Count: > 0 } slots
            )
            {
                described["slots"] = slots;
            }

            entities.Add(described);
        }

        return (entities, used, drawn);
    }

    // Each component of the entity, by its type's name, with only the fields that differ from the type's defaults.
    private static JsonObject DescribeComponents(JsonFormat json, Assets assets, Spawned entity, Log log)
    {
        JsonObject components = [];
        foreach (IComponent component in entity.Components)
        {
            Type type = component.GetType();
            if (WriteNode(json, component, type, includesDefaults: false, log) is not { } set)
                continue;

            components[type.Name] = set;
            Resolve(assets, set);
        }

        return components;
    }

    // What the prefab holds where the live world holds something else: only the fields that differ, by the type's
    // name. A script that moves a light or an entity shows here as the value it started from.
    private static JsonObject? DescribeBase(JsonFormat json, Assets assets, Spawned entity, PlacedPart part, Log log)
    {
        JsonObject held = [];
        foreach (IComponent component in part.Part.Components)
        {
            Type type = component.GetType();

            // The part holds its transform in the prefab; the world holds it where the domain put the prefab.
            IComponent start = component is Transform ? part.At : component;
            if (
                entity.Components.FirstOrDefault(live => live.GetType() == type) is not { } now
                || WriteNode(json, start, type, includesDefaults: true, log) is not { } before
                || WriteNode(json, now, type, includesDefaults: true, log) is not { } live
            )
            {
                continue;
            }

            if (RemoveSame(before, live) is { } differs)
            {
                held[type.Name] = differs;
                Resolve(assets, held[type.Name]);
            }
        }

        return held.Count > 0 ? held : null;
    }

    // What a slot of the renderer holds over its material, by the number of the slot: only the slots that override
    // a param, as the handle of each slot is in the Renderer component already. It reads each material the slots
    // name into used, for the materials block.
    private static async Task<JsonArray> DescribeSlotsAsync(
        JsonFormat json,
        Assets assets,
        ImmutableArray<MaterialInstance> materials,
        Dictionary<ulong, Material> used,
        Log log,
        CancellationToken cancel
    )
    {
        JsonArray slots = [];
        int number = 0;
        foreach (MaterialInstance slot in materials)
        {
            await ReadMaterialAsync(assets, slot.Handle, used, log, cancel).ConfigureAwait(false);

            if (WriteResolved(json, assets, slot.Overrides, typeof(MaterialOverrides), log) is { } overrides)
                slots.Add(new JsonObject { ["slot"] = number, ["overrides"] = overrides });

            number++;
        }

        return slots;
    }

    // Reads the material into used, one time however many slots name it.
    private static async Task ReadMaterialAsync(
        Assets assets,
        AssetHandle<Material> material,
        Dictionary<ulong, Material> used,
        Log log,
        CancellationToken cancel
    )
    {
        if (material == AssetHandle<Material>.None || used.ContainsKey(material.Id))
            return;

        Result<Material> read = await assets.LoadAsync(material, null, cancel).ConfigureAwait(false);
        if (read.Ok)
            used[material.Id] = read.Value;
        else
            log.Error($"Material {material.Id} goes without its values: {read.Error}");
    }

    // Each material that the world draws with, one time, by its handle: the shader, the transparency, the sides
    // and the params of its shader's struct that it sets.
    private static JsonArray DescribeMaterials(
        JsonFormat json,
        Assets assets,
        Dictionary<ulong, Material> used,
        Log log
    )
    {
        JsonArray materials = [];
        foreach (KeyValuePair<ulong, Material> pair in used.OrderBy(pair => pair.Key))
        {
            if (WriteResolved(json, assets, pair.Value, typeof(Material), log) is not { } values)
                continue;

            materials.Add(new JsonObject { ["handle"] = DescribeHandle(assets, pair.Key), ["material"] = values });
        }

        return materials;
    }

    // Each model that a printed renderer draws, one time: where its origin is, the box of its vertices in its own
    // space, and the material slot of each of its meshes, in the order that the model holds them. What the importer
    // did to the file's axes, units and texture coordinates is the importer's own, and its gem prints it.
    private static async Task<JsonArray> DescribeModelsAsync(
        JsonFormat json,
        Assets assets,
        HashSet<ulong> drawn,
        Log log,
        CancellationToken cancel
    )
    {
        JsonArray models = [];
        foreach (ulong id in drawn.Order())
        {
            Result<Model> loaded = await assets
                .LoadAsync(new AssetHandle<Model>(id), null, cancel)
                .ConfigureAwait(false);
            if (!loaded.Ok)
            {
                log.Error($"Model {id} is left out: {loaded.Error}");

                continue;
            }

            JsonArray meshes = [];
            foreach (Mesh mesh in loaded.Value.Meshes)
            {
                meshes.Add(
                    new JsonObject
                    {
                        ["materialSlot"] = mesh.MaterialSlot,
                        ["vertices"] = mesh.Vertices.Length,
                        ["triangles"] = mesh.Indices.Length / 3,
                    }
                );
            }

            models.Add(
                new JsonObject
                {
                    ["handle"] = DescribeHandle(assets, id),
                    ["origin"] = WriteResolved(json, assets, loaded.Value.Origin, typeof(Vector3), log),
                    ["bounds"] = GetBox(loaded.Value) is { } box
                        ? new JsonObject
                        {
                            ["min"] = new JsonArray(box.Min.X, box.Min.Y, box.Min.Z),
                            ["max"] = new JsonArray(box.Max.X, box.Max.Y, box.Max.Z),
                        }
                        : null,
                    ["meshes"] = meshes,
                }
            );
        }

        return models;
    }

    // value as JSON with only what differs from the defaults of its type, and each handle in it resolved; null
    // when it holds nothing but defaults.
    private static JsonNode? WriteResolved(JsonFormat json, Assets assets, object value, Type type, Log log)
    {
        if (WriteNode(json, value, type, includesDefaults: false, log) is not { } set || set is JsonObject { Count: 0 })
            return null;

        Resolve(assets, set);

        return set;
    }

    // Adds the path and the type of the asset to each handle under the node, which a file writes as its id alone.
    private static void Resolve(Assets assets, JsonNode? node)
    {
        foreach ((JsonObject handle, ulong id) in FindHandles(node))
        {
            AddAsset(assets, handle, id);
        }
    }

    // The asset with the id: its id, its path and its type; the id alone for one that no file has.
    private static JsonObject DescribeHandle(Assets assets, ulong id)
    {
        JsonObject described = new() { ["id"] = id };
        AddAsset(assets, described, id);

        return described;
    }

    private static void AddAsset(Assets assets, JsonObject handle, ulong id)
    {
        if (assets.FindFile(id) is not { } found)
            return;

        handle["path"] = found.Path;
        handle["type"] = found.Type;
        handle["file"] = found.File;
    }

    /// <summary>
    /// One entity of the live world, read on the game thread: its id, its components, and the part that placed it,
    /// for an entity that the files of a domain placed.
    /// </summary>
    internal sealed record Spawned(int Id, ImmutableArray<IComponent> Components, PlacedPart? Placed);
}
