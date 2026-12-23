using System.Collections.Immutable;
using Magic.Events;
using Magic.Files;
using Magic.Media;
using Magic.Media.Pipeline;
using Magic.Testing;
using Magic.Utils;
using Xunit;

namespace Magic.Tests.Media;

/// <summary>
/// An asset whose file comes after it was asked for.
/// </summary>
public sealed class AssetsTests
{
    [Fact]
    public async Task AnIdNoFileHadIsReloadedOnceAFileWithItIsAdded()
    {
        MemoryFileSystem files = new();
        const string Directory = "Project";
        using App app = new();
        EventCoordinator events = new();
        using Assets assets = new(files, new BuildCache(files, app), events, app);
        using Subscription shaderFiles = assets.RegisterImporter(new ShaderFile());
        files.CreateDirectory(IFileSystem.Combine(Directory, "Shaders"));
        assets.AddDirectory(Directory, "Tests");
        AssetHandle<Shader> missing = new(0x5EED_0000_0000_0001);
        Result<Shader> failed = await assets.LoadAsync(missing, null, TestContext.Current.CancellationToken);

        files.Write(IFileSystem.Combine(Directory, "Shaders", "Added.slang"), "// added");
        files.Write(
            IFileSystem.Combine(Directory, "Shaders", "Added.slang.meta"),
            $$"""{ "id": {{missing.Id}}, "type": "Shader" }"""
        );
        ImmutableArray<AssetDirectory> directories = assets.Database.Directories;
        HashSet<string> touched = ["Tests/Shaders/Added.slang"];
        assets.Reindex(directories, touched);

        Result<Shader> loaded = await assets.LoadAsync(missing, null, TestContext.Current.CancellationToken);

        Assert.False(failed.Ok);
        Assert.Contains(TakeChanged(events), changed => changed.Id == missing.Id);
        Assert.Equal("// added", loaded.Value?.Text);
    }

    /// <summary>
    /// Each <see cref="AssetChanged"/> that was published, taken as a frame takes it.
    /// </summary>
    private static AssetChanged[] TakeChanged(EventCoordinator events)
    {
        events.Take();

        return events.GetTaken<AssetChanged>().ToArray();
    }
}
