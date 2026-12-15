using Magic.Graphics.Output;

namespace Magic.DeferredRendering;

/// <summary>
/// A debug view that the renderer's shading draws in place of the light. A gem that writes an image of
/// <see cref="SurfaceImages"/> registers one to show its image.
/// </summary>
/// <param name="Owner">The gem that owns the view, as the project lists it.</param>
/// <param name="Name">Its name in its gem, unique there.</param>
/// <param name="Summary">What it shows, in one sentence.</param>
/// <param name="ShaderView">Its number in the <c>DebugView</c> of <c>DeferredRendering/GBuffer.slang</c>.</param>
/// <param name="Mode">
/// How the output shows it as it is: <see cref="OutputMode.Display"/> for a colour, <see cref="OutputMode.RawValue"/>
/// for a value, which a tool reads back with no curve. Null for light, which goes through the post effects as the
/// picture does.
/// </param>
public sealed record SurfaceDebugView(string Owner, string Name, string Summary, uint ShaderView, OutputMode? Mode)
    : DebugView(Owner, Name, Summary)
{
    // The numbers of the shaders' DebugView.
    public const uint Albedo = 1;
    public const uint Normal = 2;
    public const uint Roughness = 3;
    public const uint Metalness = 4;
    public const uint Occlusion = 5;
    public const uint IndirectDiffuse = 6;
    public const uint Emissive = 7;
    public const uint Unlit = 8;
    public const uint LightingOnly = 9;
    public const uint EnvironmentVisibility = 10;
    public const uint SurfaceOcclusion = 12;
    public const uint BentNormal = 13;
    public const uint DirectionalVisibility = 15;
}
