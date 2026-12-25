using System.Collections.Immutable;
using System.Linq;
using System.Numerics;
using Magic.Debugging;
using Magic.Media;

namespace Magic.Graphics.Output;

/// <summary>
/// The colours of the picture as the window shows it, which the renderer reads. Game thread.
/// </summary>
public sealed class OutputSettings
{
    /// <summary>
    /// The most colours that a palette holds.
    /// </summary>
    public const int MaxPaletteColors = PaletteColors.Capacity;

    /// <summary>
    /// The bits of each of red, green and blue, 1 to 8. Under 8, the colours show bands. A value out of the range
    /// becomes the nearest value in it, with a warning.
    /// </summary>
    public int ColorBits
    {
        get;
        set
        {
            field = Math.Clamp(value, 1, 8);
            if (field != value)
                Log.Warn($"Rendering.Output.ColorBits is 1 to 8, so {value} becomes {field}.");
        }
    } = 8;

    /// <summary>
    /// How long the cover of a load takes to fade in or out, in seconds. With 0 it changes at once.
    /// </summary>
    public float CoverFadeSec
    {
        get;
        set => field = Math.Max(value, 0);
    } = 0.4f;

    /// <summary>
    /// Whether a pattern of pixels takes the place of the bands of few colour bits or of a palette.
    /// </summary>
    public bool Dithering { get; set; }

    /// <summary>
    /// The colours that the picture can show, 64 at most: each pixel takes the nearest of them. Empty for each colour.
    /// With a palette, the colour bits do nothing. Each colour after the first 64 is left out, with an error.
    /// </summary>
    public ImmutableArray<Color> Palette
    {
        get;
        set
        {
            field = value.IsDefault ? [] : value;
            if (field.Length > MaxPaletteColors)
            {
                Log.Error(
                    $"Rendering.Output.Palette holds {MaxPaletteColors} colours at most, so the last {field.Length - MaxPaletteColors} are left out."
                );
                field = field[..MaxPaletteColors];
            }

            Encoded = [.. field.Select(Encode)];
            EncodedStep = GetStep(Encoded);
        }
    } = [];

    /// <summary>
    /// The colours of <see cref="Palette"/> that the output shows, each encoded for the screen.
    /// </summary>
    internal ImmutableArray<Vector4> Encoded { get; private set; } = [];

    /// <summary>
    /// The step between the colours of <see cref="Encoded"/>, which is how far the dithering moves a colour: the mean
    /// distance from each colour to the colour nearest to it. It is 0 with fewer than two colours.
    /// </summary>
    /// <remarks>
    /// For colours on a grid, it is the step of the grid, as the dithering of few colour bits uses.
    /// </remarks>
    internal float EncodedStep { get; private set; }

    // The sRGB colour of a linear colour, as EncodeSrgb in Core/Output.slang: the output compares the colours as the
    // screen shows them.
    private static Vector4 Encode(Color color) =>
        new(EncodeChannel(color.R), EncodeChannel(color.G), EncodeChannel(color.B), 1);

    private static float GetStep(ImmutableArray<Vector4> colors)
    {
        if (colors.Length < 2)
            return 0;

        float total = 0;
        for (int i = 0; i < colors.Length; i++)
        {
            float nearest = float.MaxValue;
            for (int j = 0; j < colors.Length; j++)
            {
                if (j != i)
                    nearest = MathF.Min(nearest, Vector4.DistanceSquared(colors[i], colors[j]));
            }

            total += MathF.Sqrt(nearest);
        }

        return total / colors.Length;
    }

    private static float EncodeChannel(float linear)
    {
        float value = Math.Clamp(linear, 0, 1);

        return value <= 0.0031308f ? value * 12.92f : (1.055f * MathF.Pow(value, 1 / 2.4f)) - 0.055f;
    }
}
