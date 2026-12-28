using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.Loader;
using Magic.Development;
using Magic.Gem;
using Magic.Testing;
using Magic.Utils;
using Xunit;
using Log = Magic.Debugging.Log;

namespace Magic.Host.Tests.Development;

/// <summary>
/// The code of one gem: loaded from its file, and unloaded when the run ends, so that the next run loads what a build
/// changed.
/// </summary>
public sealed class CodeLoadContextTests
{
    private const string LampPath = "Magic/Gems/Lamp/Lamp.dll";

    [Fact]
    public void TheNextRunGetsTheCodeOfTheChangedFile()
    {
        MemoryFileSystem files = new();
        files.WriteBytes(LampPath, new GemSource("Lamp") { Version = "1.0.0" }.Compile());
        LoadThenUnload(files);
        files.WriteBytes(LampPath, new GemSource("Lamp") { Version = "2.0.0" }.Compile());

        Result<Assembly> loaded = CreateContext(files).LoadCode();

        Assert.Equal(new Version(2, 0, 0, 0), loaded.Value?.GetName().Version);
    }

    [Fact]
    public void ARunKeepsItsCodeWhenABuildChangesTheFile()
    {
        MemoryFileSystem files = new();
        files.WriteBytes(LampPath, new GemSource("Lamp") { Version = "1.0.0" }.Compile());
        CodeLoadContext context = CreateContext(files);
        context.LoadCode();
        files.WriteBytes(LampPath, new GemSource("Lamp") { Version = "2.0.0" }.Compile());

        Result<Assembly> loaded = context.LoadCode();

        Assert.Equal(new Version(1, 0, 0, 0), loaded.Value?.GetName().Version);
    }

    [Fact]
    public void NothingHoldsTheCodeAfterItUnloads()
    {
        MemoryFileSystem files = new();
        files.WriteBytes(LampPath, new GemSource("Lamp").Compile());

        WeakReference code = LoadThenUnload(files);

        Assert.True(Collected.IsGone(code));
    }

