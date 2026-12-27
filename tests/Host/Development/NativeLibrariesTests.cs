using Magic.Development;
using Xunit;

namespace Magic.Host.Tests.Development;

/// <summary>
/// The native libraries that the code of the gems shares.
/// </summary>
public sealed class NativeLibrariesTests
{
    [Fact]
    public void ASecondGemGetsTheLibraryThatTheFirstLoaded()
    {
        NativeLibraries libraries = new();
        libraries.GetOrLoad("sdl", static _ => "First/sdl", static (_, _) => 5);

        nint second = libraries.GetOrLoad("sdl", static _ => "Second/sdl", static (_, _) => 6);

        Assert.Equal(5, second);
    }

    [Fact]
    public void ALibraryLoadsFromThePathOfItsName()
    {
        List<(string Name, string Path)> loaded = [];
        NativeLibraries libraries = new();

        libraries.GetOrLoad(
            "sdl",
            static name => $"Gems/{name}.so",
            (name, path) =>
            {
                loaded.Add((name, path));

                return 5;
            }
        );

        Assert.Equal([("sdl", "Gems/sdl.so")], loaded);
    }

    [Fact]
    public void AnotherNameIsAnotherLibrary()
    {
        NativeLibraries libraries = new();
        libraries.GetOrLoad("sdl", static _ => "Gems/sdl", static (_, _) => 5);

        nint other = libraries.GetOrLoad("slang", static _ => "Gems/slang", static (_, _) => 6);

        Assert.Equal(6, other);
    }

    [Fact]
    public void ALibraryWithNoPathIsNotLoaded()
    {
        NativeLibraries libraries = new();

        nint library = libraries.GetOrLoad("sdl", static _ => null, static (_, _) => 5);

        Assert.Equal(0, library);
    }

    [Fact]
    public void AGemThatCarriesTheLibraryLoadsItAfterOneThatDoesNot()
    {
        NativeLibraries libraries = new();
        libraries.GetOrLoad("sdl", static _ => null, static (_, _) => 5);

        nint library = libraries.GetOrLoad("sdl", static _ => "Gems/sdl", static (_, _) => 6);

        Assert.Equal(6, library);
    }

    [Fact]
    public void ALoadThatThrewIsTriedAgain()
    {
        NativeLibraries libraries = new();
        Assert.Throws<DllNotFoundException>(() =>
            libraries.GetOrLoad("sdl", static _ => "Gems/sdl", static (_, _) => throw new DllNotFoundException())
        );

        nint library = libraries.GetOrLoad("sdl", static _ => "Gems/sdl", static (_, _) => 6);

        Assert.Equal(6, library);
    }
}
