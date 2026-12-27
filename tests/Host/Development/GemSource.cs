using System.Collections.Immutable;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Reflection.Metadata;
using Magic.Development;
using Magic.Gem;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Emit;

namespace Magic.Host.Tests.Development;

/// <summary>
/// The source of a small gem with a public class <c>Part</c>, compiled in memory with the entry that the build writes.
/// </summary>
/// <param name="Name">The name of the gem, of its assembly and of its namespace.</param>
internal sealed record GemSource(string Name)
{
    // They live as long as the process, as the memory that they read does.
    private static readonly ImmutableArray<ModuleMetadata> _modules =
    [
        ReadModule(typeof(object).Assembly),
        ReadModule(Assembly.Load("System.Runtime")),
        ReadModule(typeof(GemDescription).Assembly),
    ];

    private static readonly ImmutableArray<AssemblyMetadata> _assemblies =
    [
        .. _modules.Select(AssemblyMetadata.Create),
    ];

    /// <summary>
    /// The dependencies of code that has none.
    /// </summary>
    public static CodeDependencies NoDependencies { get; } = new(static _ => null, static _ => null);

    /// <summary>
    /// What a <c>Part</c> of the gem gives as its text.
    /// </summary>
    public string PartText { get; init; } = "\"\"";

    /// <summary>
    /// The statements of the registration.
    /// </summary>
    public string Register { get; init; } = "gem.Provides(static _ => new Part());";

    /// <summary>
    /// Whether the build found a registration and wrote the entry.
    /// </summary>
    public bool HasEntry { get; init; } = true;

    /// <summary>
    /// The gems that the entry says the gem needs.
    /// </summary>
    public ImmutableArray<string> Needs { get; init; } = [];

    /// <summary>
    /// The folder of assets that the entry names; empty for none.
    /// </summary>
    public string Resources { get; init; } = string.Empty;

    public string Version { get; init; } = "1.0.0";

    /// <summary>
    /// Compiles the gem against Core and the compiled gems of <paramref name="references"/>.
    /// </summary>
    public byte[] Compile(params ReadOnlySpan<byte[]> references)
    {
        string needs = string.Concat(Needs.Select(static need => $", \"{need}\""));
        string entry = HasEntry
            ? $$"""
                [assembly: {{Name}}.Entry]

                namespace {{Name}}
                {
                    internal sealed class EntryAttribute() : Magic.Gem.GemEntryAttribute("{{Resources}}"{{needs}})
                    {
                        public override void Register(Magic.Gem.GemDescription gem)
                        {
                            {{Register}}
                        }
                    }
                }
                """
            : string.Empty;
        string text = $$"""
            [assembly: System.Reflection.AssemblyVersion("{{Version}}")]
            {{entry}}

            namespace {{Name}}
            {
                public sealed class Part
                {
                    public override string ToString() => {{PartText}};
                }
            }
            """;
        List<MetadataReference> all = [.. _assemblies.Select(static assembly => assembly.GetReference())];
        foreach (byte[] reference in references)
        {
            all.Add(MetadataReference.CreateFromImage(reference));
        }

        CSharpCompilation compilation = CSharpCompilation.Create(
            Name,
            [CSharpSyntaxTree.ParseText(text)],
            all,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary)
        );
        using MemoryStream code = new();
        EmitResult emitted = compilation.Emit(code);

        return emitted.Success
            ? code.ToArray()
            : throw new InvalidOperationException(
                $"The source text does not compile: {string.Join('\n', emitted.Diagnostics)}"
            );
    }

    // Reads the metadata from the memory of the runtime, and not from the disk.
    private static unsafe ModuleMetadata ReadModule(Assembly loaded) =>
        loaded.TryGetRawMetadata(out byte* metadata, out int length)
            ? ModuleMetadata.CreateFromMetadata((nint)metadata, length)
            : throw new InvalidOperationException($"The runtime does not give the metadata of {loaded}.");
}
