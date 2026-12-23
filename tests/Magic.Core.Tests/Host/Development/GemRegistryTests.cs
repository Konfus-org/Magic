using System.Collections.Immutable;
using System.IO;
using System.Linq;
using Magic.Development;
using Magic.Files;
using Magic.Projects;
using Magic.Testing;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Xunit;

namespace Magic.Tests.Host.Development;

/// <summary>
/// The gems that a project lists: which of them are registered, and in which order they are made.
/// </summary>
/// <remarks>
/// Each gem is compiled in the test and written where Magic finds gems, in a file system in memory. The compiler
/// reads the assemblies of the framework from the disk, as it has no other source for them.
/// </remarks>
public sealed class GemRegistryTests
{
    [Fact]
    public void RegisterGivesTheListedGemsInTheListedOrder()
    {
        MemoryFileSystem files = new();
        WriteGem(files, new Source("First"));
        WriteGem(files, new Source("Second"));
        using Assemblies assemblies = new(files);

        List<RegisteredGem> gems = GemRegistry.Register(assemblies, files, ["Second", "First"], null);

        Assert.Equal(["Second", "First"], gems.ConvertAll(gem => gem.Name));
    }

    [Fact]
    public void RegisterGivesWhatTheRegistrationOfAGemProvides()
    {
        MemoryFileSystem files = new();
        WriteGem(files, new Source("Giver") { Register = "gem.Provides(static _ => new Part());" });
        using Assemblies assemblies = new(files);

        List<RegisteredGem> gems = GemRegistry.Register(assemblies, files, ["Giver"], null);

        Assert.Equal("Part", Assert.Single(gems[0].Given.Parts).Type.Name);
    }

    [Fact]
    public void RegisterPutsAGemAfterAGemThatItsCodeReferences()
    {
        MemoryFileSystem files = new();
        WriteBorrower(files, "Borrower", WriteGem(files, new Source("Lender")));
        using Assemblies assemblies = new(files);

        List<RegisteredGem> gems = GemRegistry.Register(assemblies, files, ["Borrower", "Lender"], null);

        Assert.Equal(["Lender", "Borrower"], gems.ConvertAll(gem => gem.Name));
    }

    [Fact]
    public void RegisterPutsAGemAfterAGemThatItsEntryNeeds()
    {
        MemoryFileSystem files = new();
        WriteGem(files, new Source("Needy") { Needs = ["Needed"] });
        WriteGem(files, new Source("Needed"));
        using Assemblies assemblies = new(files);

        List<RegisteredGem> gems = GemRegistry.Register(assemblies, files, ["Needy", "Needed"], null);

        Assert.Equal(["Needed", "Needy"], gems.ConvertAll(gem => gem.Name));
    }

    [Fact]
    public void RegisterLoadsAGemThatTheCodeOfAListedGemReferences()
    {
        MemoryFileSystem files = new();
        WriteBorrower(files, "Borrower", WriteGem(files, new Source("Lender")));
        using Assemblies assemblies = new(files);

        List<RegisteredGem> gems = GemRegistry.Register(assemblies, files, ["Borrower"], null);

        Assert.Equal(["Lender", "Borrower"], gems.ConvertAll(gem => gem.Name));
    }

    [Fact]
    public void RegisterLoadsAGemThatTheEntryOfAListedGemNeeds()
    {
        MemoryFileSystem files = new();
        WriteGem(files, new Source("Needy") { Needs = ["Needed"] });
        WriteGem(files, new Source("Needed"));
        using Assemblies assemblies = new(files);

        List<RegisteredGem> gems = GemRegistry.Register(assemblies, files, ["Needy"], null);

        Assert.Equal(["Needed", "Needy"], gems.ConvertAll(gem => gem.Name));
    }

    [Fact]
    public void RegisterGivesAGemTheTypesOfTheGemThatItsCodeReferences()
    {
        MemoryFileSystem files = new();
        byte[] lender = WriteGem(files, new Source("Lender") { Register = "gem.Provides(static _ => new Part());" });
        WriteBorrower(files, "Borrower", lender);
        using Assemblies assemblies = new(files);

        List<RegisteredGem> gems = GemRegistry.Register(assemblies, files, ["Lender", "Borrower"], null);

        // The part of the borrower takes the part of the lender from the services, by the type that it compiled with.
        Services services = new();
        ProvidedPart lent = gems[0].Given.Parts[0];
        services.Add(lent.Type, "Lender", lent.Make);
        Assert.NotNull(gems[1].Given.Parts[0].Make(services));
    }

    [Fact]
    public void RegisterLeavesOutAGemWhoseFileIsNotThere()
    {
        MemoryFileSystem files = new();
        WriteGem(files, new Source("Present"));
        using Assemblies assemblies = new(files);

        List<RegisteredGem> gems = GemRegistry.Register(assemblies, files, ["Missing", "Present"], null);

        Assert.Equal(["Present"], gems.ConvertAll(gem => gem.Name));
    }

