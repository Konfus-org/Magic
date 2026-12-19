// The frame's render failures over the top of the window, one line each: a flashing red bar and its text, white with
// a black shadow a pixel down and right, in the 5 by 7 font of Core/Font.slang, 2 window pixels a dot. The module
// imports only the font, which imports nothing, so it builds when another module does not: it declares the one heap
// binding it reads and the pass header itself.
//
// The pass header: x the banner's buffer, y the time in seconds as a float's bits, z the lines.
// The buffer, C#'s FailureBanner writes it, holds a line every 128 bytes:
//   bytes 0 to 3    the length of the text in characters
//   bytes 4 to 127  the text: 124 one-byte character codes, 4 in each uint, the first in the lowest byte
module "Magic/FailureBanner";
import Magic.Core.Font;

[[vk::binding(0, 0)]] RWByteAddressBuffer bannerBuffers[];

struct BannerHeader
{
    uint buffer;
    uint timeBits;
    uint lines;
    uint pad;
};

[[vk::push_constant]] ConstantBuffer<BannerHeader> banner;

// The most buffers the heap holds. Core/Heap.slang owns the value, as HeapBuffers: keep the two the same.
static const uint HeapBuffers = 16384u;

static const uint LineBytes = 128u;

// The window pixels a dot of the font covers, a character's cell and a line's height in dots, and where the text
// starts in its line, in dots from the line's top left.
static const uint DotPixels = 2u;
static const uint CellWidth = 6u;
static const uint LineHeight = 11u;
static const uint2 TextStart = uint2(4u, 2u);

static const float TwoPi = 6.28318530717959;
static const float PulsesPerSecond = 1.5;

// The colour of the bar, linear, from the failure mockup's sRGB red #E24B4A.
static const float3 Red = float3(0.761, 0.070, 0.068);

uint LoadWord(uint offset)
{
    return bannerBuffers[NonUniformResourceIndex(min(banner.buffer, HeapBuffers - 1u))].Load(offset);
}

// The header word of a line.
uint LoadLine(uint line)
{
    return LoadWord(line * LineBytes);
}

// Whether a pixel, in window pixels from its line's top left, lies on a dot of the line's text. A pixel left of or
// above the line does not.
bool IsTextPixel(uint line, int2 pixel)
{
    if (pixel.x < 0 || pixel.y < 0)
        return false;

    uint2 dot = uint2(pixel) / DotPixels;
    if (dot.x < TextStart.x || dot.y < TextStart.y)
        return false;

    uint2 inText = dot - TextStart;
    uint index = inText.x / CellWidth;
    uint2 inCell = uint2(inText.x % CellWidth, inText.y);
    uint length = LoadLine(line);
    if (index >= length)
        return false;

    uint word = LoadWord(line * LineBytes + 4u + (index >> 2u) * 4u);
    uint code = (word >> ((index & 3u) * 8u)) & 0xFFu;
    return IsFontDot(code, inCell);
}

// One triangle over the whole window. The pass's scissor keeps it to the banner's lines.
[shader("vertex")]
float4 DrawFailureBannerVertex(uint index : SV_VertexID) : SV_Position
{
    float2 corner = float2(float((index << 1u) & 2u), float(index & 2u));
    return float4(corner * 2.0 - 1.0, 0.0, 1.0);
}

[shader("pixel")]
float4 DrawFailureBannerPixel(float4 position : SV_Position) : SV_Target0
{
    int2 pixel = int2(position.xy);
    int lineHeight = int(DotPixels * LineHeight);
    uint line = uint(pixel.y / lineHeight);
    int2 inLine = int2(pixel.x, pixel.y - int(line) * lineHeight);

    if (line >= banner.lines)
        discard;

    if (IsTextPixel(line, inLine))
        return float4(1.0, 1.0, 1.0, 1.0);

    if (IsTextPixel(line, inLine - 1))
        return float4(0.0, 0.0, 0.0, 1.0);

    float pulse = 0.55 + 0.45 * sin(TwoPi * PulsesPerSecond * asfloat(banner.timeBits));
    return float4(Red * pulse, 1.0);
}
