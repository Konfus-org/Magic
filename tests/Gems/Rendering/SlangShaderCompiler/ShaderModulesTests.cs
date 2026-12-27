using System.Collections.Immutable;
using System.Linq;
using Magic.Events;
using Magic.Media;
using Magic.Testing;
using Magic.Utils;
using Xunit;

namespace Magic.SlangShaderCompiler.Tests;

/// <summary>
/// The modules of a shader: its own and each that it imports, in the order that the compiler loads them.
/// </summary>
public sealed class ShaderModulesTests
{
    [Fact]
    public void AnImportComesBeforeTheModuleThatImportsIt()
    {
        using TestRun run = CreateRun(("Paint", "import Tests.Light;"), ("Light", "import Tests.Math;"), ("Math", ""));

        Result<ImmutableArray<SlangModule>> modules = Load(run, "Tests/Paint.slang");

        Assert.Equal(["Tests/Math", "Tests/Light", "Tests/Paint"], GetNames(modules));
    }

    [Fact]
    public void AModuleThatTwoImportIsThereOneTime()
    {
        using TestRun run = CreateRun(
            ("Paint", "import Tests.Light;\nimport Tests.Fog;"),
            ("Light", "import Tests.Math;"),
            ("Fog", "import Tests.Math;"),
            ("Math", "")
        );

        Result<ImmutableArray<SlangModule>> modules = Load(run, "Tests/Paint.slang");

        Assert.Equal(["Tests/Math", "Tests/Light", "Tests/Fog", "Tests/Paint"], GetNames(modules));
    }

    [Fact]
    public void ModulesThatImportEachOtherFail()
    {
        using TestRun run = CreateRun(("Paint", "import Tests.Light;"), ("Light", "import Tests.Paint;"));

        Result<ImmutableArray<SlangModule>> modules = Load(run, "Tests/Paint.slang");

        Assert.StartsWith("Tests/Light.slang imports Tests/Paint.slang: ", modules.Error, StringComparison.Ordinal);
        Assert.Contains("depends on itself", modules.Error, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("__exported import Tests.Light;")]
    [InlineData("  import   Tests.Light ;")]
    [InlineData("module Paint;\nimport Tests.Light;")]
    public void EachFormOfAnImportIsFound(string text)
    {
        using TestRun run = CreateRun(("Paint", text), ("Light", ""));

        Result<ImmutableArray<SlangModule>> modules = Load(run, "Tests/Paint.slang");

        Assert.Equal(["Tests/Light", "Tests/Paint"], GetNames(modules));
    }

    [Fact]
    public void AnImportInACommentIsNoImport()
    {
        using TestRun run = CreateRun(("Paint", "// import Tests.Light;"), ("Light", ""));

        Result<ImmutableArray<SlangModule>> modules = Load(run, "Tests/Paint.slang");

        Assert.Equal(["Tests/Paint"], GetNames(modules));
    }

    [Fact]
    public void AMissingImportNamesTheModuleThatImportsIt()
    {
        using TestRun run = CreateRun(("Paint", "import Tests.Light;"));

        Result<ImmutableArray<SlangModule>> modules = Load(run, "Tests/Paint.slang");

        Assert.Equal("Tests/Paint.slang imports Tests/Light.slang: there is no Tests/Light.slang.", modules.Error);
    }

    [Fact]
    public void AnEditOfAnImportIsReadAgain()
    {
        using TestRun run = CreateRun(("Paint", "import Tests.Light;"), ("Light", "int a;"));
        ShaderModules modules = new(run.Get<Assets>());
        run.Wait(modules.LoadAsync(["Tests/Paint.slang"], TestContext.Current.CancellationToken));
        run.WriteAsset<Shader>("Light.slang", 2, "int b;");

        Result<ImmutableArray<SlangModule>> read = run.Wait(
            modules.LoadAsync(["Tests/Paint.slang"], TestContext.Current.CancellationToken)
        );

        Assert.Equal("int b;", read.Value[0].Source);
    }

    [Fact]
    public void AnEditOfAModuleTellsOfTheChangeOfEachShaderAboveIt()
    {
        using TestRun run = CreateRun(("Paint", "import Tests.Light;"), ("Light", "import Tests.Math;"), ("Math", ""));
        Load(run, "Tests/Paint.slang");
        run.CreateNextFrame();

        run.WriteAsset<Shader>("Math.slang", 3, "int b;");

        Assert.Equal([1UL, 2, 3], GetChanged(run));
    }

    [Theory]
    [InlineData("Light.slang")]
    [InlineData("Shaders/Light.slang")]
    public void AMissingModuleThatIsAddedTellsOfTheChangeOfItsImporter(string added)
    {
        using TestRun run = CreateRun(("Paint", "import Tests.Light;"));
        Load(run, "Tests/Paint.slang");
        run.CreateNextFrame();

        run.WriteAsset<Shader>(added, 2, "int a;");

        Assert.Equal([1UL, 2], GetChanged(run));
    }

    [Theory]
    [InlineData("Light.slang")]
    [InlineData("Shaders/Light.slang")]
    public void AMissingModuleThatIsAddedIsFoundByTheNextLoad(string added)
    {
        using TestRun run = CreateRun(("Paint", "import Tests.Light;"));
        ShaderModules modules = new(run.Get<Assets>());
        run.Wait(modules.LoadAsync(["Tests/Paint.slang"], TestContext.Current.CancellationToken));
        run.WriteAsset<Shader>(added, 2, "int a;");

        Result<ImmutableArray<SlangModule>> read = run.Wait(
            modules.LoadAsync(["Tests/Paint.slang"], TestContext.Current.CancellationToken)
        );

        Assert.Equal(["Tests/Light", "Tests/Paint"], GetNames(read));
    }

    // A run whose project has the shaders, with their ids from 1 on.
    private static TestRun CreateRun(params ReadOnlySpan<(string Name, string Text)> shaders)
    {
        TestRun run = new();
        for (int i = 0; i < shaders.Length; i++)
        {
            run.WriteAsset<Shader>($"{shaders[i].Name}.slang", (ulong)i + 1, shaders[i].Text);
        }

        return run;
    }

    private static Result<ImmutableArray<SlangModule>> Load(TestRun run, string root) =>
        run.Wait(new ShaderModules(run.Get<Assets>()).LoadAsync([root], TestContext.Current.CancellationToken));

    // The ids of the assets that changed since the last frame, in their order.
    private static IEnumerable<ulong> GetChanged(TestRun run) =>
        run.CreateNextFrame().Events.Get<AssetChanged>().ToArray().Select(static changed => changed.Id).Order();

    private static IEnumerable<string> GetNames(Result<ImmutableArray<SlangModule>> modules) =>
        modules.Value.Select(static module => module.Name);
}
