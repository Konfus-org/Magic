using System.Numerics;
using Magic.DeferredRendering;
using Magic.Graphics.Api;
using Magic.Graphics.Graph;
using Magic.Graphics.Shaders;
using Magic.Graphics.Steps;
using Magic.Graphics.Views;
using Magic.Media;

namespace Magic.CascadedShadows;

/// <summary>
/// The sun's screen-space shadow of a view: the passes of <c>CascadedShadows/ScreenSpaceShadows.slang</c>, and a port
/// of <c>BuildDispatchList</c> in bend_sss_cpu.h of Bend Studio's screen-space shadows (THIRD-PARTY-NOTICES.md), which
/// splits the view into up to eight dispatches around the sun's pixel. Render thread.
/// </summary>
internal sealed class ScreenSpaceShadows(Assets assets)
{
    /// <summary>
    /// The threads of a wave, which march one ray: <c>WAVE_SIZE</c> of the shader.
    /// </summary>
    private const int WaveSize = 64;

    /// <summary>
    /// Bend's <c>DispatchList</c>, kept so that a frame makes no new list.
    /// </summary>
    private readonly DispatchData[] _dispatches = new DispatchData[8];

    public ShaderEntry Shader { get; } =
        ShaderEntry.Create(assets, "CascadedShadows/ScreenSpaceShadows", "WriteScreenSpaceShadow");

    /// <summary>
    /// Records the passes that write the sun's shadow at each pixel of <paramref name="gbuffer"/>'s view, from its
    /// depth, and returns the texture that they write; none when the frame lacks it.
    /// </summary>
    public GpuTexture Draw(in RenderFrame frame, RenderGraph graph, in GBuffer gbuffer, Vector3 directionToLight)
    {
        RenderView view = gbuffer.View;
        GpuTexture output = graph.GetTexture(
            frame,
            new TextureDescription(
                CascadedShadowsResources.ScreenSpaceShadow,
                view.Size.Width,
                view.Size.Height,
                GpuFormat.R8Unorm
            )
        );
        Vector4 lightProjection = Vector4.Transform(new Vector4(directionToLight, 0), view.Matrices.ClipFromWorld);
        int count = BuildDispatchList(lightProjection, view.Size.Width, view.Size.Height, out Vector4 coordinate);
        ScreenSpaceShadowsConstants constants = new()
        {
            LightCoordinate = coordinate,
            Depth = gbuffer.Depth.Id,
            Output = output.Id,
            Width = (uint)view.Size.Width,
            Height = (uint)view.Size.Height,
        };
        GpuBuffer buffer = graph.GetConstants(frame, CascadedShadowsResources.ScreenSpaceShadowConstants, constants);
        if (frame.LacksResource)
            return GpuTexture.None;

        for (int i = 0; i < count; i++)
        {
            // The shader reads each offset back as a signed int (asint), so its bits go over as they are.
            DispatchData dispatch = _dispatches[i];
            uint offsetX = unchecked((uint)dispatch.WaveOffsetX);
            uint offsetY = unchecked((uint)dispatch.WaveOffsetY);
            graph
                .Compute(
                    "Screen-space shadow",
                    Shader,
                    new GpuConstants(buffer.Id, offsetX, offsetY),
                    DeferredStage.Lighting
                )
                .Reads(buffer, gbuffer.Depth)
                .Writes(output)
                .Dispatch(WaveSize, (uint)dispatch.WaveCountY, (uint)dispatch.WaveCountZ);
        }

        return output;
    }

