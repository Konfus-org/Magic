using Magic.Graphics.Graph;

namespace Magic.DeferredRendering;

/// <summary>
/// The images of <see cref="SurfaceImages"/> that the shading of a view reads.
/// </summary>
internal readonly record struct ShadingImages(
    ImageRef EnvironmentVisibility,
    ImageRef AmbientLight,
    ImageRef AmbientFloor,
    ImageRef DirectionalVisibility,
    ImageRef LocalLightVisibility,
    ImageRef SurfaceOcclusion
)
{
    public static ShadingImages Read(RenderGraph graph) =>
        new(
            graph.Read(SurfaceImages.EnvironmentVisibility),
            graph.Read(SurfaceImages.AmbientLight),
            graph.Read(SurfaceImages.AmbientFloor),
            graph.Read(SurfaceImages.DirectionalVisibility),
            graph.Read(SurfaceImages.LocalLightVisibility),
            graph.Read(SurfaceImages.SurfaceOcclusion)
        );

    /// <summary>
    /// Declares the reads of the images on <paramref name="pass"/>.
    /// </summary>
    public DrawPass DeclareOn(DrawPass pass)
    {
        pass.Reads(EnvironmentVisibility);
        pass.Reads(AmbientLight);
        pass.Reads(AmbientFloor);
        pass.Reads(DirectionalVisibility);
        pass.Reads(LocalLightVisibility);
        pass.Reads(SurfaceOcclusion);

        return pass;
    }
}
