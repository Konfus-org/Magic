using System.Buffers;
using System.Drawing;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Threading.Channels;
using Magic.Graphics.Api;
using Magic.Graphics.Graph;
using Magic.Graphics.Resources;
using Magic.Graphics.Shaders;
using Magic.Graphics.Steps;
using Magic.Media;
using Magic.Threading;
using static Magic.ImGuiDebugUI.ImGui;
using static Magic.ImGuiDebugUI.ImTextureStatus;

namespace Magic.ImGuiDebugUI;

/// <summary>
/// Draws the debug UI over the window's image, in the overlay layer, so it shows over whatever drew the world.
/// </summary>
/// <remarks>
/// <see cref="Publish"/> copies each frame that ImGui ended on the game thread. <see cref="Render"/> draws the newest
/// copy on the render thread, the same one again until a newer one comes. It asks the GPU provider for ImGui's
/// textures every frame while the UI holds them.
/// </remarks>
public sealed class Renderer : IRender
{
    private const int MinBufferBytes = 16 * 1024;

    private readonly GpuResources _gpu;
    private readonly DrawShaders _shaders;

    /// <summary>
    /// Each frame ImGui ends, copied for the render thread, and what ImGui asks of its textures, in the order it asks.
    /// </summary>
    private readonly Mailbox<DebugUIFrame> _frames = new();
    private readonly Channel<DebugUITextureChange> _textureChanges = Channel.CreateUnbounded<DebugUITextureChange>(
        new UnboundedChannelOptions { SingleReader = true, SingleWriter = true }
    );

    /// <summary>
    /// By the id the UI gave it, each of ImGui's textures the UI holds: what it is made to and the texture made.
    /// Render thread.
    /// </summary>
    private readonly Dictionary<ulong, (TextureDescription Description, GpuTexture Made)> _textures = [];

    /// <summary>
    /// The id the last of ImGui's textures was given. Game thread.
    /// </summary>
    private ulong _lastTextureId;

    internal Renderer(Assets assets, GpuResources gpu)
    {
        _gpu = gpu;
        _shaders = new DrawShaders(
            ShaderEntry.Create(assets, "ImGuiDebugUI/DrawDebugUI", "DrawDebugUIVertex", ShaderStage.Vertex),
            ShaderEntry.Create(assets, "ImGuiDebugUI/DrawDebugUI", "DrawDebugUIPixel", ShaderStage.Pixel)
        )
        {
            Blend = BlendMode.Alpha,
            Cull = CullMode.None,
        };
    }

    /// <summary>
    /// Takes in the texture changes up to the newest frame that ImGui ended, then draws that frame over the window's
    /// image, each draw clipped to its rectangle. Draws nothing while there is no window or nothing to draw.
    /// </summary>
    public void Render(in RenderFrame frame, RenderGraph graph)
    {
        if (_frames.TakeNewest() is not { } ui)
            return;

        // The textures are asked for and the texture changes taken whether or not there is a window to draw over, so
        // none are let go of and none wait for good. Asking keeps each texture, and hands back the same one. The asks
        // come first, so that a change that lacks a resource does not let go of the textures that are made.
        foreach ((TextureDescription description, GpuTexture _) in _textures.Values)
        {
            _ = _gpu.GetTexture(frame, description);
        }

        TakeTextureChanges(frame, ui.Index);

        GpuTexture target = _gpu.WindowTarget;
        if (target.IsNone || ui.Indices.Count == 0)
            return;

        if (!_gpu.IsReady(frame, _shaders.Vertex, _shaders.Pixel))
            return;

        ReadOnlySpan<ImDrawVert_t> vertexRows = CollectionsMarshal.AsSpan(ui.Vertices);
        ReadOnlySpan<uint> indexRows = CollectionsMarshal.AsSpan(ui.Indices);
        GpuBuffer vertices = _gpu.GetBuffer(
            frame,
            BufferDescription.CreateGrowing(
                "Debug UI vertices",
                MemoryMarshal.AsBytes(vertexRows).Length,
                minBytes: MinBufferBytes
            )
        );
        GpuBuffer indices = _gpu.GetBuffer(
            frame,
            BufferDescription.CreateGrowing(
                "Debug UI indices",
                indexRows.Length * sizeof(uint),
                BufferUsages.Index,
                MinBufferBytes
            )
        );
        TextureDescription size = _gpu.GetDescription(target);
        GpuBuffer constants = _gpu.GetConstants(
            frame,
            "Debug UI constants",
            new DrawDebugUIConstants
            {
                InverseSize = new Vector2(1f / size.Width, 1f / size.Height),
                Vertices = vertices,
                Sampler = _gpu.GetSampler(frame, Samplers.LinearClamp),
            }
        );

        // A frame whose rows were not staged draws no UI; the next frame sends its own.
        _gpu.Upload(vertices, vertexRows);
        _gpu.Upload(indices, indexRows);
        if (frame.LacksResource)
            return;

        DrawPass pass = graph
            .Draw(
                "Debug UI",
                _shaders,
                new GpuRenderTargets { Colors = [new GpuTarget { Texture = target }] },
                new GpuConstants(constants.Id),
                RenderStage.Overlay
            )
            .Reads(constants, vertices);
        foreach ((TextureDescription _, GpuTexture texture) in _textures.Values)
        {
            pass.Reads(texture);
        }

        // Each draw clipped to the target in whole pixels, rounded out. A draw with nothing left, or whose texture is
        // not made yet, is left out.
        IndexedDraw[] draws = ArrayPool<IndexedDraw>.Shared.Rent(ui.Draws.Count);
        int count = 0;
        foreach (DebugUIDraw draw in ui.Draws)
        {
            int left = Math.Max((int)MathF.Floor(draw.Clip.X), 0);
            int top = Math.Max((int)MathF.Floor(draw.Clip.Y), 0);
            int right = Math.Min((int)MathF.Ceiling(draw.Clip.Z), size.Width);
            int bottom = Math.Min((int)MathF.Ceiling(draw.Clip.W), size.Height);
            if (
                right <= left
                || bottom <= top
                || !_textures.TryGetValue(draw.Texture, out (TextureDescription, GpuTexture Made) texture)
            )
            {
                continue;
            }

            draws[count++] = new IndexedDraw
            {
                Scissor = Rectangle.FromLTRB(left, top, right, bottom),
                Constants = new GpuConstants(constants.Id, draw.FirstVertex, texture.Made.Id),
                IndexCount = draw.IndexCount,
                FirstIndex = draw.FirstIndex,
            };
        }

        pass.DrawIndexed(indices, draws.AsSpan(0, count));
        ArrayPool<IndexedDraw>.Shared.Return(draws);
    }

