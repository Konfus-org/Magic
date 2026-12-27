using System.Collections.Immutable;
using System.IO.Hashing;
using System.Linq;
using System.Numerics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Magic.Debugging;
using Magic.Ecs;
using Magic.Ecs.Components;
using Magic.Files;
using Magic.Media;
using Magic.Utils;

namespace Magic.CLI.BuiltIn;

/// <summary>
/// <c>query domain --digest</c>: one short row for each entity that the domain's files place, for a tool that must tell
/// which entities changed and where they are, as the hash of a reference view does (UpdateReferences.ps1).
/// </summary>
/// <remarks>
/// <para>
/// A row holds the entity's name, its kind, the center and the radius of a sphere around what it draws, and a digest of
/// what a render of it reads: each component as the prefab part holds it at its place, but its tags, and the bytes of
/// each asset file that a handle of those components names, with each file that asset depends on and each
/// <c>.meta</c>. A domain of many entities prints in seconds, where a script that hashed the full print would take
/// minutes.
/// </para>
/// <para>
/// The kinds: <c>drawn</c> has a <see cref="Renderer"/>, with the sphere around its model's box; <c>lamp</c> has a
/// <see cref="PointLight"/> or a <see cref="RectLight"/>, with a radius of 0; <c>marker</c> holds only a
/// <see cref="Transform"/> and tags, as the camera of a view; <c>global</c> is any other, as the sky and the sun, and
/// a drawn entity whose model does not load. The <c>files</c> list holds each file that a digest read, so a tool can
/// tell the files that no entity names.
/// </para>
/// </remarks>
internal static class DomainDigest
{
    public static async Task<JsonObject> DescribeAsync(
        IFileSystem files,
        JsonDialect json,
        Assets assets,
        ImmutableArray<DomainQuery.Spawned> spawned,
        Log log,
        CancellationToken cancel
    )
    {
        // The digest of each asset's files that a row read, by the asset's id.
        Dictionary<ulong, string> assetDigests = [];

        // The sphere of each model in its own space, by its id; null for one that did not load.
        Dictionary<ulong, (Vector3 Center, float Radius)?> models = [];

        // Each file that a digest read.
        SortedSet<string> read = [with(StringComparer.Ordinal)];

        List<JsonObject> rows = [];
        foreach (DomainQuery.Spawned entity in spawned)
        {
            if (entity.Placed is not { } part)
                continue;

            rows.Add(
                await DescribeAsync(files, json, assets, part, assetDigests, models, read, log, cancel)
                    .ConfigureAwait(false)
            );
        }

        // By name and digest, not in the order of the world's storage, which a new component of one entity changes.
        rows.Sort(
            (left, right) =>
                string.CompareOrdinal(
                    $"{(string?)left["name"]}|{(string?)left["digest"]}",
                    $"{(string?)right["name"]}|{(string?)right["digest"]}"
                )
        );

        return new JsonObject
        {
            ["entities"] = new JsonArray([.. rows]),
            ["files"] = new JsonArray([.. read.Select(file => (JsonNode)file)]),
        };
    }

    private static string Hash(string text) => Convert.ToHexString(XxHash128.Hash(Encoding.UTF8.GetBytes(text)));

    // Adds to ids each asset id that a handle under the node names.
    private static void AddIds(JsonNode? node, SortedSet<ulong> ids)
    {
        if (node is JsonArray items)
        {
            foreach (JsonNode? item in items)
            {
                AddIds(item, ids);
            }

            return;
        }

        if (node is not JsonObject held)
            return;

        if (held["id"] is JsonValue value && value.TryGetValue(out ulong id) && id != 0)
            ids.Add(id);

        foreach (KeyValuePair<string, JsonNode?> pair in held)
        {
            AddIds(pair.Value, ids);
        }
    }

