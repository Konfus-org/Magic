using Magic.Media;
using Magic.Scripting;
using Magic.Testing;
using Magic.Utils;
using Xunit;

namespace Magic.CSharpScripting.Tests;

/// <summary>
/// A <c>.cs</c> file as a script asset: it makes copies of the class that has the name of the file.
/// </summary>
/// <remarks>
/// Each test has a run with this gem and a gem that declares the script class of the tests.
/// </remarks>
public sealed class ImporterTests
{
    [Fact]
    public void TheScriptOfAFileMakesTheClassWithTheNameOfTheFile()
    {
        using TestRun run = new(Registration.Register, gem => gem.Script<Spinner>());
        Script script = Load(run, "Spinner.cs");

        Result<IScript> made = script.Create();

        Assert.IsType<Spinner>(made.Value);
    }

    [Fact]
    public void TheScriptOfAFileMakesNothingWhenNoGemDeclaresItsClass()
    {
        using TestRun run = new(Registration.Register);
        Script script = Load(run, "Spinner.cs");

        Result<IScript> made = script.Create();

        Assert.False(made.Ok);
    }

    private static Script Load(TestRun run, string file)
    {
        AssetHandle<Script> handle = run.WriteAsset<Script>(file, 1, string.Empty);
        Result<Script> loaded = run.Wait(run.Get<Assets>().LoadAsync(handle, null, CancellationToken.None));

        return loaded.Value ?? throw new InvalidOperationException($"{file} did not load: {loaded.Error}");
    }

    /// <summary>
    /// A script that does nothing.
    /// </summary>
    private sealed class Spinner : IScript;
}
