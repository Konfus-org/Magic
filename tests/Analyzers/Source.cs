using System.Collections.Immutable;
using System.Globalization;
using System.Linq;
using System.Reflection.Metadata;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;

namespace Magic.Analyzers.Tests;

/// <summary>
/// Source text in memory, compiled against the core library that the test runs on.
/// </summary>
internal static class Source
{
    // They live as long as the process, as the memory that they read does.
    private static readonly ModuleMetadata _coreModule = ReadCoreModule();

    private static readonly AssemblyMetadata _coreAssembly = AssemblyMetadata.Create(_coreModule);

    /// <summary>
    /// The options of a compilation of source text that is no program.
    /// </summary>
    public static CSharpCompilationOptions Options { get; } =
        new(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable);

    /// <summary>
    /// The core library, read from the memory of the runtime, and not from the disk.
    /// </summary>
    public static MetadataReference CoreLibrary { get; } = _coreAssembly.GetReference();

    /// <summary>
    /// The messages of <paramref name="analyzer"/> on <paramref name="text"/>, in the order of the text.
    /// </summary>
    public static async Task<string[]> AnalyzeAsync(DiagnosticAnalyzer analyzer, string text, CancellationToken cancel)
    {
        CSharpCompilation compilation = CSharpCompilation.Create(
            "Source",
            [CSharpSyntaxTree.ParseText(text, cancellationToken: cancel)],
            [CoreLibrary],
            Options
        );
        ImmutableArray<Diagnostic> found = await AnalyzeAsync(analyzer, compilation, cancel).ConfigureAwait(false);

        return [.. found.Select(static diagnostic => diagnostic.GetMessage(CultureInfo.InvariantCulture))];
    }

    /// <summary>
    /// What <paramref name="analyzer"/> reports on <paramref name="compilation"/>, in the order of the text.
    /// </summary>
    public static async Task<ImmutableArray<Diagnostic>> AnalyzeAsync(
        DiagnosticAnalyzer analyzer,
        Compilation compilation,
        CancellationToken cancel
    )
    {
        // Text that does not compile would make a rule silent, and so a test of no report pass.
        Diagnostic? error = compilation
            .GetDiagnostics(cancel)
            .FirstOrDefault(static diagnostic => diagnostic.Severity == DiagnosticSeverity.Error);
        if (error is not null)
            throw new ArgumentException($"The source text does not compile: {error}", nameof(compilation));

        ImmutableArray<Diagnostic> found = await compilation
            .WithAnalyzers([analyzer])
            .GetAnalyzerDiagnosticsAsync(cancel)
            .ConfigureAwait(false);

        return [.. found.OrderBy(static diagnostic => diagnostic.Location.SourceSpan.Start)];
    }

    private static unsafe ModuleMetadata ReadCoreModule() =>
        typeof(object).Assembly.TryGetRawMetadata(out byte* metadata, out int length)
            ? ModuleMetadata.CreateFromMetadata((nint)metadata, length)
            : throw new InvalidOperationException("The runtime does not give the metadata of its core library.");
}