    [Fact]
    public void RegisterGivesAGemThatIsListedTwoTimesOneTime()
    {
        MemoryFileSystem files = new();
        WriteGem(files, new Source("Twice"));
        using Assemblies assemblies = new(files);

        List<RegisteredGem> gems = GemRegistry.Register(assemblies, files, ["Twice", "Twice"], null);

        Assert.Single(gems);
    }

    [Fact]
    public void RegisterLeavesOutAGemWithNoEntry()
    {
        MemoryFileSystem files = new();
        WriteGem(files, new Source("Plain") { HasEntry = false });
        WriteGem(files, new Source("Present"));
        using Assemblies assemblies = new(files);

        List<RegisteredGem> gems = GemRegistry.Register(assemblies, files, ["Plain", "Present"], null);

        Assert.Equal(["Present"], gems.ConvertAll(gem => gem.Name));
    }

    [Fact]
    public void RegisterLeavesOutAGemWhoseRegistrationThrows()
    {
        MemoryFileSystem files = new();
        WriteGem(files, new Source("Broken") { Register = "throw new System.FormatException();" });
        WriteGem(files, new Source("Present"));
        using Assemblies assemblies = new(files);

        List<RegisteredGem> gems = GemRegistry.Register(assemblies, files, ["Broken", "Present"], null);

        Assert.Equal(["Present"], gems.ConvertAll(gem => gem.Name));
    }

    [Fact]
    public void RegisterLeavesOutAGemWhoseNeedIsNotBesideMagic()
    {
        MemoryFileSystem files = new();
        WriteGem(files, new Source("Needy") { Needs = ["Nowhere"] });
        WriteGem(files, new Source("Present"));
        using Assemblies assemblies = new(files);

        List<RegisteredGem> gems = GemRegistry.Register(assemblies, files, ["Needy", "Present"], null);

        Assert.Equal(["Present"], gems.ConvertAll(gem => gem.Name));
    }

    [Fact]
    public void RegisterLeavesOutTheGemsThatNeedEachOther()
    {
        MemoryFileSystem files = new();
        WriteGem(files, new Source("Chicken") { Needs = ["Egg"] });
        WriteGem(files, new Source("Egg") { Needs = ["Chicken"] });
        WriteGem(files, new Source("Present"));
        using Assemblies assemblies = new(files);

        List<RegisteredGem> gems = GemRegistry.Register(assemblies, files, ["Chicken", "Egg", "Present"], null);

        Assert.Equal(["Present"], gems.ConvertAll(gem => gem.Name));
    }

    [Theory]
    [InlineData("Versioned@1")]
    [InlineData("Versioned@1.2")]
    [InlineData("Versioned@1.2.3")]
    public void RegisterGivesAGemOfTheVersionThatTheProjectAsksFor(string listing)
    {
        MemoryFileSystem files = new();
        WriteGem(files, new Source("Versioned") { Version = "1.2.3" });
        using Assemblies assemblies = new(files);

        List<RegisteredGem> gems = GemRegistry.Register(assemblies, files, [listing], null);

        Assert.Single(gems);
    }

    [Theory]
    [InlineData("Versioned@2")]
    [InlineData("Versioned@1.3")]
    [InlineData("Versioned@1.2.4")]
    [InlineData("Versioned@new")]
    public void RegisterLeavesOutAGemOfAnotherVersionThanTheProjectAsksFor(string listing)
    {
        MemoryFileSystem files = new();
        WriteGem(files, new Source("Versioned") { Version = "1.2.3" });
        using Assemblies assemblies = new(files);

        List<RegisteredGem> gems = GemRegistry.Register(assemblies, files, [listing], null);

        Assert.Empty(gems);
    }

    [Fact]
    public void RegisterGivesTheResourcesFolderBesideAGem()
    {
        MemoryFileSystem files = new();
        WriteGem(files, new Source("Stocked"));
        string resources = IFileSystem.Combine(Folders.Gems, "Stocked", "Resources");
        files.CreateDirectory(resources);
        using Assemblies assemblies = new(files);

        List<RegisteredGem> gems = GemRegistry.Register(assemblies, files, ["Stocked"], null);

        Assert.Equal(resources, gems[0].Resources);
    }

    [Fact]
    public void RegisterGivesTheResourcesFolderThatTheEntryOfAGemNames()
    {
        MemoryFileSystem files = new();
        WriteGem(files, new Source("Stocked") { Resources = "Sources/Stocked/Resources" });
        files.CreateDirectory("Sources/Stocked/Resources");
        using Assemblies assemblies = new(files);

        List<RegisteredGem> gems = GemRegistry.Register(assemblies, files, ["Stocked"], null);

        Assert.Equal("Sources/Stocked/Resources", gems[0].Resources);
    }

    [Fact]
    public void RegisterPutsTheCodeOfTheProjectAfterTheListedGems()
    {
        MemoryFileSystem files = new();
        WriteGem(files, new Source("Listed"));
        string code = WriteProjectCode(files, new Source("Game"));
        using Assemblies assemblies = new(files);

        List<RegisteredGem> gems = GemRegistry.Register(assemblies, files, ["Listed"], code);

        Assert.Equal(["Listed", "Game"], gems.ConvertAll(gem => gem.Name));
    }

