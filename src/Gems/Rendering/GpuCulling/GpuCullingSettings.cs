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
    /// How much coarser a caster may be in a shadow map than <see cref="LodPixelError"/> lets it be on screen, as a
    /// factor on the texels or pixels that its level may be off by: 2 is about one level coarser. It moves the switch to
    /// a caster's impostor by the same factor. A shadow is softened
    /// by its filter and seen only as an outline, so a coarser caster draws the same shadow, as Unreal Engine's
    /// <c>r.Shadow.FarShadowStaticMeshLODBias</c> coarsens the casters of its far shadows. It applies to every caster
    /// in every shadow view; 1 draws the camera's detail.
    /// </summary>
    public float ShadowLodBias { get; set; } = 2;

    /// <summary>
    /// How much a mesh's impostor may be magnified before the mesh draws itself: a mesh draws as its impostor while its
    /// bounding sphere covers fewer pixels than this many times the texels of a view of its impostor's atlas. 1 never
    /// magnifies an impostor; a larger value switches every mesh that has an impostor to it nearer the camera. The shadow
    /// maps never magnify an impostor: their switch follows their texels and <see cref="ShadowLodBias"/>.
    /// </summary>
    public float ImpostorMagnification { get; set; } = 1;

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
