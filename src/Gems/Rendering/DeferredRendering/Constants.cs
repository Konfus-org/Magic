using System.Numerics;
using System.Runtime.InteropServices;
using Magic.Graphics.Graph;
using Magic.Graphics.Worlds;

namespace Magic.DeferredRendering;

/// <summary>
/// The twin of <c>EnvironmentLightConstants</c> in <c>DeferredRendering/EnvironmentLight.slang</c>: the environment's
/// light that the shading reads (<see cref="EnvironmentLight.Constants"/>).
/// </summary>
[StructLayout(LayoutKind.Sequential, Pack = 4)]
public record struct EnvironmentLightConstants
{
    public uint DiffuseEnvironmentMap;
    public uint EnvironmentMapSampler;
    public uint DiffuseFaceSize;
    public uint SpecularFaceSize;
    public uint SmallestSpecularMipLevelForView;
    public float IntensityForView;
    public SpecularLevels SpecularEnvironmentMaps;
}

/// <summary>
/// The twin of <c>ShadingConstants</c> in <c>DeferredRendering/Shading.slang</c>: what each pass of the shading of a
/// view reads. It starts with Core's <see cref="DrawConstants"/>, which the vertex stage reads.
/// </summary>
[StructLayout(LayoutKind.Sequential, Pack = 4)]
public record struct ShadingConstants
{
    public DrawConstants Draw;
    public uint Lights;

    /// <summary>
    /// The debug view that the shading draws in place of the light (<see cref="SurfaceDebugView.ShaderView"/>), 0
    /// for none.
    /// </summary>
    public uint DebugView;
    public uint Environment;
    public uint TransmissionBackground;
    public uint TransmissionDepth;
    public uint TransmissionSampler;

    /// <summary>
    /// The image of the part of the environment's light that reaches each surface
    /// (<see cref="SurfaceImages.EnvironmentVisibility"/>).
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
    /// The image of the part of the directional light that reaches each surface
    /// (<see cref="SurfaceImages.DirectionalVisibility"/>).
    /// </summary>
    public ImageRef DirectionalVisibility;

    /// <summary>
    /// The image of the shadows of the point, spot and rect lights at each surface
    /// (<see cref="SurfaceImages.LocalLightVisibility"/>).
    /// </summary>
    public ImageRef LocalLightVisibility;

    /// <summary>
    /// The image of the occlusion of each surface (<see cref="SurfaceImages.SurfaceOcclusion"/>).
    /// </summary>
    public ImageRef SurfaceOcclusion;

    /// <summary>
    /// The constants of the light of the reflections of smooth surfaces (<see cref="ReflectionLight"/>), 0 for none.
    /// </summary>
    public uint Reflections;

    /// <summary>
    /// The distances to what the light of the reflections shows (<see cref="ReflectionLight.Distances"/>).
    /// </summary>
    public uint ReflectionsDistances;

    /// <summary>
    /// The point in the world that the light of the reflections was drawn from (<see cref="ReflectionLight.Centre"/>).
    /// </summary>
    public Vector3 ReflectionsCentre;

    /// <summary>
    /// The perceptual roughness at which the light of the reflections starts to fade into the sky's.
    /// </summary>
    public float ReflectionsFadeRoughness;

    /// <summary>
    /// The perceptual roughness from which a surface takes the sky's light alone.
    /// </summary>
    public float ReflectionsMaxRoughness;

    /// <summary>
    /// The time of the app in seconds, which a failure flashes by.
    /// </summary>
    public float TimeSec;

    /// <summary>
    /// The depth of the view's prepass, which the shading reads.
    /// </summary>
    public uint Depth;

    /// <summary>
    /// The normal of the view's prepass, with the instance's porous flag in the alpha.
    /// </summary>
    public uint Normal;

    /// <summary>
    /// The base colour of the view's prepass, with the roughness in the alpha.
    /// </summary>
    public uint Albedo;

    /// <summary>
    /// The reflectance, metallic and occlusion of the view's prepass, with the diffuse transmission in the alpha.
    /// </summary>
    public uint Metallic;

    /// <summary>
    /// The emissive light of the view's prepass, with the exposure.
    /// </summary>
    public uint Emission;
}

/// <summary>
/// The twin of <c>TransparencyConstants</c> in <c>DeferredRendering/Layers.slang</c>: the transparency list of a view
/// and its layers, which the renderer fills and <see cref="GBuffer.Layers"/> holds.
/// </summary>
[StructLayout(LayoutKind.Sequential, Pack = 4)]
public record struct TransparencyConstants
{
    public uint Width;
    public uint Height;
    public uint RowCapacity;
    public uint TilesX;
    public uint Heads;
    public uint Rows;
    public uint Counters;
    public uint TileCounts;
    public uint Tiles;
    public uint Layers;
}

/// <summary>
/// The twin of <c>FilteringConstants</c> in <c>DeferredRendering/EnvironmentFilter.slang</c>: Bevy's
/// <c>FilteringConstants</c>, with the heap ids and the sizes of the filter's input and output.
/// </summary>
[StructLayout(LayoutKind.Sequential, Pack = 4)]
internal record struct FilteringConstants
{
    public uint SampleCount;
    public float Roughness;
    public uint InputTexture;
    public uint InputSampler;
    public uint InputFaceSize;
    public uint InputLevels;
    public uint OutputTexture;
    public uint OutputFaceSize;
}