    private static async Task<JsonObject> DescribeAsync(
        IFileSystem files,
        JsonDialect json,
        Assets assets,
        PlacedPart part,
        Dictionary<ulong, string> assetDigests,
        Dictionary<ulong, (Vector3 Center, float Radius)?> models,
        SortedSet<string> read,
        Log log,
        CancellationToken cancel
    )
    {
        StringBuilder text = new();
        SortedSet<ulong> ids = [];
        bool isDrawn = false;
        bool isLamp = false;
        bool isMarker = true;
        AssetHandle<Model> model = AssetHandle<Model>.None;

        // The part's components but its tags, which no render reads, with its transform where the domain put it.
        IComponent[] components = [part.At, .. part.Part.Components.Where(held => held is not Transform and not Tags)];
        foreach (IComponent component in components.OrderBy(held => held.GetType().Name, StringComparer.Ordinal))
        {
            Type type = component.GetType();
            Result<JsonElement> written = json.Write(component, type, includesDefaults: false);
            if (!written.Ok)
            {
                log.Error($"A {type.Name} of {part.Part.Name} is left out of its digest: {written.Error}");

                continue;
            }

            text.Append(type.Name).Append('=').Append(written.Value.GetRawText()).Append('|');
            AddIds(JsonNode.Parse(written.Value.GetRawText()), ids);
            // A renderer with no model, such as a terrain entity's before its gem gives it a section, draws nothing of
            // its own, so the part counts as global.
            isDrawn |= component is Renderer { Model.Id: not 0 };
            isLamp |= component is PointLight or RectLight;
            isMarker &= component is Transform;
            if (component is Renderer renderer)
                model = renderer.Model;
        }

        foreach (ulong id in ids)
        {
            text.Append("asset ")
                .Append(id)
                .Append(' ')
                .Append(GetAssetDigest(files, assets, id, assetDigests, read, log))
                .Append('|');
        }

        string kind = (isDrawn, isLamp, isMarker) switch
        {
            (true, _, _) => "drawn",
            (_, true, _) => "lamp",
            (_, _, true) => "marker",
            _ => "global",
        };
        Vector3 center = part.At.Position;
        float radius = 0;
        if (isDrawn)
        {
            if (await GetModelSphereAsync(assets, model, models, log, cancel).ConfigureAwait(false) is { } sphere)
            {
                Vector3 scale = Vector3.Abs(part.At.Scale);
                center = Vector3.Transform(sphere.Center, part.At.Matrix);
                radius = sphere.Radius * MathF.Max(scale.X, MathF.Max(scale.Y, scale.Z));
            }
            else
            {
                // A model that does not load has no box, so it reaches each view.
                kind = "global";
            }
        }

        return new JsonObject
        {
            ["name"] = part.Part.Name,
            ["kind"] = kind,
            ["at"] = new JsonArray(center.X, center.Y, center.Z),
            ["radius"] = radius,
            ["digest"] = Hash(text.ToString()),
        };
    }

    // The digest of the files of an asset and of each asset that it depends on, each with its .meta, by their paths
    // under the asset directories; "none" for an id that no file has.
    private static string GetAssetDigest(
        IFileSystem files,
        Assets assets,
        ulong id,
        Dictionary<ulong, string> assetDigests,
        SortedSet<string> read,
        Log log
    )
    {
        if (assetDigests.TryGetValue(id, out string? known))
            return known;

        StringBuilder text = new();
        foreach (ulong each in (ulong[])[id, .. assets.GetDependencies(id).Order()])
        {
            if (assets.FindFile(each) is not { } found)
                continue;

            text.Append(found.Path).Append(' ').Append(GetFileDigest(files, found.File, read, log));
            string meta = found.File + ".meta";
            if (files.FileExists(meta))
                text.Append(" meta ").Append(GetFileDigest(files, meta, read, log));

            text.Append('|');
        }

        string digest = text.Length > 0 ? Hash(text.ToString()) : "none";
        assetDigests[id] = digest;

        return digest;
    }

    private static string GetFileDigest(IFileSystem files, string file, SortedSet<string> read, Log log)
    {
        read.Add(file);
        Result<byte[]> bytes = files.ReadBytes(file);
        if (bytes.Ok)
            return Convert.ToHexString(XxHash128.Hash(bytes.Value));

        // A file that cannot be read now digests as unread, which no digest of its bytes matches.
        log.Warn($"{file} is unread in the digest: {bytes.Error}");

        return "unread";
    }

    // The sphere around the box of a model's vertices, in its own space; null when it does not load, which it logs.
    private static async Task<(Vector3 Center, float Radius)?> GetModelSphereAsync(
        Assets assets,
        AssetHandle<Model> model,
        Dictionary<ulong, (Vector3 Center, float Radius)?> models,
        Log log,
        CancellationToken cancel
    )
    {
        if (models.TryGetValue(model.Id, out (Vector3 Center, float Radius)? known))
            return known;

        (Vector3 Center, float Radius)? sphere = null;
        Result<Model> loaded = await assets.LoadAsync(model, null, cancel).ConfigureAwait(false);
        if (!loaded.Ok)
            log.Error($"Model {model.Id} has no box in the digest: {loaded.Error}");
        else if (DomainQuery.GetBox(loaded.Value) is { } box)
            sphere = ((box.Min + box.Max) / 2, (box.Max - box.Min).Length() / 2);

        models[model.Id] = sphere;

        return sphere;
    }
}