    /// <summary>
    /// Bend's <c>BuildDispatchList</c> for the whole view: writes the dispatches into <see cref="_dispatches"/> and
    /// returns how many there are. <paramref name="lightProjection"/> is the sun's direction in clip space, and
    /// <paramref name="lightCoordinate"/> is what the shader takes of it.
    /// </summary>
    private int BuildDispatchList(Vector4 lightProjection, int width, int height, out Vector4 lightCoordinate)
    {
        // Floating point division in the shader has a practical limit for precision when the light is *very* far off
        // screen (~1m pixels+). So when computing the light XY coordinate, use an adjusted w value to handle these
        // extreme values
        float xyLightW = lightProjection.W;
        const float FpLimit = 0.000002f * WaveSize;
        if (xyLightW is >= 0 and < FpLimit)
            xyLightW = FpLimit;
        else if (xyLightW is < 0 and > -FpLimit)
            xyLightW = -FpLimit;

        // Need precise XY pixel coordinates of the light
        lightCoordinate = new Vector4(
            ((lightProjection.X / xyLightW * +0.5f) + 0.5f) * width,
            ((lightProjection.Y / xyLightW * -0.5f) + 0.5f) * height,
            lightProjection.W == 0 ? 0 : lightProjection.Z / lightProjection.W,
            lightProjection.W > 0 ? 1 : -1
        );

        int lightX = (int)(lightCoordinate.X + 0.5f);
        int lightY = (int)(lightCoordinate.Y + 0.5f);

        // Make the bounds inclusive, relative to the light
        ReadOnlySpan<int> biasedBounds = [-lightX, -(height - lightY), width - lightX, lightY];

        // Process 4 quadrants around the light center, They each form a rectangle with one corner on the light XY
        // coordinate. If the rectangle isn't square, it will need breaking in two on the larger axis
        // 0 = bottom left, 1 = bottom right, 2 = top left, 3 = top right
        int count = 0;
        for (int q = 0; q < 4; q++)
        {
            // Quads 0 and 3 needs to be +1 vertically, 1 and 2 need to be +1 horizontally
            bool vertical = q is 0 or 3;

            // Bounds relative to the quadrant
            int bounds0 = Math.Max(0, (q & 1) != 0 ? biasedBounds[0] : -biasedBounds[2]) / WaveSize;
            int bounds1 = Math.Max(0, (q & 2) != 0 ? biasedBounds[1] : -biasedBounds[3]) / WaveSize;
            int bounds2 =
                Math.Max(0, ((q & 1) != 0 ? biasedBounds[2] : -biasedBounds[0]) + (WaveSize * (vertical ? 1 : 2)) - 1)
                / WaveSize;
            int bounds3 =
                Math.Max(0, ((q & 2) != 0 ? biasedBounds[3] : -biasedBounds[1]) + (WaveSize * (vertical ? 2 : 1)) - 1)
                / WaveSize;

            if (bounds2 - bounds0 <= 0 || bounds3 - bounds1 <= 0)
                continue;

            int biasX = q is 2 or 3 ? 1 : 0;
            int biasY = q is 1 or 3 ? 1 : 0;

            ref DispatchData disp = ref _dispatches[count++];
            disp = new DispatchData
            {
                WaveCountY = bounds2 - bounds0,
                WaveCountZ = bounds3 - bounds1,
                WaveOffsetX = ((q & 1) != 0 ? bounds0 : -bounds2) + biasX,
                WaveOffsetY = ((q & 2) != 0 ? -bounds3 : bounds1) + biasY,
            };

            // We want the far corner of this quadrant relative to the light, as we need to know where the diagonal
            // light ray intersects with the edge of the bounds
            int axisDelta = q switch
            {
                0 => +biasedBounds[0] - biasedBounds[1],
                1 => +biasedBounds[2] + biasedBounds[1],
                2 => -biasedBounds[0] - biasedBounds[3],
                _ => -biasedBounds[2] + biasedBounds[3],
            };

            axisDelta = (axisDelta + WaveSize - 1) / WaveSize;
            if (axisDelta <= 0)
                continue;

            ref DispatchData disp2 = ref _dispatches[count++];

            // Take copy of current volume
            disp2 = disp;
            if (q == 0)
            {
                // Split on Y, split becomes -1 larger on x
                disp2.WaveCountZ = Math.Min(disp.WaveCountZ, axisDelta);
                disp.WaveCountZ -= disp2.WaveCountZ;
                disp2.WaveOffsetY = disp.WaveOffsetY + disp.WaveCountZ;
                disp2.WaveOffsetX--;
                disp2.WaveCountY++;
            }
            else if (q == 1)
            {
                // Split on X, split becomes +1 larger on y
                disp2.WaveCountY = Math.Min(disp.WaveCountY, axisDelta);
                disp.WaveCountY -= disp2.WaveCountY;
                disp2.WaveOffsetX = disp.WaveOffsetX + disp.WaveCountY;
                disp2.WaveCountZ++;
            }
            else if (q == 2)
            {
                // Split on X, split becomes -1 larger on y
                disp2.WaveCountY = Math.Min(disp.WaveCountY, axisDelta);
                disp.WaveCountY -= disp2.WaveCountY;
                disp.WaveOffsetX += disp2.WaveCountY;
                disp2.WaveCountZ++;
                disp2.WaveOffsetY--;
            }
            else
            {
                // Split on Y, split becomes +1 larger on x
                disp2.WaveCountZ = Math.Min(disp.WaveCountZ, axisDelta);
                disp.WaveCountZ -= disp2.WaveCountZ;
                disp.WaveOffsetY += disp2.WaveCountZ;
                disp2.WaveCountY++;
            }

            // Remove if too small
            if (disp2.WaveCountY <= 0 || disp2.WaveCountZ <= 0)
                disp2 = _dispatches[--count];

            if (disp.WaveCountY <= 0 || disp.WaveCountZ <= 0)
                disp = _dispatches[--count];
        }

        // Scale the shader values by the wave count, the shader expects this
        for (int i = 0; i < count; i++)
        {
            _dispatches[i].WaveOffsetX *= WaveSize;
            _dispatches[i].WaveOffsetY *= WaveSize;
        }

        return count;
    }

    /// <summary>
    /// Bend's <c>DispatchData</c>: the groups of a dispatch on y and z (it has <see cref="WaveSize"/> on x), and the
    /// wave offset that its shader takes.
    /// </summary>
    private struct DispatchData
    {
        public int WaveCountY;
        public int WaveCountZ;
        public int WaveOffsetX;
        public int WaveOffsetY;
    }
}
