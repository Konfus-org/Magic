using System.Drawing;
using System.Linq;
using System.Numerics;
using Magic.Gem;
using Magic.Graphics.Api;
using Magic.Graphics.Output;
using Magic.Graphics.Shaders;
using Magic.Media;
using Magic.Platform;
using Magic.Testing;
using Magic.Utils;
using Magic.Worlds;
using Xunit;

namespace Magic.Tests.Graphics.Output;

/// <summary>
/// The cover that hides the window while a load replaces the world, as the frames of a run draw it.
/// </summary>
/// <remarks>
/// Each test opens the yard, and then opens the field in its place in frames of a quarter of a second.
/// </remarks>
[Collection<ArchWorlds>]
public sealed class CoverTests
{
    private const double FrameSec = 0.25;

    // A second domain file, which the same importer reads as the yard.
    private const ulong FieldId = 3;

    private static readonly Size _window = new(64, 32);

    [Fact]
    public void TheCoverFadesInOverTheTimeOfTheSetting()
    {
        FakeGraphicsApi api = new() { Window = _window };
        using TestRun run = CreateRun(api, gem => gem.Provides<IWindow>(static _ => new FakeWindow(_window)));
        Open(run, api, Scene.YardId);

        List<(float Opacity, int Count)> frames = Open(run, api, FieldId);

        Assert.Equal([0.25f, 0.5f, 0.75f, 1], GetOpacities(frames).Take(4));
    }

    [Fact]
    public void TheCoverFadesOutWhenTheLoadIsDone()
    {
        FakeGraphicsApi api = new() { Window = _window };
        using TestRun run = CreateRun(api, gem => gem.Provides<IWindow>(static _ => new FakeWindow(_window)));
        Open(run, api, Scene.YardId);

        List<(float Opacity, int Count)> frames = Open(run, api, FieldId);

        Assert.Equal([1, 0.75f, 0.5f, 0.25f], GetOpacities(frames).TakeLast(4));
    }

    [Fact]
    public void TheWorldIsReplacedOnlyBehindTheWholeCover()
    {
        FakeGraphicsApi api = new() { Window = _window };
        using TestRun run = CreateRun(api, gem => gem.Provides<IWindow>(static _ => new FakeWindow(_window)));
        Open(run, api, Scene.YardId);

        List<(float Opacity, int Count)> frames = Open(run, api, FieldId);

        IEnumerable<float> atChanges = frames
            .Zip(frames.Skip(1))
            .Where(static pair => pair.First.Count != pair.Second.Count)
            .Select(static pair => pair.Second.Opacity);
        Assert.Equal([1f, 1], atChanges);
    }

    [Fact]
    public void ARunWithNoWindowDoesNotWaitForAFade()
    {
        FakeGraphicsApi api = new() { Window = _window };
        using TestRun run = CreateRun(api, static _ => { });
        Open(run, api, Scene.YardId);

        List<(float Opacity, int Count)> frames = Open(run, api, FieldId);

        Assert.Equal([1f], GetOpacities(frames).Distinct());
    }

    private static TestRun CreateRun(FakeGraphicsApi api, Action<GemDescription> window)
    {
        TestRun run = new(
            [.. Scene.Assets, new TestAsset("Field.domain", FieldId, nameof(Domain))],
            ArchEcs.Registration.Register,
            Scene.Register,
            gem => gem.Provides<IGraphicsApi>(_ => api).Provides<IShaderCompiler>(static _ => new FakeShaderCompiler()),
            new FakeRenderer().Register,
            window
        );
        run.Get<OutputSettings>().CoverFadeSec = 1;

        return run;
    }

    // Opens the domain, and gives the opacity of the cover and the count of the entities of each frame until it is open.
    private static List<(float Opacity, int Count)> Open(TestRun run, FakeGraphicsApi api, ulong domain)
    {
        List<(float Opacity, int Count)> frames = [];
        Task<Result> open = run.Get<World>().OpenAsync(new AssetHandle<Domain>(domain), null, default);
        run.UpdateUntil(() =>
        {
            Frame frame = run.CreateNextFrame();
            run.LateUpdate(frame);
            run.Render(frame);
            frames.Add((GetOpacity(api), run.GetEntities().Length));
            run.Time.Advance(TimeSpan.FromSeconds(FrameSec));

            return open.IsCompleted;
        });

        return frames;
    }

    // The opacities of the frames that draw the cover.
    private static IEnumerable<float> GetOpacities(List<(float Opacity, int Count)> frames) =>
        frames.Select(static frame => frame.Opacity).Where(static opacity => opacity > 0);

    // The alpha of the color that the frame draws over the window, or 0 when it draws none.
    private static float GetOpacity(FakeGraphicsApi api) =>
        api
            .Passes.Where(static pass => pass.Name == "Draw cover")
            .Select(pass => api.GetConstants<Vector4>(pass).W)
            .FirstOrDefault();
}
