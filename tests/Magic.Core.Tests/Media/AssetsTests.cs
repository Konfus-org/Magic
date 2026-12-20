using System.Collections.Immutable;
using Magic.Events;
using Magic.Files;
using Magic.Media;
using Magic.Media.Pipeline;
using Magic.Utils;
using Xunit;

namespace Magic.Tests.Media;

/// <summary>
/// An asset registered from memory: found, named and loaded as a file's, unless a file has its path or its id.
/// </summary>
public sealed class AssetsTests
{
    [Fact]
    public async Task ARegisteredShaderIsFoundByItsPathAndLoadsItsText()
    {
        using App app = new();
        FileSystem files = new();
        using Assets assets = new(files, new BuildCache(files, app), new EventCoordinator(), app);
        string path = "Shaders/Tests/FromMemory.slang";

        using Subscription registered = assets.Register(path, new Shader { Text = "// from memory" });
        AssetHandle<Shader> found = assets.Find<Shader>(path);
        Result<Shader> loaded = await assets.LoadAsync(found, null, TestContext.Current.CancellationToken);

        Assert.Equal(path, assets.GetPath(found));
        Assert.Equal("// from memory", loaded.Value?.Text);
    }

    [Fact]
    public void AFileAtTheSamePathWins()
    {
        using App app = new();
        FileSystem files = new();
        using Assets assets = new(files, new BuildCache(files, app), new EventCoordinator(), app);
        string path = "Magic/Shaders/Core/Heap.slang";
        AssetHandle<Shader> file = assets.Find<Shader>(path);

        using Subscription registered = assets.Register(path, new Shader { Text = "// from memory" });

        Assert.NotEqual(AssetHandle<Shader>.None, file);
        Assert.Equal(file, assets.Find<Shader>(path));
    }

    [Fact]
    public void DisposingAnEarlierRegisterOfAPathKeepsTheLaterAsset()
    {
        using App app = new();
        FileSystem files = new();
        using Assets assets = new(files, new BuildCache(files, app), new EventCoordinator(), app);
        string path = "Shaders/Tests/FromMemory.slang";

        Subscription first = assets.Register(path, new Shader { Text = "// first" });
        using Subscription second = assets.Register(path, new Shader { Text = "// second" });
        first.Dispose();

        Assert.NotEqual(AssetHandle<Shader>.None, assets.Find<Shader>(path));
    }

    [Fact]
    public async Task AFileWithTheIdOfARegisteredAssetWins()
    {
        FileSystem files = new();
        string directory = IFileSystem.Combine(System.IO.Path.GetTempPath(), $"Magic-{Guid.NewGuid():N}");
        try
        {
            using App app = new();
            using Assets assets = new(files, new BuildCache(files, app), new EventCoordinator(), app);
            using Subscription registered = assets.Register(
                "Shaders/Tests/FromMemory.slang",
                new Shader { Text = "// from memory" }
            );
            AssetHandle<Shader> found = assets.Find<Shader>("Shaders/Tests/FromMemory.slang");
            files.CreateDirectory(IFileSystem.Combine(directory, "Shaders"));
            files.Write(IFileSystem.Combine(directory, "Shaders", "FromFile.slang"), "// from a file");
            files.Write(
                IFileSystem.Combine(directory, "Shaders", "FromFile.slang.meta"),
                $$"""{ "id": {{found.Id}}, "type": "Shader" }"""
            );
            assets.AddDirectory(directory, "Tests");

            Result<Shader> loaded = await assets.LoadAsync(found, null, TestContext.Current.CancellationToken);

            Assert.Equal("Tests/Shaders/FromFile.slang", assets.GetPath(found));
            Assert.Equal("// from a file", loaded.Value?.Text);
        }
        finally
        {
            files.Delete(directory, true);
        }
    }

    [Fact]
    public async Task AnIdNoFileHadIsReloadedOnceAFileWithItIsAdded()
    {
        FileSystem files = new();
        string directory = IFileSystem.Combine(System.IO.Path.GetTempPath(), $"Magic-{Guid.NewGuid():N}");
        try
        {
            using App app = new();
            EventCoordinator events = new();
            using Assets assets = new(files, new BuildCache(files, app), events, app);
            files.CreateDirectory(IFileSystem.Combine(directory, "Shaders"));
            assets.AddDirectory(directory, "Tests");
            AssetHandle<Shader> missing = new(0x5EED_0000_0000_0001);
            Result<Shader> failed = await assets.LoadAsync(missing, null, TestContext.Current.CancellationToken);

            files.Write(IFileSystem.Combine(directory, "Shaders", "Added.slang"), "// added");
            files.Write(
                IFileSystem.Combine(directory, "Shaders", "Added.slang.meta"),
                $$"""{ "id": {{missing.Id}}, "type": "Shader" }"""
            );
            ImmutableArray<AssetDirectory> directories = assets.Database.Directories;
            HashSet<string> touched = ["Tests/Shaders/Added.slang"];
            assets.Reindex(directories, touched);

            Assert.False(failed.Ok);
            Assert.Equal("// added", ((Shader)(await TakeReloadedAsync(events, missing.Id)).Asset).Text);
        }
        finally
        {
            files.Delete(directory, true);
        }
    }

    /// <summary>
    /// The first <see cref="AssetReloaded"/> of asset <paramref name="id"/>, taken as a frame takes it.
    /// </summary>
    private static async Task<AssetReloaded> TakeReloadedAsync(EventCoordinator events, ulong id)
    {
        using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(10));
        while (true)
        {
            events.Take();
            foreach (AssetReloaded reloaded in events.GetTaken<AssetReloaded>())
            {
                if (reloaded.Id == id)
                    return reloaded;
            }

            await Task.Delay(10, timeout.Token).ConfigureAwait(false);
        }
    }
}
