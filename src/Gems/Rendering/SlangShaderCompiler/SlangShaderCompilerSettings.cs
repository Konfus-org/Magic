using Magic.Projects;

namespace Magic.SlangShaderCompiler;

/// <summary>
/// How shaders compile.
/// </summary>
public sealed class SlangShaderCompilerSettings
{
    /// <summary>
    /// How hard the compiler optimizes shaders, trading the time a load spends compiling against how fast they run on
    /// the GPU: None compiles quickest, High and Maximal run quickest.
    /// </summary>
    /// <remarks>
    /// Each level is cached apart, so a level not used before compiles every shader once. The default is High in each
    /// configuration, so that a Debug run draws with the shaders that a release draws with. Set None to compile quicker
    /// while you edit shaders.
    /// </remarks>
    [Restart]
    public ShaderOptimization ShaderOptimization { get; set; } = ShaderOptimization.High;

    /// <summary>
    /// The most compiles and reflections that run at the same time, each on a compiler of its own, from 1.
    /// </summary>
    /// <remarks>
    /// A run uses at most half of the processor's threads. Each compiler holds a session of a few hundred megabytes, so
    /// more of them load the shaders of a cold start sooner and take more memory.
    /// </remarks>
    [Restart]
    public int MaxCompilers { get; set; } = 4;
}
