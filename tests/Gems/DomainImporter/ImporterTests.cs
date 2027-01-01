using System.Collections.Immutable;
using System.Linq;
using System.Numerics;
using Magic.Ecs.Components;
using Magic.Media;
using Magic.Resources.Components;
using Magic.Testing;
using Magic.Utils;
using Xunit;

namespace Magic.DomainImporter.Tests;

/// <summary>
/// A <c>.domain</c> file as a domain: a part for each entity, with its components, its tags and what is under it.
/// </summary>
public sealed class ImporterTests
{
    [Fact]
    public void AnEntityHasTheComponentsThatTheFileNames()
    {
        using TestRun run = new(Registration.Register);

        Result<Domain> domain = Load(
            run,
            """
            { "entities": [ { "components": [
                { "id": 7018, "values": { "position": { "x": 3 } } }, { "id": 7002, "values": {} }
            ] } ] }
            """
        );

        DomainPart part = Assert.Single(domain.Value?.Parts ?? []);
        Assert.Equal([new Transform { Position = new Vector3(3, 0, 0) }, new Camera()], part.Components);
    }

    [Fact]
    public void TheTagsOfAnEntityAreOneComponent()
    {
        using TestRun run = new(Registration.Register);

        Result<Domain> domain = Load(run, """{ "entities": [ { "tags": ["lamp", "player", "lamp"] } ] }""");

        Tags expected = default;
        expected.Add(Tag.Player);
        expected.Add(Tag.Create("lamp"));
        Assert.Equal([expected], Assert.Single(domain.Value?.Parts ?? []).Components);
    }

    [Fact]
    public void ATagPastTheCapacityOfAnEntityIsLeftOutWithAWarning()
    {
        using TestRun run = new(Registration.Register);

        Load(run, """{ "entities": [ { "tags": ["a", "b", "c", "d", "e", "f", "g", "h", "ninth"] } ] }""");

        Assert.Single(
            run.Logged.Messages,
            line => line.Contains("\"ninth\", which is left out", StringComparison.Ordinal)
        );
    }

    [Fact]
    public void AnEntityGoesWithoutAComponentThatNoGemDeclares()
    {
        using TestRun run = new(Registration.Register);

        Result<Domain> domain = Load(
            run,
            """{ "entities": [ { "components": [ { "id": 1, "values": {} }, { "id": 7002, "values": {} } ] } ] }"""
        );

        Assert.Equal([new Camera()], Assert.Single(domain.Value?.Parts ?? []).Components);
    }

    [Fact]
    public void AComponentThatNoGemDeclaresLogsAnErrorWithTheEntity()
    {
        using TestRun run = new(Registration.Register);

        Load(run, """{ "entities": [ { "name": "Lamp", "components": [ { "id": 1, "values": {} } ] } ] }""");

        Assert.Single(
            run.Logged.Messages,
            line => line.Contains("Lamp goes without component 1:", StringComparison.Ordinal)
        );
    }

    [Fact]
    public void AComponentWhoseValuesDoNotFitLogsAnErrorWithTheEntity()
    {
        using TestRun run = new(Registration.Register);

        Load(
            run,
            """{ "entities": [ { "name": "Lamp", "components": [ { "id": 7018, "values": { "size": 1 } } ] } ] }"""
        );

        Assert.Single(
            run.Logged.Messages,
            line => line.Contains("Lamp goes without component Transform", StringComparison.Ordinal)
        );
    }

    [Fact]
    public void TheEntitiesUnderAnEntityAreItsChildren()
    {
        using TestRun run = new(Registration.Register);

        Result<Domain> domain = Load(
            run,
            """
            { "entities": [ { "name": "Table", "children": [
              { "name": "Leg", "children": [ { "name": "Foot" } ] }, { "name": "Top" } ] } ] }
            """
        );

        Assert.Equal(["Table", "Table/Leg", "Table/Leg/Foot", "Table/Top"], GetPaths(domain.Value?.Parts ?? []));
    }

    [Fact]
    public void ThePartsOfAPlacedDomainComeBeforeTheChildrenOfTheEntity()
    {
        using TestRun run = new(Registration.Register);
        run.WriteAsset<Domain>("Lamp.domain", 7, """{ "entities": [ { "name": "Bulb" } ] }""");

        Result<Domain> domain = Load(
            run,
            """
            { "entities": [ { "name": "Room", "domain": { "id": 7 }, "children": [ { "name": "Door" } ] } ] }
            """
        );

        Assert.Equal(["Room", "Room/Bulb", "Room/Door"], GetPaths(domain.Value?.Parts ?? []));
    }

    [Fact]
    public void APlacedDomainThatDoesNotLoadFailsWithTheEntityThatPlacesIt()
    {
        using TestRun run = new(Registration.Register);

        Result<Domain> domain = Load(
            run,
            """{ "entities": [ { "children": [ { "name": "Shelf", "domain": { "id": 99 } } ] } ] }"""
        );

        Assert.Contains("Shelf places a domain that does not load", domain.Error, StringComparison.Ordinal);
    }

    [Fact]
    public void AFileThatIsNoJsonFails()
    {
        using TestRun run = new(Registration.Register);

        Result<Domain> domain = Load(run, "{ \"entities\": [");

        Assert.Contains("$.entities", domain.Error, StringComparison.Ordinal);
    }

    // A file of so many entities is read on more than one thread.
    [Fact]
    public void TheEntitiesOfALargeFileKeepTheOrderOfTheFile()
    {
        using TestRun run = new(Registration.Register);
        ImmutableArray<string> names = [.. Enumerable.Range(0, 500).Select(static index => $"Tree {index}")];

        Result<Domain> domain = Load(
            run,
            $$"""{ "entities": [ {{string.Join(',', names.Select(name => $$"""{ "name": "{{name}}" }"""))}} ] }"""
        );

        Assert.Equal(names, GetPaths(domain.Value?.Parts ?? []));
    }

    [Fact]
    public void AChangeOfAPlacedDomainComesWithTheNextLoad()
    {
        using TestRun run = new(Registration.Register);
        run.WriteAsset<Domain>("Lamp.domain", 7, """{ "entities": [ { "name": "Bulb" } ] }""");
        Load(run, """{ "entities": [ { "name": "Room", "domain": { "id": 7 } } ] }""");
        run.WriteAsset<Domain>("Lamp.domain", 7, """{ "entities": [ { "name": "Candle" } ] }""");

        Result<Domain> after = run.Wait(
            run.Get<Assets>().LoadAsync(new AssetHandle<Domain>(1), null, CancellationToken.None)
        );

        Assert.Equal(["Room", "Room/Candle"], GetPaths(after.Value?.Parts ?? []));
    }

    private static Result<Domain> Load(TestRun run, string text)
    {
        AssetHandle<Domain> room = run.WriteAsset<Domain>("Room.domain", 1, text);

        return run.Wait(run.Get<Assets>().LoadAsync(room, null, CancellationToken.None));
    }

    // The name of each part after the names of the parts over it, a part before those under it.
    private static IEnumerable<string> GetPaths(ImmutableArray<DomainPart> parts, string over = "") =>
        parts.SelectMany(part => GetPaths(part.Children, over + part.Name + "/").Prepend(over + part.Name));
}
