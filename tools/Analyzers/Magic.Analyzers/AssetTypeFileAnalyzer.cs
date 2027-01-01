using System.Collections.Immutable;
using System.IO;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;

namespace Magic.Analyzers;

/// <summary>
/// MG0004: a component or a script is in a file with its own name.
/// </summary>
/// <remarks>
/// A component and a script are assets: the <c>.meta</c> of the file gives the id that a domain or a save names them
/// by, and the name of the file is the link from that id to the type. So a second component or script in the file, or
/// one with another name, has no id (GEMS.md).
/// </remarks>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class AssetTypeFileAnalyzer : DiagnosticAnalyzer
{
    public const string Id = "MG0004";

    public static readonly DiagnosticDescriptor Rule = new(
        Id,
        "A component or a script is in a file with its own name",
        "Put {0} in a file named {0}.cs: the name of the file links its .meta to the type",
        "Layout",
        DiagnosticSeverity.Warning,
        isEnabledByDefault: true,
        description: "The .meta of the file holds the id of the component or the script, and the file name is the "
            + "link to the type. A type in a file with another name has no id."
    );

    private static readonly ImmutableArray<string> _assetInterfaces =
    [
        "Magic.Ecs.IComponent",
        "Magic.Scripting.IScript",
    ];

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics => [Rule];

    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();
        context.RegisterSymbolAction(Analyze, SymbolKind.NamedType);
    }

    private static void Analyze(SymbolAnalysisContext context)
    {
        INamedTypeSymbol type = (INamedTypeSymbol)context.Symbol;
        // A type in another type is a part of that type, such as the fake of a test, and not an asset of its own.
        if (
            type.TypeKind is not (TypeKind.Struct or TypeKind.Class)
            || type.IsAbstract
            || type.ContainingType is not null
        )
            return;

        if (!type.AllInterfaces.Any(static one => _assetInterfaces.Contains(one.ToDisplayString())))
            return;

        bool isInItsFile = type.Locations.Any(location =>
            location.SourceTree is { } tree
            && Path.GetFileNameWithoutExtension(tree.FilePath).Equals(type.Name, StringComparison.Ordinal)
        );
        if (!isInItsFile)
            context.ReportDiagnostic(Diagnostic.Create(Rule, type.Locations[0], type.Name));
    }
}
