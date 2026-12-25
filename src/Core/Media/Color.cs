namespace Magic.Media;

/// <summary>
/// A linear colour with straight alpha, written in a file as <c>{ "r": 1, "g": 0.5, "b": 0, "a": 1 }</c>.
/// </summary>
/// <remarks>
/// A channel can be more than 1, for light that is brighter than white.
/// </remarks>
public readonly record struct Color(float R, float G, float B, float A = 1)
{
    /// <summary>
    /// The sRGB value, from 0 to 1, of the channel <paramref name="linear"/>, which is held to 0 to 1 first.
    /// </summary>
    /// <remarks>
    /// The curve and its constants: IEC 61966-2-1:1999, "Default RGB colour space - sRGB". It is <c>EncodeSrgb</c> in
    /// <c>Core/Output.slang</c>.
    /// </remarks>
    public static float EncodeSrgb(float linear)
    {
        float value = Math.Clamp(linear, 0, 1);

        return value <= 0.0031308f ? value * 12.92f : (1.055f * MathF.Pow(value, 1 / 2.4f)) - 0.055f;
    }
}
