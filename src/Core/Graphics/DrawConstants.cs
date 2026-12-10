using System.Runtime.InteropServices;

namespace Magic.Graphics;

/// <summary>
/// The twin of <c>DrawConstants</c> in <c>Shading/Mesh.slang</c>: what each draw of a view reads.
/// </summary>
[StructLayout(LayoutKind.Sequential, Pack = 4)]
public record struct DrawConstants
{
    public uint View;
    public uint Lights;
    public uint Scene;
    public uint DebugView;
    public uint Environment;
    public uint TransmissionBackground;
    public uint TransmissionDepth;
    public uint TransmissionSampler;
    public uint FrameCount;

    /// <summary>
    /// The image of the part of the environment's light that reaches each surface (<see cref="SurfaceImages.EnvironmentVisibility"/>).
    /// </summary>
    public ImageRef EnvironmentVisibility;

    /// <summary>
    /// The image of the ambient light of each surface (<see cref="SurfaceImages.AmbientLight"/>).
    /// </summary>
    public ImageRef AmbientLight;

    /// <summary>
    /// The image of the floor of the ambient light of each surface (<see cref="SurfaceImages.AmbientFloor"/>).
    /// </summary>
    public ImageRef AmbientFloor;

    /// <summary>
    /// The image of the part of the directional light that reaches each surface (<see cref="SurfaceImages.DirectionalVisibility"/>).
    /// </summary>
    public ImageRef DirectionalVisibility;

    /// <summary>
    /// The image of the shadows of the point and spot lights at each surface (<see cref="SurfaceImages.LocalLightVisibility"/>).
    /// </summary>
    public ImageRef LocalLightVisibility;

    /// <summary>
    /// The image of the occlusion of each surface (<see cref="SurfaceImages.SurfaceOcclusion"/>).
    /// </summary>
    public ImageRef SurfaceOcclusion;

    /// <summary>
    /// The time of the app in seconds, which a failure flashes by.
    /// </summary>
    public float TimeSec;

    /// <summary>
    /// The slots of the view's lists of draws, <see cref="DrawLists.Slots"/>: the instance that each instance id of a
    /// draw draws.
    /// </summary>
    public uint InstanceSlots;

    /// <summary>
    /// The depth of the view's prepass, which the shading reads.
    /// </summary>
    public uint Depth;

    /// <summary>
    /// The normals of the view's prepass, with the instance's porous flag in the alpha.
    /// </summary>
    public uint Normals;

    /// <summary>
    /// The base colour and roughness of the view's prepass.
    /// </summary>
    public uint SurfaceBase;

    /// <summary>
    /// The reflectance, metallic and occlusion of the view's prepass.
    /// </summary>
    public uint SurfaceProperties;
}
