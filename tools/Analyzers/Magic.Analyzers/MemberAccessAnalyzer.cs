using System.Collections.Immutable;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;

namespace Magic.Analyzers;

/// <summary>
/// MG0005: a member of a type that is not public is not declared <c>internal</c>.
/// </summary>
/// <remarks>
/// The type already keeps the member in the assembly, so <c>internal</c> on the member says nothing. The member is
/// <c>public</c>, or narrower than its type (CODE_STANDARDS.md, Visibility).
/// </remarks>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class MemberAccessAnalyzer : DiagnosticAnalyzer
{
    public const string Id = "MG0005";

    public static readonly DiagnosticDescriptor Rule = new(
        Id,
        "A member of a type that is not public is not internal",
        "Make '{0}' public: its type already keeps it in the assembly",
        "Layout",
        DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        description: "A member of a type that is not public is public, or narrower than its type."
    );

    private static readonly ImmutableArray<SyntaxKind> _members =
    [
        SyntaxKind.FieldDeclaration,
        SyntaxKind.EventFieldDeclaration,
        SyntaxKind.EventDeclaration,
        SyntaxKind.ConstructorDeclaration,
        SyntaxKind.PropertyDeclaration,
        SyntaxKind.IndexerDeclaration,
        SyntaxKind.MethodDeclaration,
        SyntaxKind.OperatorDeclaration,
        SyntaxKind.ConversionOperatorDeclaration,
        SyntaxKind.ClassDeclaration,
        SyntaxKind.StructDeclaration,
        SyntaxKind.InterfaceDeclaration,
        SyntaxKind.RecordDeclaration,
        SyntaxKind.RecordStructDeclaration,
        SyntaxKind.EnumDeclaration,
        SyntaxKind.DelegateDeclaration,
    ];

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics => [Rule];

    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();
        context.RegisterSyntaxNodeAction(Analyze, _members);
    }

    private static void Analyze(SyntaxNodeAnalysisContext context)
    {
        MemberDeclarationSyntax member = (MemberDeclarationSyntax)context.Node;

        // Only "internal" alone: "protected internal" and "private protected" say more than the type does.
        SyntaxToken access = member.Modifiers.FirstOrDefault(modifier => modifier.IsKind(SyntaxKind.InternalKeyword));
        if (
            access == default
            || member.Modifiers.Any(modifier =>
                modifier.IsKind(SyntaxKind.ProtectedKeyword) || modifier.IsKind(SyntaxKind.PrivateKeyword)
            )
            || member.Parent is not TypeDeclarationSyntax owner
            || context.SemanticModel.GetDeclaredSymbol(owner, context.CancellationToken) is not { } type
            || IsPublic(type)
        )
        {
            return;
        }

        context.ReportDiagnostic(Diagnostic.Create(Rule, access.GetLocation(), GetName(member)));
    }

    // Whether code outside the assembly can name the type: it and each type around it are public or protected.
    private static bool IsPublic(INamedTypeSymbol type)
    {
        for (INamedTypeSymbol? at = type; at is not null; at = at.ContainingType)
        {
            if (
                at.DeclaredAccessibility
                is not (Accessibility.Public or Accessibility.Protected or Accessibility.ProtectedOrInternal)
            )
            {
                return false;
            }
        }

        return true;
    }

    private static string GetName(MemberDeclarationSyntax member) =>
        member switch
        {
            BaseFieldDeclarationSyntax field => field.Declaration.Variables[0].Identifier.ValueText,
            ConstructorDeclarationSyntax constructor => constructor.Identifier.ValueText,
            PropertyDeclarationSyntax property => property.Identifier.ValueText,
            EventDeclarationSyntax @event => @event.Identifier.ValueText,
            MethodDeclarationSyntax method => method.Identifier.ValueText,
            BaseTypeDeclarationSyntax nested => nested.Identifier.ValueText,
            DelegateDeclarationSyntax @delegate => @delegate.Identifier.ValueText,
            IndexerDeclarationSyntax => "this",
            _ => "operator",
        };
}
