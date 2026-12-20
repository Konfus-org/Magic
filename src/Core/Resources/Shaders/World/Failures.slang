// What the shading draws over a surface whose asset failed, from the instance's row of the failure table: the
// flashing colour of the failure's kind, solid where the whole thing failed or in stripes over the real surface where a
// part of it failed, and the failure's text in the 5 by 7 font of Core/Font.slang. The text is anchored to the
// instance's origin on the screen, so it is upright and the same size on any mesh. The colour and the text are
// emissive light that the exposure does not scale, and the anchor does not move the pixel's motion.
//
// A row of the failure table, 64 bytes. Its C# twin, GpuFailures.cs, writes it:
//   bytes 0 to 3    the header: bits 0 to 7 the kind (FailureKind), bits 8 to 15 spare, bits 16 to 23 the length of
//                   the text in characters, 0 to 56
//   bytes 4 to 59   the text: 56 one-byte character codes, 4 in each uint, the first in the lowest byte
//   bytes 60 to 63  spare
// Row 0 is never read: a failure index of 0 means no failure.
module "Magic/World/Failures";
import Magic.Core.Heap;
import Magic.Core.Math;
import Magic.Core.Font;
import Magic.View.View;
import Magic.World.World;
import Magic.Surface.MaterialSurface;

static const uint GpuFailureBytes = 64u;

// What failed, C#'s twin, the low byte of a row's header. A part of a material, a param or a texture, is drawn in
// stripes over the real surface. Each other kind is drawn solid.
enum FailureKind : uint
{
    Model = 0,
    Material = 1,
    Shader = 2,
    Param = 3,
    Texture = 4,
}

// The colours of the kinds, linear, from the failure mockup's sRGB colours.
static const float3 Teal = float3(0.012, 0.342, 0.178);
static const float3 Magenta = float3(0.658, 0.087, 0.209);
static const float3 Purple = float3(0.212, 0.184, 0.723);
static const float3 Amber = float3(0.863, 0.347, 0.020);

// The colour of each kind, in FailureKind's order.
static const float3 KindColors[5] = { Teal, Magenta, Purple, Magenta, Amber };

// How often a failure's colour flashes, in pulses a second, and how bright its colour and its text glow.
static const float PulsesPerSecond = 1.5;
static const float FailureColorGlow = 2.0;
static const float FailureTextGlow = 3.0;

// The width of a stripe, its dark edge and its gap together, in pixels across the diagonal. The stripe takes the first
// half of it, and the edge ends at this part of it.
static const float StripePeriod = 32.0;
static const float StripeEdgeEnd = 0.625;

// The pixels a dot of the font covers, and a character's cell and a text row's height, in dots, and the characters of
// space after each copy of the text.
static const float FailureDotPixels = 2.0;
static const uint FailureCellWidth = 6u;
static const uint FailureRowHeight = 10u;
static const uint FailureCopyGap = 3u;

struct FailureRow
{
    BufferRef table;
    uint offset;
    FailureKind kind;
    uint length;
}

// Whether a pixel, at an offset in pixels from the anchor, lies on a dot of the failure's text. The text flows in a
// block a number of characters wide, centred on the anchor, its rows repeating down and up, with a gap after each
// copy. A block as wide as a whole copy repeats across too. The dot moves by whole periods to be positive first,
// because signed division and remainder of a negative number draw the rows above the anchor wrong on this target.
bool IsTextPixel(FailureRow failure, float2 offset, uint columns)
{
    uint period = failure.length + FailureCopyGap;
    int2 dot = int2(floor(offset / FailureDotPixels));
    int x = dot.x + int(columns * FailureCellWidth / 2u);
    if (columns == period)
        x += int(period * FailureCellWidth * 4096u);
    else if (x < 0 || x >= int(columns * FailureCellWidth))
        return false;

    // The anchor is 3 dots down the first row, at the middle of its characters' height.
    uint y = uint(dot.y + int(FailureRowHeight * period * 64u) + 3);
    uint column = (uint(x) / FailureCellWidth) % columns;
    uint index = ((y / FailureRowHeight) * columns + column) % period;
    if (index >= failure.length)
        return false;

    // The dot of the character's cell, counted from the cell's top left. A code outside the font has none.
    uint word = failure.table.Load<uint>(failure.offset + 4u + (index >> 2u) * 4u);
    uint code = (word >> ((index & 3u) * 8u)) & 0xFFu;
    uint2 cell_dot = uint2(uint(x) % FailureCellWidth, y % FailureRowHeight);
    return IsFontDot(code, cell_dot);
}

