using System.Collections.Immutable;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Magic.Ecs;
using Magic.Ecs.Components;
using Magic.Files;
using Magic.Media;
using Magic.Media.Pipeline;
using Magic.Utils;

namespace Magic.PrefabImporter;

/// <summary>
/// Writes a <see cref="Prefab"/> as the <c>.prefab</c> file that the <see cref="Importer"/> reads.
/// </summary>
/// <remarks>
/// A part that places a prefab is written with the handle of that prefab, and without the parts that the prefab
/// brings. A field of a component that holds the default of its type is left out, unless the export asks for the
/// defaults. A tag that this run has no name for fails the export.
/// </remarks>
internal sealed class Exporter(Assets assets, JsonDialect json, TagNames tagNames) : IAssetExporter<Prefab>
{
    public ImmutableArray<string> Extensions { get; } = [".prefab", ".chunk", ".global"];

    public async Task<Result<ReadOnlyMemory<byte>>> ExportAsync(
        Prefab asset,
        bool includesDefaults,
        IProgress<LoadProgress>? progress,
        CancellationToken cancel
    )
    {
        // One entity to a line, which keeps the file readable and its differences short.
        StringBuilder file = new("{\n    \"entities\": [");
        for (int i = 0; i < asset.Parts.Length; i++)
        {
            Result<JsonObject> entity = await WritePartAsync(asset.Parts[i], includesDefaults, cancel)
                .ConfigureAwait(false);
            if (!entity.Ok)
                return Result.Failure(entity.Error);

            file.Append(i == 0 ? "\n        " : ",\n        ").Append(entity.Value.ToJsonString(json.Options));
        }

        file.Append("\n    ]\n}\n");

        return Result.Success<ReadOnlyMemory<byte>>(Encoding.UTF8.GetBytes(file.ToString()));
    }

    // A file holds a tag by its name. A tag with no name in this run cannot be written, and to leave it out would lose
    // it with no message.
    private Result<JsonArray> WriteTags(Tags tags)
    {
        JsonArray names = [];
        foreach (Tag tag in tags)
        {
            if (!tag.IsValid)
                continue;

            if (tagNames.Find(tag) is not { } name)
                return Result.Failure($"The tag {tag.Id} has no name in this run. Add its name to the tag names.");

            names.Add(name);
        }

        return Result.Success(names);
    }

    // The entity of a file that part is read from: its name, the prefab that it places, its tags,
    // its components and the entities under it.
    private async Task<Result<JsonObject>> WritePartAsync(
        PrefabPart part,
        bool includesDefaults,
        CancellationToken cancel
    )
    {
        JsonObject entity = [];
        if (part.Name.Length > 0)
            entity["name"] = part.Name;

        // The parts of the prefab that it places are the first under it, and the file holds only the handle.
        int placedParts = 0;
        if (part.Placed != AssetHandle<Prefab>.None)
        {
            Result<Prefab> placed = await assets.LoadAsync(part.Placed, null, cancel).ConfigureAwait(false);
            if (!placed.Ok)
                return Result.Failure($"{part.Name} places a prefab that does not load: {placed.Error}");

            entity["prefab"] = new JsonObject { ["id"] = part.Placed.Id };
            placedParts = placed.Value.Parts.Length;
        }

        JsonObject components = [];
        foreach (IComponent component in part.Components)
        {
            if (component is Tags tags)
            {
                Result<JsonArray> names = WriteTags(tags);
                if (!names.Ok)
                    return Result.Failure(names.Error);

                entity["tags"] = names.Value;

                continue;
            }

            Result<JsonElement> written = json.Write(component, component.GetType(), includesDefaults);
            if (!written.Ok)
                return Result.Failure($"{part.Name}'s {component.GetType().Name} was not written: {written.Error}");

            // A component is an object, or a list as a container of scripts is.
            components[component.GetType().Name] = JsonNode.Parse(written.Value.GetRawText());
        }

        if (components.Count > 0)
            entity["components"] = components;

        JsonArray children = [];
        foreach (PrefabPart child in part.Children.Skip(placedParts))
        {
            Result<JsonObject> written = await WritePartAsync(child, includesDefaults, cancel).ConfigureAwait(false);
            if (!written.Ok)
                return written;

            children.Add(written.Value);
        }

        if (children.Count > 0)
            entity["children"] = children;

        return Result.Success(entity);
    }
}
