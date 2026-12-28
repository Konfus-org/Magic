using System.Collections.Immutable;
using System.Linq;
using System.Numerics;
using System.Text.Json.Nodes;
using Magic.Ecs.Components;
using Magic.Media;
using Magic.Testing;
using Magic.Utils;
using Xunit;

namespace Magic.PrefabImporter.Tests;

/// <summary>
/// A prefab as the <c>.prefab</c> file that a person would write for it.
/// </summary>
public sealed class ExporterTests
{
    private const string File = "Room.prefab";

    [Fact]
    public void APartIsAnEntityWithItsNameAndTheValuesOfItsComponentsThatAreNoDefaults()
    {
        using TestRun run = new(Registration.Register);
        Prefab room = Create(
            new PrefabPart { Name = "Lamp", Components = [new Transform { Position = new Vector3(3, 0, 0) }] }
        );

        Export(run, room, includesDefaults: false);

        AssertIsEntity(run, """{ "name": "Lamp", "components": { "Transform": { "position": { "x": 3 } } } }""");
    }

    [Fact]
    public void AnExportWithDefaultsWritesEachValueOfAComponent()
    {
        using TestRun run = new(Registration.Register);
        Prefab room = Create(new PrefabPart { Components = [new Renderer()] });

        Export(run, room, includesDefaults: true);

        Assert.Equal(
            ["model", "materials", "isShadowless"],
            Assert.IsType<JsonObject>(ReadEntity(run)?["components"]?["Renderer"]).Select(static member => member.Key)
        );
    }

    [Fact]
    public void TheTagsOfAPartAreWrittenByTheirNames()
    {
        using TestRun run = new(Registration.Register);
        Tags tags = default;
        tags.Add(Tag.Player);
        tags.Add(run.Get<TagNames>().Add("lamp"));

        Export(run, Create(new PrefabPart { Components = [tags] }), includesDefaults: false);

        AssertIsEntity(run, """{ "tags": ["player", "lamp"] }""");
    }

    [Fact]
    public void ATagWithNoNameInTheRunFailsTheExport()
    {
        using TestRun run = new(Registration.Register);
        Tags tags = default;
        tags.Add(new Tag(1234));

        Result exported = Export(run, Create(new PrefabPart { Components = [tags] }), includesDefaults: false);

        Assert.Contains("the tag 1234 has no name", exported.Error, StringComparison.Ordinal);
    }

    [Fact]
    public void ThePartsUnderAPartAreItsChildren()
    {
        using TestRun run = new(Registration.Register);
        Prefab room = Create(
            new PrefabPart
            {
                Name = "Table",
                Children = [new PrefabPart { Name = "Leg" }, new PrefabPart { Name = "Top" }],
            }
        );

        Export(run, room, includesDefaults: false);

        AssertIsEntity(run, """{ "name": "Table", "children": [ { "name": "Leg" }, { "name": "Top" } ] }""");
    }

    [Fact]
    public void APlacedPrefabIsWrittenAsItsHandleWithoutItsParts()
    {
        using TestRun run = new(Registration.Register);
        AssetHandle<Prefab> lamp = run.WriteAsset<Prefab>(
            "Lamp.prefab",
            7,
            """{ "entities": [ { "name": "Bulb" } ] }"""
        );
        Prefab room = Create(
            new PrefabPart
            {
                Name = "Table",
                Placed = lamp,
                Children = [new PrefabPart { Name = "Bulb" }, new PrefabPart { Name = "Leg" }],
            }
        );

        Export(run, room, includesDefaults: false);

        AssertIsEntity(run, """{ "name": "Table", "prefab": { "id": 7 }, "children": [ { "name": "Leg" } ] }""");
    }

    [Fact]
    public void APlacedPrefabThatDoesNotLoadFailsTheExportWithThePartThatPlacesIt()
    {
        using TestRun run = new(Registration.Register);
        Prefab room = Create(new PrefabPart { Name = "Table", Placed = new AssetHandle<Prefab>(99) });

        Result exported = Export(run, room, includesDefaults: false);

        Assert.Contains("Table places a prefab that does not load", exported.Error, StringComparison.Ordinal);
    }

    private static Prefab Create(params ImmutableArray<PrefabPart> parts) => new() { Parts = parts };

    private static Result Export(TestRun run, Prefab prefab, bool includesDefaults) =>
        run.Wait(run.Get<Assets>().ExportAsync(prefab, File, includesDefaults, null, CancellationToken.None));

    // The one entity of the file that the export wrote.
    private static JsonNode? ReadEntity(TestRun run) =>
        JsonNode.Parse(run.Files.ReadBytes(File).Value)?["entities"]?.AsArray().Single();

    private static void AssertIsEntity(TestRun run, string expected) =>
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse(expected), ReadEntity(run)), ReadEntity(run)?.ToJsonString());
}