// Draws the instance's failure, if it has one, over a pixel's surface: its kind's colour, pulsing, over all of it or
// in diagonal stripes, each with a black edge after it, then its text, white with a black shadow a pixel down and
// right. The colour and the text are emissive light that the exposure does not scale.
public void ApplyFailure(GpuView view, WorldConstants world, GpuInstance instance, float2 pixel, float time_sec, inout MaterialSurface surface)
{
    if (instance.failure == 0u)
        return;

    FailureRow failure;
    failure.table.id = world.failures;
    failure.offset = instance.failure * GpuFailureBytes;
    uint header = failure.table.Load<uint>(failure.offset);
    failure.kind = (FailureKind)(header & 0xFFu);
    failure.length = (header >> 16u) & 0xFFu;

    // The text is anchored at the instance's origin on the screen, in pixels, in a block as many characters wide as
    // fit across the instance's bounds on the screen, at least one and at most a whole copy. Where the origin is
    // behind the camera, it is the screen's top left, with blocks a whole copy wide repeating across.
    GpuMesh mesh = world.meshes[instance.mesh];
    uint period = failure.length + FailureCopyGap;
    float4 clip = mul(float4(instance.world_from_local[3], 1.0), view.clip_from_world);
    float near = view.perspective_camera_near();
    float2 anchor = float2(0.0);
    uint columns = period;
    if (clip.w > near)
    {
        float2 ndc = clip.xy / clip.w;
        anchor = float2(ndc.x * 0.5 + 0.5, 0.5 - ndc.y * 0.5) * view.viewport.zw;
        float3 center = mul(float4(mesh.aabb_center, 1.0), instance.world_from_local);
        float scale = max(length(instance.world_from_local[0]), max(length(instance.world_from_local[1]), length(instance.world_from_local[2])));
        float distance = max(length(center - view.world_position), near);
        float pixels_per_radian = view.clip_from_view[1][1] * view.viewport.w * 0.5;
        float across = 2.0 * mesh.bounding_radius * scale * pixels_per_radian / distance;
        columns = clamp(uint(across / (float(FailureCellWidth) * FailureDotPixels)), 1u, period);
    }

    float2 offset = pixel - anchor;
    float stripe = 0.0;
    if (failure.kind == FailureKind.Param || failure.kind == FailureKind.Texture)
        stripe = frac((offset.x + offset.y) / StripePeriod);

    if (stripe < StripeEdgeEnd)
    {
        float3 color = float3(0.0);
        if (stripe < 0.5)
            color = KindColors[(uint)failure.kind] * (0.55 + 0.45 * sin(TwoPi * PulsesPerSecond * time_sec));

        surface.material.base_color = float4(color, 1.0);
        surface.material.emissive = float4(color * FailureColorGlow, 0.0);
        surface.material.metallic = 0.0;
        surface.material.perceptual_roughness = 1.0;
    }

    if (IsTextPixel(failure, offset, columns))
    {
        surface.material.base_color = float4(1.0);
        surface.material.emissive = float4(float3(FailureTextGlow), 0.0);
    }
    else if (IsTextPixel(failure, offset - 1.0, columns))
    {
        surface.material.base_color = float4(0.0, 0.0, 0.0, 1.0);
        surface.material.emissive = float4(0.0);
    }
}
