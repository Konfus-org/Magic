using System.Collections.Immutable;
using Magic.Media;

namespace Magic.Graphics;

/// <summary>
/// Packs a shader struct's row from a material's params, into the words that shaders read.
/// </summary>
/// <remarks>
/// It holds no state and does not allocate.
/// </remarks>
public static class GpuPacker
{
    /// <summary>
    /// Packs the params of <paramref name="source"/> into <paramref name="words"/>, each into the field of
    /// <paramref name="fields"/> that it names.
    /// </summary>
    /// <remarks>
    /// A texture's heap id goes into its <c>TextureRef</c> field, and its sampler's into the <c>SamplerRef</c> field
    /// named for it with "Sampler" after. A texture given to a field that is no texture, or numbers to one that is,
    /// fits nothing and leaves the field as it was. A field that no param sets stays as it was.
    /// </remarks>
    /// <returns>
    /// Loading while a texture loads, the first texture that failed, which packs as none, and the first field that no
    /// param fits.
    /// </returns>
    public static GpuPacked Pack(ImmutableArray<ShaderField> fields, in MaterialParams source, Span<uint> words)
    {
        GpuState state = GpuState.Ready;
        ulong failedTexture = 0;
        string? misfit = null;
        foreach (ShaderField field in fields)
        {
            if (!source.TryGetParam(field.Name, out MaterialParam? param))
                continue;

            bool isTexture = field.Struct == "TextureRef";
            bool isColor = param.R != 0 || param.G != 0 || param.B != 0 || param.A != 0;
            bool hasNumbers = param.X != 0 || param.Y != 0 || param.Z != 0 || param.W != 0 || isColor;
            ulong texture =
                param.RenderTexture != Handle<RenderTexture>.None ? param.RenderTexture.Id : param.Texture.Id;
            if (isTexture ? texture == 0 && hasNumbers : texture != 0)
            {
                misfit ??= field.Name;

                continue;
            }

            if (isTexture)
            {
                if (texture == 0)
                    continue;

                // The texture's heap id goes into its field, and its sampler's into the SamplerRef field named for it.
                GpuState got = source.Textures(param, out uint id, out uint sampler);
                foreach (ShaderField other in fields)
                {
                    if (other.Name == field.Name)
                        words[(int)other.Offset / 4] = id;
                    else if (other.Struct == "SamplerRef" && IsSamplerOf(other.Name, field.Name))
                        words[(int)other.Offset / 4] = sampler;
                }

                if (got == GpuState.Failed && failedTexture == 0)
                    failedTexture = texture;
                else if (got == GpuState.Loading)
                    state = GpuState.Loading;

                continue;
            }

            // A param that sets a colour fills the field from its RGBA, and one that sets no colour from its XYZW.
            Span<uint> into = words.Slice((int)field.Offset / 4, (int)field.Size / 4);
            ReadOnlySpan<float> values = isColor
                ? [param.R, param.G, param.B, param.A]
                : [param.X, param.Y, param.Z, param.W];
            for (int i = 0; i < into.Length && i < values.Length; i++)
            {
                into[i] = BitConverter.SingleToUInt32Bits(values[i]);
            }
        }

        return new GpuPacked(state, failedTexture, misfit);

        static bool IsSamplerOf(string field, string texture) =>
            field.Length == texture.Length + "Sampler".Length
            && field.StartsWith(texture, StringComparison.Ordinal)
            && field.EndsWith("Sampler", StringComparison.Ordinal);
    }
}

/// <summary>
/// What <see cref="GpuPacker.Pack"/> packed: whether its textures are on the GPU, the id of the first texture
/// that failed, 0 for none, and the first field that no param fits, null for none.
/// </summary>
public readonly record struct GpuPacked(GpuState State, ulong FailedTexture, string? Misfit);
