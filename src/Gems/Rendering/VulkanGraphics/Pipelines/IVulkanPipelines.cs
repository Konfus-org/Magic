using Magic.Graphics.Api;
using Magic.Graphics.Shaders;
using Magic.Utils;

namespace Magic.VulkanGraphics.Pipelines;

/// <summary>
/// Builds the pipelines that <see cref="VulkanShaders"/> asks for on the GPU.
/// </summary>
internal interface IVulkanPipelines
{
    /// <summary>
    /// How many pipelines it holds.
    /// </summary>
    int Count { get; }

    /// <summary>
    /// Builds the pipeline of the compute entry <paramref name="compute"/>, named <paramref name="name"/> for the
    /// debugger.
    /// </summary>
    Result<VulkanPipeline> Create(CompiledShader compute, string name);

    /// <summary>
    /// Builds the pipeline that draws with <paramref name="shaders"/> into targets of <paramref name="colorFormats"/>
    /// and <paramref name="depthFormat"/>. Any thread.
    /// </summary>
    /// <param name="vertex">The compiled vertex entry of <paramref name="shaders"/>.</param>
    /// <param name="pixel">The compiled pixel entry of <paramref name="shaders"/>.</param>
    /// <param name="shaders">How the pipeline tests depth, blends, culls and clamps depth, and its name.</param>
    /// <param name="colorFormats">The color targets it draws into, in order; none for a depth-only draw.</param>
    /// <param name="depthFormat">The depth target it draws into; <see cref="GpuFormat.Unknown"/> for none.</param>
    Result<VulkanPipeline> Create(
        CompiledShader vertex,
        CompiledShader pixel,
        in DrawShaders shaders,
        ReadOnlySpan<GpuFormat> colorFormats,
        GpuFormat depthFormat
    );
}
