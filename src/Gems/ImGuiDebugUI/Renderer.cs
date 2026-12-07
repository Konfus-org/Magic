using System.Buffers;
using System.Drawing;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Threading.Channels;
using Magic.Assets;
using Magic.Debugging;
using Magic.Graphics;
using Magic.Threading;
using Magic.Utils;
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

    private readonly IGraphicsApi _gpu;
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

    internal Renderer(AssetManager assets, IGraphicsApi gpu)
    {
        _gpu = gpu;
        _shaders = new DrawShaders(
            PassShaders.GetEntry(assets, "DrawDebugUI", "DrawDebugUIVertex", ShaderStage.Vertex),
            PassShaders.GetEntry(assets, "DrawDebugUI", "DrawDebugUIPixel", ShaderStage.Pixel)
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

        // The texture changes are taken and the textures asked for whether or not there is a window to draw over, so
        // none wait for good and none are let go of. Asking keeps each texture, and hands back the same one.
        TakeTextureChanges(ui.Index, graph);
        foreach ((TextureDescription description, GpuTexture _) in _textures.Values)
        {
            _ = _gpu.GetTexture(description);
        }

        GpuTexture target = _gpu.WindowTarget;
        if (target.IsNone || ui.Indices.Count == 0)
            return;

        ReadOnlySpan<ImDrawVert_t> vertexRows = CollectionsMarshal.AsSpan(ui.Vertices);
        ReadOnlySpan<uint> indexRows = CollectionsMarshal.AsSpan(ui.Indices);
        Result<GpuBuffer> vertices = _gpu.GetBuffer(
            GetDescription("Debug UI vertices", MemoryMarshal.AsBytes(vertexRows).Length, BufferUsages.Storage)
        );
        Result<GpuBuffer> indices = _gpu.GetBuffer(
            GetDescription("Debug UI indices", indexRows.Length * sizeof(uint), BufferUsages.Index)
        );
        Result<GpuBuffer> constants = _gpu.GetBuffer(
            new BufferDescription("Debug UI constants", DebugUIConstants.Bytes)
        );
        Result<GpuSampler> sampler = _gpu.GetSampler(
            new SamplerDescription { Wrap = TextureWrap.Clamp, MipFilter = TextureFilter.Nearest }
        );
        Result made = Result.FindFailure(vertices, indices, constants, sampler);
        if (!made.Ok)
        {
            Log.Error($"The debug UI is not drawn: {made.Error}");

            return;
        }

        TextureDescription size = _gpu.GetDescription(target);

        // A frame whose rows were not staged draws no UI; the next frame sends its own.
        bool isSent =
            graph.Upload(vertices.Value, vertexRows)
            && graph.Upload(indices.Value, indexRows)
            && graph.Upload(
                constants.Value,
                [
                    new DebugUIConstants
                    {
                        InverseSize = new Vector2(1f / size.Width, 1f / size.Height),
                        Vertices = vertices.Value.Id,
                        Sampler = sampler.Value.Id,
                    },
                ]
            );
        if (!isSent)
            return;

        DrawPass pass = graph
            .Draw(
                "Debug UI",
                _shaders,
                new GpuRenderTargets { Colors = [new GpuTarget { Texture = target }] },
                new GpuConstants(constants.Value.Id),
                RenderStage.Overlay
            )
            .Reads(constants.Value, vertices.Value);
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
                Constants = new GpuConstants(constants.Value.Id, draw.FirstVertex, texture.Made.Id),
                IndexCount = draw.IndexCount,
                FirstIndex = draw.FirstIndex,
            };
        }

        pass.DrawIndexed(indices.Value, draws.AsSpan(0, count));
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
    /// A buffer of the power of two that holds <paramref name="bytes"/>, so it is seldom made again as the UI changes.
    /// </summary>
    private static BufferDescription GetDescription(string name, int bytes, BufferUsages usage) =>
        new(name, BitOperations.RoundUpToPowerOf2((uint)Math.Max(bytes, MinBufferBytes)), usage);

    /// <summary>
    /// Takes in the texture changes queued up to <paramref name="frame"/>: a texture made, filled again or destroyed.
    /// </summary>
    /// <remarks>
    /// Later changes wait, because a texture let go of in a later frame can still draw in this one.
    /// </remarks>
    private void TakeTextureChanges(uint frame, RenderGraph graph)
    {
        while (_textureChanges.Reader.TryPeek(out DebugUITextureChange change) && change.Frame <= frame)
        {
            // A fill that was not staged waits, with the changes after it, for the next frame.
            if (change.Pixels is not { } pixels)
                _textures.Remove(change.Texture);
            else if (!FillTexture(change, pixels, graph))
                return;

            _textureChanges.Reader.TryRead(out _);
        }
    }

    /// <summary>
    /// Asks for the texture at the change's size, under a name of its own, and fills it with <paramref name="pixels"/>.
    /// </summary>
    /// <returns>False while the ring has no room for the pixels.</returns>
    private bool FillTexture(in DebugUITextureChange change, byte[] pixels, RenderGraph graph)
    {
        TextureDescription description = new(
            $"Debug UI texture {change.Texture}",
            change.Width,
            change.Height,
            GpuFormat.R8G8B8A8Unorm,
            TextureUsages.Sampled | TextureUsages.CopyDestination
        );
        Result<GpuTexture> made = _gpu.GetTexture(description);
        if (!made.Ok)
        {
            Log.Error($"A debug UI texture was not made: {made.Error}");

            return true;
        }

        _textures[change.Texture] = (description, made.Value);

        return graph.Upload(made.Value, pixels);
    }
}

/// <summary>
/// What the debug UI's shaders read, the twin of <c>DrawDebugUI.slang</c>'s.
/// </summary>
[StructLayout(LayoutKind.Sequential, Pack = 4)]
internal record struct DebugUIConstants
{
    public const int Bytes = 16;

    public Vector2 InverseSize;

    public uint Vertices;

    public uint Sampler;
}
