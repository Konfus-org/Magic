using System.Numerics;
using System.Runtime.InteropServices;
using Magic.Ecs.Components;

namespace Magic.PostProcessing;

/// <summary>
/// The twin of <c>GpuAmbiance</c> in <c>PostProcessing/Surfaces.slang</c>: the values of an <see cref="Ambiance"/>,
/// as the params of a point effect row.
/// </summary>
[StructLayout(LayoutKind.Sequential, Pack = 4)]
internal record struct GpuAmbiance
{
    public Vector3 Color;
    public float Luminance;
    public float Share;
    public float Floor;
    public float Ceiling;

    public static GpuAmbiance Create(in Ambiance ambiance) =>
        new()
        {
            Color = new Vector3(ambiance.Color.R, ambiance.Color.G, ambiance.Color.B),
            Luminance = ambiance.Luminance,
            Share = ambiance.Share,
            Floor = ambiance.Floor,
            Ceiling = ambiance.Ceiling,
        };
}
