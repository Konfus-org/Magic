using System.Collections.Immutable;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Magic.Assets;

namespace Magic.Graphics;

/// <summary>
/// Packs values into the words that shaders read, packs a shader struct's row
/// from its params, and reads values back from a cache's bytes.
/// </summary>
/// <remarks>
/// It holds no state, and allocates only in <see cref="Read{T}"/>.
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
    public static GpuPacked Pack<TParams>(ImmutableArray<ShaderField> fields, TParams source, Span<uint> words)
        where TParams : struct, IGpuParams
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

                GpuState got = source.GetTexture(param, out uint id, out uint sampler);
                PackTexture(fields, field.Name, id, sampler, words);
                if (got == GpuState.Failed && failedTexture == 0)
                    failedTexture = texture;
                else if (got == GpuState.Loading)
                    state = GpuState.Loading;

                continue;
            }

            // PROTO: a param that sets a colour fills the field from it, and one that sets none from its vector.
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
    }

    /// <summary>
    /// Reads the first <paramref name="count"/> values of <paramref name="bytes"/>, in native byte order, and moves
    /// <paramref name="bytes"/> past them.
    /// </summary>
    public static ImmutableArray<T> Read<T>(ref ReadOnlySpan<byte> bytes, int count)
        where T : struct
    {
        int length = count * Unsafe.SizeOf<T>();
        ImmutableArray<T> items = [.. MemoryMarshal.Cast<byte, T>(bytes[..length])];
        bytes = bytes[length..];

        return items;
    }

    /// <summary>
    /// Writes a texture's heap id into the field <paramref name="name"/> of <paramref name="words"/>, and its sampler's
    /// into the <c>SamplerRef</c> field named for it with "Sampler" after.
    /// </summary>
    private static void PackTexture(
        ImmutableArray<ShaderField> fields,
        string name,
        uint texture,
        uint sampler,
        Span<uint> words
    )
    {
        foreach (ShaderField field in fields)
        {
            if (field.Name == name)
                words[(int)field.Offset / 4] = texture;
            else if (field.Struct == "SamplerRef" && IsSamplerOf(field.Name, name))
                words[(int)field.Offset / 4] = sampler;
        }

        static bool IsSamplerOf(string field, string texture) =>
            field.Length == texture.Length + "Sampler".Length
            && field.StartsWith(texture, StringComparison.Ordinal)
            && field.EndsWith("Sampler", StringComparison.Ordinal);
    }
}

/// <summary>
/// What <see cref="GpuPacker.Pack{TParams}"/> packed: whether its textures are on the GPU, the id of the first texture
/// that failed, 0 for none, and the first field that no param fits, null for none.
/// </summary>
public readonly record struct GpuPacked(GpuState State, ulong FailedTexture, string? Misfit);