    /// <summary>
    /// Publishes a copy of the frame that ImGui just ended in <paramref name="frame"/> for the render thread, or an empty
    /// frame while the UI is not <paramref name="shown"/>. Game thread.
    /// </summary>
    /// <remarks>
    /// The texture changes go also while the UI is hidden, because ImGui waits for them.
    /// </remarks>
    internal unsafe void Publish(uint frame, bool shown)
    {
        ImDrawData_t* data = ImGui_GetDrawData();

        // What ImGui asks of its textures, queued for the render thread with the frame, and ImGui told it is done. A new
        // texture gets an id and a fill, and a changed one a fill again. One that ImGui let go of is dropped once the
        // frame just ended draws nothing with it.
        ImVector_ImTextureDataPtr_t* textures = data->Textures;
        for (int i = 0; textures != null && i < textures->Size; i++)
        {
            ImTextureData_t* texture = textures->Data[i];
            if (texture->Status == ImTextureStatus_WantCreate)
                ImTextureData_SetTexID(texture, ++_lastTextureId);

            // RGBA8 whole, which is how ImGui's atlas holds it.
            if (texture->Status is ImTextureStatus_WantCreate or ImTextureStatus_WantUpdates)
            {
                byte[] pixels = new ReadOnlySpan<byte>(texture->Pixels, texture->Width * texture->Height * 4).ToArray();
                _textureChanges.Writer.TryWrite(
                    new DebugUITextureChange(texture->TexID, frame, texture->Width, texture->Height, pixels)
                );
                ImTextureData_SetStatus(texture, ImTextureStatus_OK);
            }
            else if (texture->Status == ImTextureStatus_WantDestroy && texture->UnusedFrames > 0)
            {
                _textureChanges.Writer.TryWrite(new DebugUITextureChange(texture->TexID, frame, 0, 0, null));
                ImTextureData_SetTexID(texture, 0);
                ImTextureData_SetStatus(texture, ImTextureStatus_Destroyed);
            }
        }

        _frames.Back.Copy(shown ? data : null, frame);
        _frames.Publish();
    }

    /// <summary>
    /// Takes in the texture changes queued up to the UI's frame <paramref name="index"/>: a texture made, filled again
    /// or destroyed.
    /// </summary>
    /// <remarks>
    /// Later changes wait, because a texture let go of in a later frame can still draw in this one.
    /// </remarks>
    private void TakeTextureChanges(in RenderFrame frame, uint index)
    {
        while (_textureChanges.Reader.TryPeek(out DebugUITextureChange change) && change.Frame <= index)
        {
            // A fill that was not made or not staged waits, with the changes after it, for the next frame.
            if (change.Pixels is not { } pixels)
                _textures.Remove(change.Texture);
            else if (!FillTexture(frame, change, pixels))
                return;

            _textureChanges.Reader.TryRead(out _);
        }
    }

    /// <summary>
    /// Asks for the texture at the change's size, under a name of its own, and fills it with <paramref name="pixels"/>.
    /// </summary>
    /// <returns>False while the texture is not made, or the ring has no room for the pixels.</returns>
    private bool FillTexture(in RenderFrame frame, in DebugUITextureChange change, byte[] pixels)
    {
        TextureDescription description = new(
            $"Debug UI texture {change.Texture}",
            change.Width,
            change.Height,
            GpuFormat.R8G8B8A8Unorm,
            TextureUsages.Sampled | TextureUsages.CopyDestination
        );
        GpuTexture made = _gpu.GetTexture(frame, description);
        if (frame.LacksResource)
            return false;

        _textures[change.Texture] = (description, made);

        return _gpu.Upload(made, pixels);
    }
}
