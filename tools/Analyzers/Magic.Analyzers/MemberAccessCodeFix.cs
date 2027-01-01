using System.Collections.Immutable;
using System.Composition;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CodeActions;
using Microsoft.CodeAnalysis.CodeFixes;
using Microsoft.CodeAnalysis.CSharp;

namespace Magic.Analyzers;

/// <summary>
/// The fix for <see cref="MemberAccessAnalyzer"/>: writes <c>public</c> in place of <c>internal</c>.
/// </summary>
[ExportCodeFixProvider(LanguageNames.CSharp, Name = nameof(MemberAccessCodeFix))]
[Shared]
public sealed class MemberAccessCodeFix : CodeFixProvider
{
    public override ImmutableArray<string> FixableDiagnosticIds => [MemberAccessAnalyzer.Id];

    public override FixAllProvider GetFixAllProvider() => WellKnownFixAllProviders.BatchFixer;

    public override async Task RegisterCodeFixesAsync(CodeFixContext context)
    {
        SyntaxNode? root = await context.Document.GetSyntaxRootAsync(context.CancellationToken).ConfigureAwait(false);
        if (root is null)
            return;

        SyntaxToken access = root.FindToken(context.Span.Start);
        if (!access.IsKind(SyntaxKind.InternalKeyword))
            return;

        SyntaxToken made = SyntaxFactory.Token(access.LeadingTrivia, SyntaxKind.PublicKeyword, access.TrailingTrivia);
        context.RegisterCodeFix(
            CodeAction.Create(
                "Make the member public",
                _ => Task.FromResult(context.Document.WithSyntaxRoot(root.ReplaceToken(access, made))),
                equivalenceKey: MemberAccessAnalyzer.Id
            ),
            context.Diagnostics
        );
    }
}
