using System.ComponentModel;
using Magic.Configuration;

namespace Magic.GpuCulling;

/// <summary>
/// How the culling picks the level of detail of each instance.
/// </summary>
[Category("GpuCulling")]
public sealed class GpuCullingSettings : ISettings
{
    /// <summary>
    /// The most pixels on screen that a level of detail may be off from its mesh. A larger value picks coarser levels
    /// nearer the camera.
    /// </summary>
    public float LodPixelError { get; set; } = 1;

    /// <summary>
    /// Keeps in each shadow view only the casters whose shadow can fall on a surface that the camera sees (Bittner et
    /// al., "Shadow Caster Culling for Efficient Shadow Mapping", I3D 2011). Off draws every caster in a view's frustum.
    /// </summary>
    public bool CullsCastersByReceivers { get; set; } = true;

    /// <summary>
    /// The pixels from one pixel of the camera's depth that marks the receivers of <see cref="CullsCastersByReceivers"/>
    /// to the next, along each axis: 1 marks every pixel, and 2 every second one, a quarter of the work. A larger step
    /// can miss a receiver that is thinner than the step, which then takes no shadow from a caster that only it sees.
    /// </summary>
    public int ReceiverPixelStep { get; set; } = 2;
}
