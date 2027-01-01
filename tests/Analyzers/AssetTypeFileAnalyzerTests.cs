using System.Collections.Immutable;
using System.Globalization;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Xunit;

namespace Magic.Analyzers.Tests;

/// <summary>
/// MG0004: a component or a script is in a file with its own name.
/// </summary>
public sealed class AssetTypeFileAnalyzerTests
{
    private const string Interfaces = """
        namespace Magic.Ecs { public interface IComponent; }
        namespace Magic.Scripting { public interface IScript; public interface ISystem : IScript; }
        """;

    [Theory]
    [InlineData("struct Lamp : Magic.Ecs.IComponent;")]
    [InlineData("sealed class Lamp : Magic.Scripting.IScript;")]
    [InlineData("sealed class Lamp : Magic.Scripting.ISystem;")]
    public async Task AComponentOrAScriptInAFileWithAnotherNameIsReported(string text)
    {
        string[] messages = await AnalyzeAsync("Light.cs", text).ConfigureAwait(true);

        Assert.Equal(["Put Lamp in a file named Lamp.cs: the name of the file links its .meta to the type"], messages);
    }

    [Theory]
    [InlineData("struct Lamp : Magic.Ecs.IComponent;")]
    [InlineData("sealed class Lamp : Magic.Scripting.IScript;")]
    public async Task AComponentOrAScriptInAFileWithItsNameIsNotReported(string text)
    {
        string[] messages = await AnalyzeAsync("Folder/Lamp.cs", text).ConfigureAwait(true);

        Assert.Empty(messages);
    }

    [Fact]
    public async Task ASecondComponentInTheFileIsReported()
    {
        string[] messages = await AnalyzeAsync(
                "Lamp.cs",
                "struct Lamp : Magic.Ecs.IComponent; struct Wick : Magic.Ecs.IComponent;"
            )
            .ConfigureAwait(true);

        Assert.Equal(["Put Wick in a file named Wick.cs: the name of the file links its .meta to the type"], messages);
    }

    [Theory]
    [InlineData("enum LampKind { Oil } struct Lamp : Magic.Ecs.IComponent;")]
    [InlineData("abstract class Light : Magic.Scripting.IScript; sealed class Lamp : Light;")]
    [InlineData("struct Lamp : Magic.Ecs.IComponent; class Shelf { struct Wick : Magic.Ecs.IComponent; }")]
    public async Task AnotherTypeAnAbstractScriptAndATypeInATypeAreNotReported(string text)
    {
        string[] messages = await AnalyzeAsync("Lamp.cs", text).ConfigureAwait(true);

        Assert.Empty(messages);
    }

    // The messages of the rule on the text as the file at the path, with the interfaces of Magic in a file of their own.
    private static async Task<string[]> AnalyzeAsync(string path, string text)
    {
        CancellationToken cancel = TestContext.Current.CancellationToken;
        CSharpCompilation compilation = CSharpCompilation.Create(
            "Source",
            [
                CSharpSyntaxTree.ParseText(Interfaces, path: "Interfaces.cs", cancellationToken: cancel),
                CSharpSyntaxTree.ParseText(text, path: path, cancellationToken: cancel),
            ],
            [Source.CoreLibrary],
            Source.Options
        );
        ImmutableArray<Diagnostic> found = await Source
            .AnalyzeAsync(new AssetTypeFileAnalyzer(), compilation, cancel)
            .ConfigureAwait(false);

        return [.. found.Select(static diagnostic => diagnostic.GetMessage(CultureInfo.InvariantCulture))];
    }
}
