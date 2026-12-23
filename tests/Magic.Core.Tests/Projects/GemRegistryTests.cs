using System.Collections.Immutable;
using System.IO;
using System.Linq;
using Magic.Development;
using Magic.Files;
using Magic.Projects;
using Magic.Testing;
using Magic.Utils;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Xunit;

namespace Magic.Tests.Projects;

/// <summary>
/// A gem whose code references another gem, and a gem whose registration provides an interface.
/// </summary>
/// <remarks>
/// A gem that references another shares that gem's one copy of its types, loads after it, and brings it when the
/// project doesn't list it. Each gem is compiled here and written where Magic finds gems, in a file system in memory.
/// </remarks>
public sealed class GemRegistryTests
{
    // Each source holds the entry that the build writes for a gem, as these compile with no build.
    private const string LenderSource = """
        [assembly: Lender.Entry]

        namespace Lender;

        internal sealed class EntryAttribute() : Magic.Projects.GemEntryAttribute("")
        {
            public override void Register(Magic.Projects.GemDescription gem) => Registration.Register(gem);
        }

        public static class Registration
        {
            public static void Register(Magic.Projects.GemDescription gem) => gem.Provides(static _ => new Loan());
        }

        public sealed class Loan { }
        """;

    private const string BorrowerSource = """
        [assembly: Borrower.Entry]

        namespace Borrower;

        internal sealed class EntryAttribute() : Magic.Projects.GemEntryAttribute("")
        {
            public override void Register(Magic.Projects.GemDescription gem) => Registration.Register(gem);
        }

        public static class Registration
        {
            public static void Register(Magic.Projects.GemDescription gem) =>
                gem.Provides(static services => new Borrowing(services.Get<Lender.Loan>()));
        }

        public sealed class Borrowing(Lender.Loan loan)
        {
            public Lender.Loan Loan { get; } = loan;
        }
        """;

    private const string PartedSource = """
        [assembly: Parted.Entry]

        namespace Parted;

        internal sealed class EntryAttribute() : Magic.Projects.GemEntryAttribute("")
        {
            public override void Register(Magic.Projects.GemDescription gem) => Registration.Register(gem);
        }

        public static class Registration
        {
            public static void Register(Magic.Projects.GemDescription gem) =>
                gem.Provides<IGreeter>(static _ => new Greeter());
        }

        public interface IGreeter { }

        public sealed class Greeter : IGreeter { }
        """;

    [Fact]
    public async Task RegisterResolvesAReferencedGemToThatGemsOwnCopy()
    {
        MemoryFileSystem files = new();
        await CreateGemsAsync(files, "Lender", "Borrower").ConfigureAwait(true);

        using Assemblies assemblies = new(files);

        List<RegisteredGem> gems = GemRegistry.Register(assemblies, files, ["Lender", "Borrower"], null);
        Assert.Equal(2, gems.Count);

        // The loan that the lender provides is the type that the borrower's constructor takes. The registry loaded
        // each gem, so loading it again gives the same code.
        Type? lender = assemblies.Load("Lender").Value?.GetType("Lender.Loan");
        Type? borrower = assemblies.Load("Borrower").Value?.GetType("Borrower.Borrowing");
        Assert.NotNull(lender);
        Assert.NotNull(borrower);
        Assert.Same(lender, borrower.GetConstructors()[0].GetParameters()[0].ParameterType);
    }

    [Fact]
    public async Task RegisterPutsAGemAfterTheGemsItReferences()
    {
        MemoryFileSystem files = new();
        await CreateGemsAsync(files, "Lender", "Borrower").ConfigureAwait(true);

        using Assemblies assemblies = new(files);

        List<RegisteredGem> gems = GemRegistry.Register(assemblies, files, ["Borrower", "Lender"], null);

        Assert.Equal(["Lender", "Borrower"], gems.ConvertAll(gem => gem.Name));
    }

    [Fact]
    public async Task RegisterLoadsTheGemThatAListedGemReferences()
    {
        MemoryFileSystem files = new();
        await CreateGemsAsync(files, "Absent", "Orphan").ConfigureAwait(true);

        using Assemblies assemblies = new(files);

        List<RegisteredGem> gems = GemRegistry.Register(assemblies, files, ["Orphan"], null);

        Assert.Equal(["Absent", "Orphan"], gems.ConvertAll(gem => gem.Name));
    }

    [Fact]
    public async Task RegisterProvidesAnInterfaceByThePartThatImplementsIt()
    {
        MemoryFileSystem files = new();
        await WriteGemAsync(files, "Parted", Compile("Parted", PartedSource, [])).ConfigureAwait(true);

        using Assemblies assemblies = new(files);

        RegisteredGem gem = Assert.Single(GemRegistry.Register(assemblies, files, ["Parted"], null));

        ProvidedPart provided = Assert.Single(gem.Given.Parts);
        Assert.Equal("IGreeter", provided.Type.Name);
        Assert.Equal("Greeter", provided.Make(new Services()).GetType().Name);
    }

    /// <summary>
    /// Compiles the lender gem as <paramref name="lender"/> and the borrower, which references it, as
    /// <paramref name="borrower"/>, each alone in its folder under <c>Gems/</c>.
    /// </summary>
    private static async Task CreateGemsAsync(IFileSystem files, string lender, string borrower)
    {
        byte[] lent = Compile(lender, LenderSource.Replace("Lender", lender, StringComparison.Ordinal), []);
        string borrowed = BorrowerSource
            .Replace("Lender", lender, StringComparison.Ordinal)
            .Replace("Borrower", borrower, StringComparison.Ordinal);
        byte[] borrowing = Compile(borrower, borrowed, [MetadataReference.CreateFromImage(lent)]);

        await WriteGemAsync(files, lender, lent).ConfigureAwait(false);
        await WriteGemAsync(files, borrower, borrowing).ConfigureAwait(false);
    }

    /// <summary>
    /// Compiles <paramref name="source"/> as the library <paramref name="name"/> against the framework, Core and
    /// <paramref name="references"/>.
    /// </summary>
    private static byte[] Compile(string name, string source, ImmutableArray<MetadataReference> references)
    {
        string trusted = (string?)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES") ?? string.Empty;
        IEnumerable<MetadataReference> framework = trusted
            .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
            .Select(path => MetadataReference.CreateFromFile(path));
        CSharpCompilation compilation = CSharpCompilation.Create(
            name,
            [CSharpSyntaxTree.ParseText(source)],
            [.. framework, MetadataReference.CreateFromFile(typeof(GemDescription).Assembly.Location), .. references],
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary)
        );

        using MemoryStream image = new();
        Microsoft.CodeAnalysis.Emit.EmitResult emitted = compilation.Emit(image);
        Assert.True(emitted.Success, string.Join('\n', emitted.Diagnostics));

        return image.ToArray();
    }

    private static async Task WriteGemAsync(IFileSystem files, string name, byte[] image)
    {
        string folder = IFileSystem.Combine(Folders.Gems, name);
        Assert.True(files.CreateDirectory(folder).Ok);
        Result written = await files
            .WriteAsync(IFileSystem.Combine(folder, name + ".dll"), image, TestContext.Current.CancellationToken)
            .ConfigureAwait(false);
        Assert.True(written.Ok, written.Error);
    }
}
