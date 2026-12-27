// The font of a failure's text: the banner over the window (FailureBanner.slang) and the text on a surface
// (World/Failures.slang) draw it. The module imports nothing and is in Core's assembly with the banner, at
// the asset path Shaders/Core/Font.slang, so the banner builds when another module does not or when no shader file is
// found.
module "Magic/Core/Font";

// The font: Magic's own 5 by 7 dot table (no outside font file or table is the source of it): printable ASCII from code
// 32, each character 5 by 7 dots, bit = row * 5 + column from the top left, bits 0 to 31 in x and 32 to 34 in y.
static const uint FirstCode = 32u;
static const uint LastCode = 126u;
static const uint2 Font[95] = {
    uint2(0x00000000u, 0u), uint2(0x00421084u, 1u), uint2(0x0000014Au, 0u), uint2(0x95F57D4Au, 2u), //  !"#
    uint2(0x1F4717C4u, 1u), uint2(0x32222263u, 6u), uint2(0x93511526u, 5u), uint2(0x00000084u, 0u), // $%&'
    uint2(0x08210888u, 2u), uint2(0x88842082u, 0u), uint2(0x09575480u, 0u), uint2(0x084F9080u, 0u), // ()*+
    uint2(0x88600000u, 0u), uint2(0x00070000u, 0u), uint2(0x8C000000u, 1u), uint2(0x42222210u, 0u), // ,-./
    uint2(0xA33AE62Eu, 3u), uint2(0x884210C4u, 3u), uint2(0xC444422Eu, 7u), uint2(0xA304111Fu, 3u), // 0123
    uint2(0x11F4A988u, 2u), uint2(0xA3083C3Fu, 3u), uint2(0xA317844Cu, 3u), uint2(0x8422221Fu, 0u), // 4567
    uint2(0xA317462Eu, 3u), uint2(0x910F462Eu, 1u), uint2(0x0C6018C0u, 0u), uint2(0x886018C0u, 0u), // 89:;
    uint2(0x08208888u, 2u), uint2(0x01F07C00u, 0u), uint2(0x88882082u, 0u), uint2(0x0044422Eu, 1u), // <=>?
    uint2(0xAB5B422Eu, 3u), uint2(0x631FC62Eu, 4u), uint2(0xE317C62Fu, 3u), uint2(0xA210862Eu, 3u), // @ABC
    uint2(0xD318C527u, 1u), uint2(0xC217843Fu, 7u), uint2(0x4217843Fu, 0u), uint2(0xA31E862Eu, 7u), // DEFG
    uint2(0x631FC631u, 4u), uint2(0x8842108Eu, 3u), uint2(0x9284211Cu, 1u), uint2(0x52519531u, 4u), // HIJK
    uint2(0xC2108421u, 7u), uint2(0x631AD771u, 4u), uint2(0x639ACE31u, 4u), uint2(0xA318C62Eu, 3u), // LMNO
    uint2(0x4217C62Fu, 0u), uint2(0x9358C62Eu, 5u), uint2(0x5257C62Fu, 4u), uint2(0xE107043Eu, 3u), // PQRS
    uint2(0x0842109Fu, 1u), uint2(0xA318C631u, 3u), uint2(0x1518C631u, 1u), uint2(0xAB5AC631u, 2u), // TUVW
    uint2(0x62A22A31u, 4u), uint2(0x08422A31u, 1u), uint2(0xC222221Fu, 7u), uint2(0x8421084Eu, 3u), // XYZ[
    uint2(0x20820820u, 0u), uint2(0x9084210Eu, 3u), uint2(0x00004544u, 0u), uint2(0xC0000000u, 7u), // backslash ]^_
    uint2(0x00000082u, 0u), uint2(0xA3E83800u, 7u), uint2(0xE319B421u, 3u), uint2(0xA210B800u, 3u), // `abc
    uint2(0xA31CDA10u, 7u), uint2(0x83F8B800u, 3u), uint2(0x84238A4Cu, 0u), uint2(0xA1E8C7C0u, 3u), // defg
    uint2(0x6319B421u, 4u), uint2(0x88421804u, 3u), uint2(0x92843008u, 1u), uint2(0x4A32A421u, 2u), // hijk
    uint2(0x88421086u, 3u), uint2(0x635AAC00u, 4u), uint2(0x6319B400u, 4u), uint2(0xA318B800u, 3u), // lmno
    uint2(0x42F8BC00u, 0u), uint2(0x21ECD800u, 4u), uint2(0x4219B400u, 0u), uint2(0xE0E0B800u, 3u), // pqrs
    uint2(0x24211C42u, 3u), uint2(0xB318C400u, 5u), uint2(0x1518C400u, 1u), uint2(0xAB58C400u, 2u), // tuvw
    uint2(0x54454400u, 4u), uint2(0xA1E8C400u, 3u), uint2(0xC4447C00u, 7u), uint2(0x08411088u, 2u), // xyz{
    uint2(0x08421084u, 1u), uint2(0x88441082u, 0u), uint2(0x008A8800u, 0u),                         // |}~
};

// How a failure's text is drawn: the pixels that a dot covers, the width of a character's cell in dots, and how often
// the colour behind the text flashes, in pulses a second.
public static const uint DotPixels = 2u;
public static const uint CellWidth = 6u;
public static const float PulsesPerSecond = 1.5;

// Whether the font has a dot at `dot` of the cell of the character `code`, counted from the cell's top left. A dot
// outside the 5 by 7 dots is empty, and a code outside the font has no dot.
public bool IsFontDot(uint code, uint2 dot)
{
    if (dot.x >= 5u || dot.y >= 7u || code < FirstCode || code > LastCode)
        return false;

    uint2 glyph = Font[code - FirstCode];
    uint bit = dot.y * 5u + dot.x;
    return (((bit < 32u) ? (glyph.x >> bit) : (glyph.y >> (bit - 32u))) & 1u) != 0u;
}
