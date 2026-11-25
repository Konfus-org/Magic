using System.Collections.Immutable;
using System.CommandLine;
using System.Globalization;
using System.Linq;
using System.Numerics;
using Magic.Assets;
using Magic.Debugging;
using Magic.Ecs.Components;
using Magic.Threading;
using Magic.Utils;
using Magic.Worlds;

namespace Magic.CommandLine.Commands;

/// <summary>
/// <c>view</c>: puts the player's camera at a reference view, an entity of the domain with the
/// <c>render-reference</c> tag, at its world position and rotation. With no name, it lists the views.
/// </summary>
/// <remarks>
/// A view is named as its entity, as <c>ReferenceView.CabinWall</c>, or by the name of the visual tests, as
/// <c>cabin-wall</c>, which reads as <c>ReferenceView.</c> and the words in upper camel case. Only the camera moves:
/// a script of the player that turns or moves it goes on doing so, and the field of view stays.
/// </remarks>
internal static class ViewCommand
{
    private const string ViewTag = "render-reference";
    private const string ViewPrefix = "ReferenceView.";

    public static Command Create(App app, AssetManager assets, World world, CommandQueue queue)
    {
        Argument<string?> name = new("name")
        {
            Description = "The view, as cabin-wall or ReferenceView.CabinWall; without it, the views are listed",
            Arity = ArgumentArity.ZeroOrOne,
        };
        Command view = new("view", "Puts the camera at a reference view of the domain, or lists the views") { name };
        view.SetAction(parsed => View(parsed.GetValue(name)));

        return view;

        // The names of the tagged entities come from the prefabs that placed them, which load off the game thread,
        // so the lines after this one wait, and the camera moves on the game thread.
        void View(string? asked)
        {
            if (!CommandLookups.IsProjectOpen(app, "view in"))
                return;

            ImmutableArray<DomainQuery.Spawned> spawned = DomainQuery.ReadWorld(world);
            ImmutableDictionary<string, Transform> views = [];
            Task reading = ReadAsync();
            reading.FireAndForget();
            queue.Hold(reading, () => Apply(views, asked));

            async Task ReadAsync() => views = await ReadViewsAsync(app, assets, world, spawned).ConfigureAwait(false);
        }

        void Apply(ImmutableDictionary<string, Transform> views, string? asked)
        {
            if (asked is null)
            {
                Log.Info($"The views: {string.Join(", ", views.Keys.Order(StringComparer.Ordinal))}.");

                return;
            }

            string entity = asked.StartsWith(ViewPrefix, StringComparison.Ordinal) ? asked : ToEntityName(asked);
            if (!views.TryGetValue(entity, out Transform at))
            {
                Log.Error(
                    $"There is no view {entity} tagged {ViewTag}; the views: {string.Join(", ", views.Keys.Order(StringComparer.Ordinal))}."
                );

                return;
            }

            Result<int> placed = EntityPaths.Write(world, "player.transform.position", [ToJson(at.Position)]);
            Result<int> turned = placed.Ok
                ? EntityPaths.Write(world, "player.transform.rotation", [ToJson(at.Rotation)])
                : placed;
            if (turned.Ok)
                Log.Info($"The camera is at {entity}.");
            else
                Log.Error($"The camera was not put at {entity}: {turned.Error}");
        }
    }

    /// <summary>
    /// The world transform of each entity that carries the view tag, by its name.
    /// </summary>
    private static async Task<ImmutableDictionary<string, Transform>> ReadViewsAsync(
        App app,
        AssetManager assets,
        World world,
        ImmutableArray<DomainQuery.Spawned> spawned
    )
    {
        Tag tag = Tag.From(ViewTag);
        DomainQuery.Spawned[] tagged =
        [
            .. spawned.Where(entity => entity.Components.OfType<Tags>().Any(tags => tags.Has(tag))),
        ];
        ImmutableDictionary<ulong, ImmutableArray<PlacedPart>> prefabs = await DomainQuery
            .ReadPrefabsAsync(app, assets, world, [.. tagged])
            .ConfigureAwait(false);
        ImmutableDictionary<string, Transform>.Builder views = ImmutableDictionary.CreateBuilder<string, Transform>();
        foreach (DomainQuery.Spawned entity in tagged)
        {
            if (DomainQuery.FindPart(prefabs, entity) is { } part && part.Part.Name is { Length: > 0 } partName)
                views[partName] = entity.Components.OfType<Transform>().FirstOrDefault();
        }

        return views.ToImmutable();
    }

    /// <summary>
    /// The entity's name of a view named as the visual tests name it: <c>cabin-wall</c> is
    /// <c>ReferenceView.CabinWall</c>.
    /// </summary>
    private static string ToEntityName(string view) =>
        ViewPrefix
        + string.Concat(
            view.Split('-', StringSplitOptions.RemoveEmptyEntries)
                .Select(word => char.ToUpperInvariant(word[0]) + word[1..])
        );

    private static string ToJson(Vector3 value) =>
        string.Create(CultureInfo.InvariantCulture, $"{{\"x\":{value.X},\"y\":{value.Y},\"z\":{value.Z}}}");

    private static string ToJson(Quaternion value) =>
        string.Create(
            CultureInfo.InvariantCulture,
            $"{{\"x\":{value.X},\"y\":{value.Y},\"z\":{value.Z},\"w\":{value.W}}}"
        );
}
