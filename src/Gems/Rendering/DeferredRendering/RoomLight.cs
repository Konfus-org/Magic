using System.Runtime.InteropServices;
using Magic.Graphics.Api;
using Magic.Graphics.Graph;
using Magic.Graphics.Shaders;
using Magic.Graphics.Steps;
using Magic.Graphics.Views;
using Magic.Media;

namespace Magic.DeferredRendering;

/// <summary>
/// The room light of each view: the mean light of its lit picture, in nits, of the top half and of the bottom half,
/// which the room light fill of the next frame reflects where the sky is hidden. Render thread.
/// </summary>
/// <remarks>
/// One small pass at the end of the shading measures it into a texture of two texels that the graph keeps, and blends
/// it into what the frames before measured, so the light follows the view smoothly.
/// </remarks>
internal sealed class RoomLight(Assets assets)
{
    /// <summary>
    /// The time constant of the blend, in seconds: the light takes about two thirds of a change in a fifth of a
    /// second, at each frame rate.
    /// </summary>
    private const double SettleSeconds = 0.2;

    /// <summary>
    /// The threads of the pass along each edge: one group.
    /// </summary>
    private const int GroupSize = 16;

    private static readonly TextureDescription _description = new("Room light", 2, 1, GpuFormat.R16G16B16A16Sfloat);

    private readonly ShaderEntry _measure = ShaderEntry.Create(
        assets,
        "DeferredRendering/RoomLight",
        "MeasureRoomLight"
    );

    /// <summary>
    /// Gets the room light of the frame's view for the shading to read.
    /// </summary>
    /// <returns>
    /// The texture, and whether it holds no measure yet, as when it is new: then the shading takes the ambient floor.
    /// </returns>
    public static Kept<GpuTexture> Get(in RenderFrame frame, RenderGraph graph) => graph.GetKept(frame, _description);

    /// <summary>
    /// Records the measure of <paramref name="picture"/>, the lit picture of <paramref name="view"/>, after each pass
    /// that draws into it.
    /// </summary>
    public void Measure(in RenderFrame frame, RenderGraph graph, in RenderView view, GpuTexture picture)
    {
        Kept<GpuTexture> room = Get(frame, graph);
        if (!graph.IsReady(frame, _measure))
            return;

        GpuBuffer constants = graph.GetConstants(
            frame,
            "Room light constants",
            new RoomLightConstants
            {
                Picture = picture.Id,
                Room = room.Resource.Id,
                NitsPerUnit = 1 / view.Exposure,
                // The part of the new mean that this frame takes, from the time since the last frame, as an
                // exponential moving average does.
                Blend = room.IsStale ? 1 : (float)(1 - Math.Exp(-frame.AppDeltaSec / SettleSeconds)),
            }
        );
        if (frame.LacksResource)
            return;

        graph
            .Compute("Measure room light", _measure, new GpuConstants(constants.Id), DeferredStage.Resolve)
            .Reads(constants, picture)
            .Writes(room.Resource)
            .DispatchOver(GroupSize, GroupSize);
    }

    /// <summary>
    /// The twin of <c>RoomLightConstants</c> in <c>DeferredRendering/RoomLight.slang</c>.
    /// </summary>
    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    private record struct RoomLightConstants
    {
        public uint Picture;

        public uint Room;

        public float NitsPerUnit;

        public float Blend;
    }
}
