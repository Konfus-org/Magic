using System.Runtime.InteropServices;

namespace Magic.ScreenSpaceReflections;

/// <summary>
/// The twin of <c>ScreenSpaceReflectionsSettings</c> in <c>ScreenSpaceReflections/Ssr.slang</c>: Bevy's
/// <c>ScreenSpaceReflectionsUniform</c>, without the members that the shader does not read.
/// </summary>
[StructLayout(LayoutKind.Sequential, Pack = 4)]
internal record struct ScreenSpaceReflectionsSettings
{
    public float MinPerceptualRoughness;
    public float MinPerceptualRoughnessFullyActive;
    public float MaxPerceptualRoughnessStartsToFade;
    public float MaxPerceptualRoughness;
    public float Thickness;
    public uint LinearSteps;
    public uint BisectionSteps;
}
