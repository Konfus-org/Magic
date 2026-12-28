using System.Collections.Immutable;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CodeActions;
using Microsoft.CodeAnalysis.CodeFixes;
using Microsoft.CodeAnalysis.Text;
using Xunit;

namespace Magic.Analyzers.Tests;

/// <summary>
/// The fix of MG0001, which puts the members of a type in order.
/// </summary>
public sealed class MemberOrderCodeFixTests
{
    [Fact]
    public Task TheMembersGoInOrder() =>
        AssertFixesAsync(
            "class C\n{\n    void B() { }\n\n    int _c;\n}\n",
            "class C\n{\n    int _c;\n\n    void B() { }\n}\n"
        );

    [Fact]
    public Task MembersOfOneKindKeepTheirOrder() =>
        AssertFixesAsync(
            "class C\n{\n    void B() { }\n\n    void A() { }\n\n    int _c;\n}\n",
            "class C\n{\n    int _c;\n\n    void B() { }\n\n    void A() { }\n}\n"
        );

    [Fact]
    public Task AMemberKeepsItsComment() =>
        AssertFixesAsync(
            "class C\n{\n    // Reads.\n    void A() { }\n\n    // The count.\n    int _c;\n}\n",
            "class C\n{\n    // The count.\n    int _c;\n\n    // Reads.\n    void A() { }\n}\n"
        );

    [Fact]
    public Task AMemberKeepsItsAttribute() =>
        AssertFixesAsync(
            "class C\n{\n    void A() { }\n\n    [System.Obsolete]\n    int _c;\n}\n",
            "class C\n{\n    [System.Obsolete]\n    int _c;\n\n    void A() { }\n}\n"
        );

    [Fact]
    public Task OneBlankLineIsBetweenTheMembers() =>
        AssertFixesAsync(
            "class C\n{\n    void A() { }\n    int _b;\n\n\n    int _c;\n}\n",
            "class C\n{\n    int _b;\n\n    int _c;\n\n    void A() { }\n}\n"
        );

    [Fact]
    public Task TheLinesEndAsTheyDoInTheFile() =>
        AssertFixesAsync(
            "class C\r\n{\r\n    void A() { }\r\n    int _b;\r\n}\r\n",
            "class C\r\n{\r\n    int _b;\r\n\r\n    void A() { }\r\n}\r\n"
        );

    private static async Task AssertFixesAsync(string text, string expected)
    {
        string changed = await FixAsync(text, TestContext.Current.CancellationToken).ConfigureAwait(true);

        Assert.Equal(expected, changed);
    }

    // The text after the one fix of the one report on it.
    private static async Task<string> FixAsync(string text, CancellationToken cancel)
    {
        using AdhocWorkspace workspace = new();
        Document document = workspace
            .AddProject(
                ProjectInfo.Create(
                    ProjectId.CreateNewId(),
                    VersionStamp.Default,
                    "Source",
                    "Source",
                    LanguageNames.CSharp,
                    compilationOptions: Source.Options,
                    metadataReferences: [Source.CoreLibrary]
                )
            )
            .AddDocument("Source.cs", SourceText.From(text));
        Compilation compilation =
            await document.Project.GetCompilationAsync(cancel).ConfigureAwait(false)
            ?? throw new InvalidOperationException("The project does not compile.");
        ImmutableArray<Diagnostic> found = await Source
            .AnalyzeAsync(new MemberOrderAnalyzer(), compilation, cancel)
            .ConfigureAwait(false);
        List<CodeAction> actions = [];
        await new MemberOrderCodeFix()
            .RegisterCodeFixesAsync(
                new CodeFixContext(document, found.Single(), (action, _) => actions.Add(action), cancel)
            )
            .ConfigureAwait(false);
        ImmutableArray<CodeActionOperation> operations = await actions
            .Single()
            .GetOperationsAsync(cancel)
            .ConfigureAwait(false);
        Document changed =
            operations.OfType<ApplyChangesOperation>().Single().ChangedSolution.GetDocument(document.Id)
            ?? throw new InvalidOperationException("The fix took the document away.");

        return (await changed.GetTextAsync(cancel).ConfigureAwait(false)).ToString();
    }
}