    [Theory]
    [InlineData(0, "empty")]
    [InlineData(0.1, "format")]
    [InlineData(0.5, "format")]
    [InlineData(0.9, "format")]
    public void AHalfWrittenFileIsAFailureWithTheReason(double part, string reason)
    {
        MemoryFileSystem files = new();
        byte[] code = new GemSource("Lamp").Compile();
        files.WriteBytes(LampPath, code[..(int)(code.Length * part)]);

        Result<Assembly> loaded = CreateContext(files).LoadCode();

        Assert.Contains(reason, loaded.Error, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void AFileThatIsGoneIsAFailureWithItsPath()
    {
        Result<Assembly> loaded = CreateContext(new MemoryFileSystem()).LoadCode();

        Assert.Contains(LampPath, loaded.Error, StringComparison.Ordinal);
    }

    [Fact]
    public void ADependencyLoadsFromThePathOfTheDependencyFile()
    {
        MemoryFileSystem files = new();
        files.WriteBytes(LampPath, new GemSource("Lamp").Compile());
        files.WriteBytes("Magic/Gems/Lamp/Packages/Bulb.dll", new GemSource("Bulb") { Version = "3.0.0" }.Compile());
        CodeLoadContext context = CreateContext(
            files,
            static _ => new(static name => $"Magic/Gems/Lamp/Packages/{name.Name}.dll", static _ => null)
        );
        context.LoadCode();

        Assembly loaded = context.LoadFromAssemblyName(new AssemblyName("Bulb"));

        Assert.Equal(new Version(3, 0, 0, 0), loaded.GetName().Version);
    }

    [Fact]
    public void AnAssemblyThatMagicCarriesComesFromMagic()
    {
        AssemblyName core = typeof(GemDescription).Assembly.GetName();
        CodeLoadContext context = CreateContextWithItsOwnCopy(core);

        Assembly loaded = context.LoadFromAssemblyName(core);

        Assert.Same(typeof(GemDescription).Assembly, loaded);
    }

    [Fact]
    public void ANewerVersionThanMagicCarriesComesFromTheFolderOfTheGem()
    {
        AssemblyName newer = new("Magic.Core") { Version = new Version(99, 0, 0, 0) };
        CodeLoadContext context = CreateContextWithItsOwnCopy(newer);

        Assembly loaded = context.LoadFromAssemblyName(newer);

        Assert.Equal(new Version(99, 0, 0, 0), loaded.GetName().Version);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(0.1)]
    [InlineData(0.5)]
    public void ADamagedAssemblyOfMagicLeavesTheGemItsOwnCopy(double part)
    {
        byte[] bulb = new GemSource("Bulb") { HasEntry = false }.Compile();
        CodeLoadContext context = CreateContextBesideADamagedBulb(bulb[..(int)(bulb.Length * part)], new Lines());

        Assembly loaded = context.LoadFromAssemblyName(new AssemblyName("Bulb"));

        Assert.Same(context, AssemblyLoadContext.GetLoadContext(loaded));
    }

    [Fact]
    public void ADamagedAssemblyOfMagicIsLoggedWithItsPath()
    {
        Lines lines = new();
        CodeLoadContext context = CreateContextBesideADamagedBulb([1, 2, 3], lines);

        context.LoadFromAssemblyName(new AssemblyName("Bulb"));

        Assert.Contains("Magic/Bulb.dll", Assert.Single(lines.Errors), StringComparison.Ordinal);
    }

    // As one run does. In a method of its own, so that the test holds nothing of the code after the call.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference LoadThenUnload(MemoryFileSystem files)
    {
        CodeLoadContext context = CreateContext(files);
        WeakReference code = new(context.LoadCode().Value);
        context.Unload();

        return code;
    }

    // The code of the gem is loaded. The gem has a copy of the assembly of Core, of the version of copy, and Magic
    // carries the version that runs.
    private static CodeLoadContext CreateContextWithItsOwnCopy(AssemblyName copy)
    {
        MemoryFileSystem files = new();
        files.WriteBytes(LampPath, new GemSource("Lamp").Compile());
        files.WriteBytes("Magic/Magic.Core.dll", CompileCore(typeof(GemDescription).Assembly.GetName()));
        files.WriteBytes("Magic/Gems/Lamp/Magic.Core.dll", CompileCore(copy));

        CodeLoadContext context = CreateContext(
            files,
            static _ => new(static name => $"Magic/Gems/Lamp/{name.Name}.dll", static _ => null)
        );
        context.LoadCode();

        return context;
    }

    // The code of the gem is loaded. The gem has a good copy of the assembly Bulb, and that of Magic holds damaged.
    private static CodeLoadContext CreateContextBesideADamagedBulb(byte[] damaged, Lines lines)
    {
        MemoryFileSystem files = new();
        files.WriteBytes(LampPath, new GemSource("Lamp").Compile());
        files.WriteBytes("Magic/Bulb.dll", damaged);
        files.WriteBytes("Magic/Gems/Lamp/Bulb.dll", new GemSource("Bulb") { HasEntry = false }.Compile());
        Log log = new(new FakeTime());
        log.Register(lines);
        CodeLoadContext context = CreateContext(
            files,
            static _ => new(static name => $"Magic/Gems/Lamp/{name.Name}.dll", static _ => null),
            log
        );
        context.LoadCode();

        return context;
    }

    private static byte[] CompileCore(AssemblyName core) =>
        new GemSource("Magic.Core") { HasEntry = false, Version = $"{core.Version}" }.Compile();

    private static CodeLoadContext CreateContext(
        MemoryFileSystem files,
        Func<string, CodeDependencies>? readDependencies = null,
        Log? log = null
    ) =>
        new(
            LampPath,
            files,
            TestFolders.Create(),
            new NativeLibraries(),
            new NativePlatform("linux-x64", ".so"),
            readDependencies ?? (static _ => GemSource.NoDependencies),
            new Dictionary<string, CodeLoadContext>(),
            log ?? new Log(new FakeTime())
        );
}
