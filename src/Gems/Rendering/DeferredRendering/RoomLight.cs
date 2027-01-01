using System.Runtime.InteropServices;
using Magic.Graphics.Api;
using Magic.Graphics.Features;
using Magic.Graphics.Graph;
using Magic.Graphics.Shaders;
using Magic.Graphics.Views;

namespace Magic.DeferredRendering;

/// <summary>
/// The room light of each view: the mean light of its lit picture, in nits, of the top half and of the bottom half,
/// which the room light fill of the next frame reflects where the sky is hidden.
/// </summary>
/// <remarks>
/// One small pass at the end of the shading measures it into a texture of two texels that the graph keeps, so the next
/// frame reads it. Render thread.
/// </remarks>
internal static class RoomLight
{
    // The threads of the pass along each edge: one group.
    private const int GroupSize = 16;

    private static readonly TextureDescription _description = new(
        DeferredRenderingResources.RoomLight,
        2,
        1,
        GpuFormat.R16G16B16A16Sfloat
    );

    /// <summary>
    /// Gets the room light of the frame's view for the shading to read.
    /// </summary>
    /// <returns>
    /// The texture, and whether it holds no measure yet, as when it is new: then the shading takes the ambient floor.
    /// </returns>
    public static Kept<GpuTexture> Get(in RenderFrame frame, RenderGraph graph) => graph.GetKept(frame, _description);

    /// <summary>
    /// Records the measure of <paramref name="picture"/>, the lit picture of <paramref name="view"/>, into
    /// <paramref name="room"/> with <paramref name="shader"/>, after each pass that draws into the picture.
    /// </summary>
    public static void Measure(
        in RenderFrame frame,
        RenderGraph graph,
        in ShaderEntry shader,
        in RenderView view,
        GpuTexture picture,
        GpuTexture room
    )
    {
        if (!graph.IsReady(frame, shader))
            return;

        GpuBuffer constants = graph.GetConstants(
            frame,
            DeferredRenderingResources.MeasureRoomLightConstants,
            new MeasureRoomLightConstants
            {
                Source = picture,
                Room = room,
                NitsPerUnit = 1 / view.Exposure,
            }
        );
        if (frame.LacksResource)
            return;

        graph
            .Compute("Measure room light", shader, new GpuConstants(constants.Id), DeferredStage.Resolve)
            .Reads(constants, picture)
            .Writes(room)
            .DispatchOver(GroupSize, GroupSize);
    }

    // The twin of MeasureRoomLightConstants in DeferredRendering/RoomLight.slang.
    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    private record struct MeasureRoomLightConstants
    {
        public GpuTexture Source;

        public GpuTexture Room;

        public float NitsPerUnit;
    }
}