    [Fact]
    public void RegisterGivesTheCodeOfAProjectThatHasNoEntry()
    {
        MemoryFileSystem files = new();
        string code = WriteProjectCode(files, new Source("Game") { HasEntry = false });
        using Assemblies assemblies = new(files);

        List<RegisteredGem> gems = GemRegistry.Register(assemblies, files, [], code);

        Assert.Equal(["Game"], gems.ConvertAll(gem => gem.Name));
    }

    [Fact]
    public void RegisterLeavesOutTheCodeOfAProjectWithTheNameOfAListedGem()
    {
        MemoryFileSystem files = new();
        WriteGem(files, new Source("Game"));
        string code = WriteProjectCode(files, new Source("Game"));
        using Assemblies assemblies = new(files);

        List<RegisteredGem> gems = GemRegistry.Register(assemblies, files, ["Game"], code);

        Assert.Single(gems);
    }

    /// <summary>
    /// Compiles the gem and writes it where Magic finds gems. Gives the compiled code, for a gem that references it.
    /// </summary>
    private static byte[] WriteGem(MemoryFileSystem files, Source source, params ReadOnlySpan<byte[]> references)
    {
        byte[] code = source.Compile(references);
        files.Write(GemRegistry.GetPath(source.Name), code);

        return code;
    }

    /// <summary>
    /// Writes a gem whose part takes the part of the gem <c>Lender</c>, so its code references that gem.
    /// </summary>
    private static void WriteBorrower(MemoryFileSystem files, string name, byte[] lender) =>
        WriteGem(
            files,
            new Source(name)
            {
                Members = "public sealed class Holder(Lender.Part held) { public Lender.Part Held { get; } = held; }",
                Register = "gem.Provides(static services => new Holder(services.Get<Lender.Part>()));",
            },
            lender
        );

    /// <summary>
    /// Compiles the code of a project and writes it where the build of a project puts it. Gives its path.
    /// </summary>
    private static string WriteProjectCode(MemoryFileSystem files, Source source)
    {
        string path = IFileSystem.Combine(Folders.Projects, source.Name, source.Name + ".dll");
        files.Write(path, source.Compile());

        return path;
    }

    /// <summary>
    /// The source of a gem with the entry that the build writes, as a test compiles with no build.
    /// </summary>
    private sealed record Source(string Name)
    {
        // Read one time: the compiler keeps what it read of an assembly with its reference.
        private static readonly ImmutableArray<MetadataReference> _platform =
        [
            .. ((string?)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES") ?? string.Empty)
                .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
                .Select(path => MetadataReference.CreateFromFile(path)),
            MetadataReference.CreateFromFile(typeof(GemDescription).Assembly.Location),
        ];

        /// <summary>
        /// The statements of the registration.
        /// </summary>
        public string Register { get; init; } = string.Empty;

        /// <summary>
        /// More types of the gem, beside its <c>Part</c>.
        /// </summary>
        public string Members { get; init; } = string.Empty;

        /// <summary>
        /// The gems that the entry says the gem needs.
        /// </summary>
        public ImmutableArray<string> Needs { get; init; } = [];

        /// <summary>
        /// The folder of assets that the entry names.
        /// </summary>
        public string Resources { get; init; } = string.Empty;

        public string Version { get; init; } = "1.0.0";

        public bool HasEntry { get; init; } = true;

        public byte[] Compile(params ReadOnlySpan<byte[]> references)
        {
            string needs = string.Concat(Needs.Select(need => $", \"{need}\""));
            string entry = HasEntry
                ? $$"""
                    [assembly: {{Name}}.Entry]

                    namespace {{Name}}
                    {
                        internal sealed class EntryAttribute() : Magic.Projects.GemEntryAttribute("{{Resources}}"{{needs}})
                        {
                            public override void Register(Magic.Projects.GemDescription gem)
                            {
                                {{Register}}
                            }
                        }
                    }
                    """
                : string.Empty;
            string source = $$"""
                [assembly: System.Reflection.AssemblyVersion("{{Version}}")]
                {{entry}}

                namespace {{Name}}
                {
                    public sealed class Part { }

                    {{Members}}
                }
                """;
            List<MetadataReference> all = [.. _platform];
            foreach (byte[] reference in references)
            {
                all.Add(MetadataReference.CreateFromImage(reference));
            }

            CSharpCompilation compilation = CSharpCompilation.Create(
                Name,
                [CSharpSyntaxTree.ParseText(source)],
                all,
                new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary)
            );
            using MemoryStream code = new();
            Microsoft.CodeAnalysis.Emit.EmitResult emitted = compilation.Emit(code);
            Assert.True(emitted.Success, string.Join('\n', emitted.Diagnostics));

            return code.ToArray();
        }
    }
}
