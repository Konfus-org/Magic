namespace Magic.ProbeReflections;

/// <summary>
/// The size and the smoothness of the cubes of the reflection probes.
/// </summary>
public sealed class ProbeReflectionsSettings
{
    /// <summary>
    /// Texels along an edge of a face of a cube: a power of two, from 2 to 2048, because the six faces lie
    /// side by side in one image.
    /// </summary>
    /// <remarks>
    /// <para>
    /// 128 is the lower-end value of Godot's setting rendering/reflections/reflection_atlas/reflection_size
    /// (https://github.com/godotengine/godot, commit 1c20993ef3873430525f437aba20de7a7996c312,
    /// servers/rendering/rendering_server.cpp: 256 on desktop, 128 on mobile; MIT). Magic takes the lower value because
    /// the cost is six capture views of <see cref="Supersampling"/> times this size, one a frame, and the filter's mip
    /// chain of the cube. The probes are for the rough reflection of the sky and the nearby scene, so a face of 128
    /// texels (about 0.7 degrees a texel) is enough.
    /// </para>
    /// <para>
    /// Another value rounds up to a power of two. A change draws each cube again, and until then its probe gives no
    /// light.
    /// </para>
    /// </remarks>
    public int CubeFaceSize { get; set; } = 128;

    /// <summary>
    /// How many times larger than a face a capture view draws along each edge, from 1 to 4.
    /// </summary>
    /// <remarks>
    /// The copy averages each block of texels into one, which smooths the steps of the edges: a capture view has no
    /// temporal anti-aliasing. 2 is the least that averages. It is Magic's own value, and no engine's default holds it:
    /// the copy is a box filter, so 2 gives four samples for each texel at four times the cost of a capture view, and a
    /// larger value costs more for a small gain on a cube that the filter blurs. A change holds from the next face that
    /// a probe draws.
    /// </remarks>
    public int Supersampling { get; set; } = 2;
}
