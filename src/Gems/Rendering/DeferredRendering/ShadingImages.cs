using Magic.Graphics.Features;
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
    public static ShadingImages Read(in RenderFrame frame, RenderGraph graph) =>
        new(
            graph.Read(frame, SurfaceImages.EnvironmentVisibility),
            graph.Read(frame, SurfaceImages.AmbientLight),
            graph.Read(frame, SurfaceImages.AmbientFloor),
            graph.Read(frame, SurfaceImages.DirectionalVisibility),
            graph.Read(frame, SurfaceImages.LocalLightVisibility),
            graph.Read(frame, SurfaceImages.SurfaceOcclusion)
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
