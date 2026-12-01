using Magic.Graphics;
using Magic.Utils;

namespace Magic.ForwardRendering;

/// <summary>
/// The debug views of the forward renderer, which it registers with Core's <see cref="DebugViews"/> under the owner
/// <c>ForwardRendering</c>: the parts of a surface, the light of a white surface, the depth, the motion and the font
/// of the failure banner.
/// </summary>
/// <remarks>
/// A view of a surface's part is drawn by the forward pass in place of its light, through the <c>DebugView</c> of the
/// shader's <c>ForwardConstants</c>. A <see cref="DebugViewStage.Data"/> view shows as it is, after the post effects;
/// a <see cref="DebugViewStage.Light"/> view goes through them as the picture does.
/// </remarks>
internal sealed class ForwardDebugViews : Disposable
{
    /// <summary>
    /// The owner of the views, the first part of each key.
    /// </summary>
    public const string Owner = "ForwardRendering";

    /// <summary>
    /// The views of the gems that fill the forward pass's seams, by their keys. Those gems register them, and the
    /// forward pass draws them, as their values are made in its shading.
    /// </summary>
    private static readonly Dictionary<string, ForwardDebugView> _seamViews = new()
    {
        ["SkyOcclusion.Visibility"] = new ForwardDebugView(10, ForwardDebugKind.SurfaceValue),
        ["ShadowMaps.Cascades"] = new ForwardDebugView(11, ForwardDebugKind.Surface),
        ["AmbientOcclusion.Raw"] = new ForwardDebugView(12, ForwardDebugKind.SurfaceValue),
        ["AmbientOcclusion.BentNormal"] = new ForwardDebugView(13, ForwardDebugKind.SurfaceValue),
    };

    private readonly Dictionary<string, ForwardDebugView> _views = [];

    public ForwardDebugViews(DebugViews views)
    {
        Add(views, "Albedo", DebugViewStage.Data, 1, ForwardDebugKind.Surface, "The base colour of each surface.");
        Add(
            views,
            "Normal",
            DebugViewStage.Data,
            2,
            ForwardDebugKind.SurfaceValue,
            "The normal that lights each surface, each axis from -1 to 1 as 0 to 1."
        );
        Add(views, "Roughness", DebugViewStage.Data, 3, ForwardDebugKind.SurfaceValue, "The perceptual roughness.");
        Add(views, "Metalness", DebugViewStage.Data, 4, ForwardDebugKind.SurfaceValue, "The metalness.");
        Add(
            views,
            "Occlusion",
            DebugViewStage.Data,
            5,
            ForwardDebugKind.SurfaceValue,
            "The occlusion of the light that does not come straight from a light: the least of the ambient occlusion and the material's."
        );
        Add(
            views,
            "IndirectDiffuse",
            DebugViewStage.Light,
            6,
            ForwardDebugKind.Light,
            "What a white diffuse surface reflects of the light that reaches it indirectly, in nits."
        );
        Add(
            views,
            "Emissive",
            DebugViewStage.Data,
            7,
            ForwardDebugKind.Surface,
            "The light that each surface gives off."
        );
        Add(
            views,
            "Unlit",
            DebugViewStage.Data,
            8,
            ForwardDebugKind.Surface,
            "The base colour with the light that each surface gives off, with no other light."
        );
        Add(
            views,
            "LightingOnly",
            DebugViewStage.Light,
            9,
            ForwardDebugKind.Light,
            "All the light that a white, rough, non-metal surface reflects, in nits."
        );
        Add(
            views,
            "SkyVolumeWeight",
            DebugViewStage.Data,
            14,
            ForwardDebugKind.SurfaceValue,
            "How much each surface takes of the volumes that scale the sky's light: the largest weight, from 0 to 1."
        );
        Add(
            views,
            "ContactShadows",
            DebugViewStage.Data,
            15,
            ForwardDebugKind.SurfaceValue,
            "The part of the sun's or the moon's light that the contact shadows leave at each surface, from 0 to 1."
        );
        Add(views, "Depth", DebugViewStage.Data, 0, ForwardDebugKind.Depth, "The distance to the nearest surface.");
        Add(views, "Velocity", DebugViewStage.Data, 0, ForwardDebugKind.Velocity, "The motion of each pixel.");
        Add(
            views,
            "BannerFont",
            DebugViewStage.Light,
            0,
            ForwardDebugKind.BannerFont,
            "The picture, with a line of the failure banner that shows every printable ASCII character of its font."
        );
    }

    /// <summary>
    /// How the forward renderer draws the view that <paramref name="shown"/> is: one of its own, or one of a gem that
    /// fills its seams. Null for the finished picture or a view that another gem draws.
    /// </summary>
    public ForwardDebugView? Get(DebugView? shown) =>
        shown switch
        {
            { Owner: Owner } view when _views.TryGetValue(view.Name, out ForwardDebugView own) => own,
            { } view when _seamViews.TryGetValue(view.Key, out ForwardDebugView seam) => seam,
            _ => null,
        };

    private void Add(
        DebugViews views,
        string name,
        DebugViewStage stage,
        uint shaderView,
        ForwardDebugKind kind,
        string summary
    )
    {
        Track(views.Register(new DebugView(Owner, name, stage, summary)));
        _views[name] = new ForwardDebugView(shaderView, kind);
    }
}

/// <summary>
/// How the forward renderer draws one of its views: its number in the shaders' <c>DebugView</c>, 0 for none, and what
/// the output shows.
/// </summary>
internal readonly record struct ForwardDebugView(uint ShaderView, ForwardDebugKind Kind);

/// <summary>
/// What the output shows for a view of the forward renderer.
/// </summary>
internal enum ForwardDebugKind
{
    /// <summary>
    /// A colour of each surface, which the forward pass draws in place of the light, encoded for the screen.
    /// </summary>
    Surface,

    /// <summary>
    /// A value of each surface, such as its normal, which the forward pass draws in place of the light, stored as it
    /// is, so a tool reads it back with no curve.
    /// </summary>
    SurfaceValue,

    /// <summary>
    /// Light, which the forward pass draws in place of the picture's light, shown as the picture is.
    /// </summary>
    Light,

    Depth,

    Velocity,

    BannerFont,
}
