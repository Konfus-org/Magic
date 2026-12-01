using System.ComponentModel;
using Magic.Configuration;

namespace Magic.AmbientOcclusion;

/// <summary>
/// How XeGTAO finds the ambient occlusion: its <c>GTAOSettings</c>, with XeGTAO's defaults.
/// </summary>
[Category("AmbientOcclusion")]
public sealed class AmbientOcclusionSettings : ISettings
{
    /// <summary>
    /// The metres of the sphere around a point in which a surface occludes its ambient light, in view space. XeGTAO
    /// expects 0.01 to 1000 and more, by the scene.
    /// </summary>
    public float Radius { get; set; } = 0.5f;

    /// <summary>
    /// What <see cref="Radius"/> is multiplied by, against the biases of the screen. XeGTAO tuned it against a ray
    /// traced reference, and expects 0.3 to 3.
    /// </summary>
    public float RadiusMultiplier { get; set; } = 1.457f;

    /// <summary>
    /// The part of the radius, at its outer edge, over which a sample counts less and less. XeGTAO expects 0 to 1.
    /// </summary>
    public float FalloffRange { get; set; } = 0.615f;

    /// <summary>
    /// How the samples along a slice spread: 1 is even, and more puts more of them near the centre, where small
    /// crevices are. XeGTAO expects 1 to 3.
    /// </summary>
    public float SampleDistributionPower { get; set; } = 2;

    /// <summary>
    /// How much less the samples behind the centre count, against the thin objects that a depth buffer makes thick.
    /// XeGTAO expects 0 to 0.7.
    /// </summary>
    public float ThinOccluderCompensation { get; set; }

    /// <summary>
    /// The power that the visibility is raised to. XeGTAO expects 0.5 to 5.
    /// </summary>
    public float FinalValuePower { get; set; } = 2.2f;

    /// <summary>
    /// How soon the samples read smaller levels of the depth: more is faster, but less stable from frame to frame and
    /// with thin objects. XeGTAO expects 2 to 6.
    /// </summary>
    public float DepthMipSamplingOffset { get; set; } = 3.3f;

    /// <summary>
    /// The passes of the blur that keeps to the edges: 0 for none, 1 sharp, 2 medium and 3 soft.
    /// </summary>
    public int DenoisePasses { get; set; } = 1;
}
