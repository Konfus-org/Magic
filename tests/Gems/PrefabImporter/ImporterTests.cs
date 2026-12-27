using System.Collections.Immutable;
using System.Linq;
using System.Numerics;
using Magic.Ecs.Components;
using Magic.Media;
using Magic.Testing;
using Magic.Utils;
using Xunit;
using Log = Magic.Debugging.Log;

namespace Magic.PrefabImporter.Tests;

/// <summary>
/// A <c>.prefab</c> file as a prefab: a part for each entity, with its components, its tags and what is under it.
/// </summary>
public sealed class ImporterTests
{
    [Fact]
    public void AnEntityHasTheComponentsThatTheFileNames()
    {
        using TestRun run = new(Registration.Register);

        Result<Prefab> prefab = Load(
            run,
            """
            { "entities": [ { "components": { "Transform": { "position": { "x": 3 } }, "Camera": {} } } ] }
            """
        );

        PrefabPart part = Assert.Single(prefab.Value?.Parts ?? []);
        Assert.Equal([new Transform { Position = new Vector3(3, 0, 0) }, new Camera()], part.Components);
    }

    [Fact]
    public void TheTagsOfAnEntityAreOneComponent()
    {
        using TestRun run = new(Registration.Register);

        Result<Prefab> prefab = Load(run, """{ "entities": [ { "tags": ["lamp", "player", "lamp"] } ] }""");

        Tags expected = default;
        expected.Add(Tag.Player);
        expected.Add(Tag.Create("lamp"));
        Assert.Equal([expected], Assert.Single(prefab.Value?.Parts ?? []).Components);
    }

    [Fact]
    public void ATagPastTheCapacityOfAnEntityIsLeftOutWithAWarning()
    {
        using TestRun run = new(Registration.Register);
        Lines lines = new();
        using Subscription sink = run.Get<Log>().Register(lines);

        Load(run, """{ "entities": [ { "tags": ["a", "b", "c", "d", "e", "f", "g", "h", "ninth"] } ] }""");

        Assert.Single(lines.Messages, line => line.Contains("\"ninth\", which is left out", StringComparison.Ordinal));
    }

    [Fact]
    public void AnEntityGoesWithoutAComponentThatNoGemDeclares()
    {
        using TestRun run = new(Registration.Register);

        Result<Prefab> prefab = Load(run, """{ "entities": [ { "components": { "Unknown": {}, "Camera": {} } } ] }""");

        Assert.Equal([new Camera()], Assert.Single(prefab.Value?.Parts ?? []).Components);
    }

    [Fact]
    public void AComponentThatNoGemDeclaresLogsAnErrorWithTheEntity()
    {
        using TestRun run = new(Registration.Register);
        Lines lines = new();
        using Subscription sink = run.Get<Log>().Register(lines);

        Load(run, """{ "entities": [ { "name": "Lamp", "components": { "Unknown": {} } } ] }""");

        Assert.Single(
            lines.Messages,
            line => line.Contains("Lamp goes without component Unknown", StringComparison.Ordinal)
        );
    }

    [Fact]
    public void AComponentWhoseValuesDoNotFitLogsAnErrorWithTheEntity()
    {
        using TestRun run = new(Registration.Register);
        Lines lines = new();
        using Subscription sink = run.Get<Log>().Register(lines);

        Load(run, """{ "entities": [ { "name": "Lamp", "components": { "Transform": { "size": 1 } } } ] }""");

        Assert.Single(
            lines.Messages,
            line => line.Contains("Lamp goes without component Transform", StringComparison.Ordinal)
        );
    }

    [Fact]
    public void TheEntitiesUnderAnEntityAreItsChildren()
    {
        using TestRun run = new(Registration.Register);

        Result<Prefab> prefab = Load(
            run,
            """
            { "entities": [ { "name": "Table", "children": [
              { "name": "Leg", "children": [ { "name": "Foot" } ] }, { "name": "Top" } ] } ] }
            """
        );

        Assert.Equal(["Table", "Table/Leg", "Table/Leg/Foot", "Table/Top"], GetPaths(prefab.Value?.Parts ?? []));
    }

    [Fact]
    public void ThePartsOfAPlacedPrefabComeBeforeTheChildrenOfTheEntity()
    {
        using TestRun run = new(Registration.Register);
        run.WriteAsset<Prefab>("Lamp.prefab", 7, """{ "entities": [ { "name": "Bulb" } ] }""");

        Result<Prefab> prefab = Load(
            run,
            """
            { "entities": [ { "name": "Room", "prefab": { "id": 7 }, "children": [ { "name": "Door" } ] } ] }
            """
        );

        Assert.Equal(["Room", "Room/Bulb", "Room/Door"], GetPaths(prefab.Value?.Parts ?? []));
    }

    [Fact]
    public void APlacedPrefabThatDoesNotLoadFailsWithTheEntityThatPlacesIt()
    {
        using TestRun run = new(Registration.Register);

        Result<Prefab> prefab = Load(
            run,
            """{ "entities": [ { "children": [ { "name": "Shelf", "prefab": { "id": 99 } } ] } ] }"""
        );

        Assert.Contains("Shelf places a prefab that does not load", prefab.Error, StringComparison.Ordinal);
    }

    [Fact]
    public void AFileThatIsNoJsonFails()
    {
        using TestRun run = new(Registration.Register);

        Result<Prefab> prefab = Load(run, "{ \"entities\": [");

        Assert.False(prefab.Ok);
    }

    // A file of so many entities is read on more than one thread.
    [Fact]
    public void TheEntitiesOfALargeFileKeepTheOrderOfTheFile()
    {
        using TestRun run = new(Registration.Register);
        ImmutableArray<string> names = [.. Enumerable.Range(0, 500).Select(static index => $"Tree {index}")];

        Result<Prefab> prefab = Load(
            run,
            $$"""{ "entities": [ {{string.Join(',', names.Select(name => $$"""{ "name": "{{name}}" }"""))}} ] }"""
        );

        Assert.Equal(names, GetPaths(prefab.Value?.Parts ?? []));
    }

    [Fact]
    public void AChangeOfAPlacedPrefabComesWithTheNextLoad()
    {
        using TestRun run = new(Registration.Register);
        run.WriteAsset<Prefab>("Lamp.prefab", 7, """{ "entities": [ { "name": "Bulb" } ] }""");
        Load(run, """{ "entities": [ { "name": "Room", "prefab": { "id": 7 } } ] }""");
        run.WriteAsset<Prefab>("Lamp.prefab", 7, """{ "entities": [ { "name": "Candle" } ] }""");

        Result<Prefab> after = run.Wait(
            run.Get<Assets>().LoadAsync(new AssetHandle<Prefab>(1), null, CancellationToken.None)
        );

        Assert.Equal(["Room", "Room/Candle"], GetPaths(after.Value?.Parts ?? []));
    }

    private static Result<Prefab> Load(TestRun run, string text)
    {
        AssetHandle<Prefab> room = run.WriteAsset<Prefab>("Room.prefab", 1, text);

        return run.Wait(run.Get<Assets>().LoadAsync(room, null, CancellationToken.None));
    }

    // The name of each part after the names of the parts over it, a part before those under it.
    private static IEnumerable<string> GetPaths(ImmutableArray<PrefabPart> parts, string over = "") =>
        parts.SelectMany(part => GetPaths(part.Children, over + part.Name + "/").Prepend(over + part.Name));
}
