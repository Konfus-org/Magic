using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using Magic.Development;
using Magic.Testing;
using Magic.Utils;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Xunit;

namespace Magic.Tests.Host.Development;

/// <summary>
/// The code of the gems and the project of one run: loaded from its files, and unloaded when the run ends.
/// </summary>
/// <remarks>
/// The code is compiled in the test and written to a file system in memory. The compiler reads the assemblies of the
/// framework from the disk, as it has no other source for them.
/// </remarks>
public sealed class AssembliesTests
{
    private const string CodePath = "Gems/Loaded/Loaded.dll";

    [Fact]
    public void LoadGivesTheCodeOfTheFileThatWasAdded()
    {
        MemoryFileSystem files = new();
        files.Write(CodePath, Compile("1.0.0"));
        using Assemblies assemblies = new(files);
        assemblies.Add(CodePath);

        Result<Assembly> loaded = assemblies.Load("Loaded");

        Assert.Equal("Loaded", loaded.Value?.GetName().Name);
    }

    [Fact]
    public void LoadGivesTheSameCodeForASecondCall()
    {
        MemoryFileSystem files = new();
        files.Write(CodePath, Compile("1.0.0"));
        using Assemblies assemblies = new(files);
        assemblies.Add(CodePath);
        Result<Assembly> first = assemblies.Load("Loaded");

        Result<Assembly> second = assemblies.Load("Loaded");

        Assert.Same(first.Value, second.Value);
    }

    [Fact]
    public void LoadFailsForAFileThatIsNotCode()
    {
        MemoryFileSystem files = new();
        files.Write(CodePath, "This is text.");
        using Assemblies assemblies = new(files);
        assemblies.Add(CodePath);

        Result<Assembly> loaded = assemblies.Load("Loaded");

        Assert.False(loaded.Ok);
    }

    [Fact]
    public void LoadFailsForAFileThatIsNotThere()
    {
        MemoryFileSystem files = new();
        using Assemblies assemblies = new(files);
        assemblies.Add(CodePath);

        Result<Assembly> loaded = assemblies.Load("Loaded");

        Assert.False(loaded.Ok);
    }

    [Fact]
    public void TheAssembliesOfTheNextRunLoadTheCodeThatChanged()
    {
        MemoryFileSystem files = new();
        files.Write(CodePath, Compile("1.0.0"));
        LoadThenEnd(files);
        files.Write(CodePath, Compile("2.0.0"));
        using Assemblies assemblies = new(files);
        assemblies.Add(CodePath);

        Result<Assembly> loaded = assemblies.Load("Loaded");

        Assert.Equal(2, loaded.Value?.GetName().Version?.Major);
    }

    [Fact]
    public void TheCodeIsUnloadedAfterTheAssembliesEnd()
    {
        MemoryFileSystem files = new();
        files.Write(CodePath, Compile("1.0.0"));

        WeakReference code = LoadThenEnd(files);

        // The runtime unloads code when a collection finds nothing that holds it, which can take more than one.
        for (int collection = 0; collection < 10 && code.IsAlive; collection++)
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
        }

        Assert.False(code.IsAlive);
    }

    // In a method of its own, so that this test holds nothing of the code after the call.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference LoadThenEnd(MemoryFileSystem files)
    {
        using Assemblies assemblies = new(files);
        assemblies.Add(CodePath);

        return new WeakReference(assemblies.Load("Loaded").Value);
    }

    private static byte[] Compile(string version)
    {
        string source = $$"""
            [assembly: System.Reflection.AssemblyVersion("{{version}}")]

            namespace Loaded
            {
                public sealed class Part { }
            }
            """;
        CSharpCompilation compilation = CSharpCompilation.Create(
            "Loaded",
            [CSharpSyntaxTree.ParseText(source)],
            ((string?)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES") ?? string.Empty)
                .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
                .Select(path => MetadataReference.CreateFromFile(path)),
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary)
        );
        using MemoryStream code = new();
        Microsoft.CodeAnalysis.Emit.EmitResult emitted = compilation.Emit(code);
        Assert.True(emitted.Success, string.Join('\n', emitted.Diagnostics));

        return code.ToArray();
    }
}
