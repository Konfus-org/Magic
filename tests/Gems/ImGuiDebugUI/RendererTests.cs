using System.Linq;
using Magic.Ecs;
using Magic.Graphics.Api;
using Magic.Graphics.Features;
using Magic.Input;
using Magic.Platform;
using Magic.Testing;
using Magic.Utils;
using Magic.Worlds;
using Xunit;

namespace Magic.ImGuiDebugUI.Tests;

/// <summary>
/// The textures of ImGui on the GPU, which the renderer makes, fills and lets go of as ImGui asks.
/// </summary>
[Collection<ImGuiContexts>]
public sealed unsafe class RendererTests
{
    [Fact]
    public void ATextureThatImGuiAsksForIsOnTheGpuWithItsPixels()
    {
        using UIRun run = new();
        run.Publish(index: 1);

        run.Render();

        Assert.Equal(run.ReadAtlas(), run.Api.GetPixels(Assert.Single(run.Api.Textures)));
    }

    [Fact]
    public void ATextureThatImGuiChangesIsFilledAgain()
    {
        using UIRun run = new();
        run.Publish(index: 1);
        run.Render();
        run.UI.DrawText("A line whose letters are new to the atlas");
        run.Publish(index: 2);

        run.Render();

        Assert.Equal(run.ReadAtlas(), run.Api.GetPixels(Assert.Single(run.Api.Textures)));
    }

    [Fact]
    public void AChangeOfALaterFrameWaits()
    {
        using UIRun run = new();
        PublishChangeBeforeItsFrame(run);

        run.Render();

        Assert.Empty(run.Api.Textures);
    }

    [Fact]
    public void AChangeThatWaitedIsMadeWithItsFrame()
    {
        using UIRun run = new();
        PublishChangeBeforeItsFrame(run);
        run.Render();
        run.Publish(index: 2);

        run.Render();

        Assert.Single(run.Api.Textures);
    }

    [Fact]
    public void AnUploadWithNoRoomIsTriedAgainInTheNextFrame()
    {
        using UIRun run = new();
        run.Publish(index: 1);
        run.Api.IsUploadFull = true;
        run.Render();
        run.Api.IsUploadFull = false;

        run.Render();

        Assert.Equal(run.ReadAtlas(), run.Api.GetPixels(Assert.Single(run.Api.Textures)));
    }

    [Fact]
    public void ATextureThatImGuiLetGoOfLeavesTheGpu()
    {
        using UIRun run = new();
        run.Publish(index: 1);
        run.Render();
        GpuTexture first = run.Api.Textures.Single();

        // Letters this big need a larger atlas, which ImGui makes in place of the first.
        run.Settings.UIScale = 8;
        run.UI.DrawText("The quick brown fox jumps over the lazy dog");

        // The frames that ImGui, and then the GPU provider, keep a texture that nothing uses.
        for (uint index = 2; index < 12; index++)
        {
            run.Publish(index);
            run.Render();
        }

        Assert.DoesNotContain(first, run.Api.Textures);
    }

    // The render thread can draw while Publish has queued the changes of the next frame and not yet the frame. Here the
    // change of frame 2 is queued, and the newest frame is frame 1.
    private static void PublishChangeBeforeItsFrame(UIRun run)
    {
        run.Publish(index: 2);
        run.Publish(index: 1);
    }

    // The renderer with the UI that it draws, over the GPU in memory.
    private sealed class UIRun : Disposable
    {
        private readonly RenderTestRun _run = new(FakeEcs.Register);
        private readonly Renderer _renderer;

        internal UIRun()
        {
            Track(_run);
            App app = _run.Get<App>();
            IEcs ecs = _run.Get<IEcs>();
            UI = new DebugUI(Settings, app, ecs, new ScreenText(), _run.Get<IInput>(), _run.Get<IClipboard>());
            Track(UI);
            _renderer = new Renderer(_run.Assets, UI);
        }

        internal ImGuiDebugUISettings Settings { get; } = new();

        internal DebugUI UI { get; }

        internal FakeGraphicsApi Api => _run.Api;

        // Has ImGui make a frame, and publishes it as the frame index.
        internal void Publish(uint index)
        {
            Frame frame = TestRun.CreateFrame(index: index);
            UI.BeginFrame(frame);
            UI.EndFrame(frame);
            _renderer.Publish(frame);
        }

        internal void Render()
        {
            RenderFrame frame = _run.BeginFrame();
            _renderer.RenderUI(frame, _run.Graph);
            _run.Present();
        }

        // The pixels of the one texture that ImGui has.
        internal byte[] ReadAtlas()
        {
            ImTextureData_t* atlas = UI.DrawData->Textures->Data[0];

            return new ReadOnlySpan<byte>(atlas->Pixels, atlas->Width * atlas->Height * 4).ToArray();
        }
    }
}
