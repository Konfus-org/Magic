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
/// shader's <c>ForwardConstants</c>. A view of light goes through the post effects as the picture does; any other
/// view shows as it is.
/// </remarks>
internal sealed class ForwardDebugViews : Disposable
{
    /// <summary>
    /// The owner of the views, the first part of each key.
    /// </summary>
    public const string Owner = "ForwardRendering";

    /// <summary>
    /// The views that the forward pass draws. A view with a summary is its own, which it registers; a view without one
    /// is of a gem that fills a seam of the forward pass, which that gem registers, as its value is made in the shading.
    /// </summary>
    private static readonly ViewRow[] _rows =
    [
        new(Owner, "Albedo", 1, ForwardDebugKind.Surface, "The base colour of each surface."),
        new(
            Owner,
            "Normal",
            2,
            ForwardDebugKind.SurfaceValue,
            "The normal that lights each surface, each axis from -1 to 1 as 0 to 1."
        ),
        new(Owner, "Roughness", 3, ForwardDebugKind.SurfaceValue, "The perceptual roughness."),
        new(Owner, "Metalness", 4, ForwardDebugKind.SurfaceValue, "The metalness."),
        new(
            Owner,
            "Occlusion",
            5,
            ForwardDebugKind.SurfaceValue,
            "The occlusion of the light that does not come straight from a light: the least of the ambient occlusion and the material's."
        ),
        new(
            Owner,
            "IndirectDiffuse",
            6,
            ForwardDebugKind.Light,
            "What a white diffuse surface reflects of the light that reaches it indirectly, in nits."
        ),
        new(Owner, "Emissive", 7, ForwardDebugKind.Surface, "The light that each surface gives off."),
        new(
            Owner,
            "Unlit",
            8,
            ForwardDebugKind.Surface,
            "The base colour with the light that each surface gives off, with no other light."
        ),
        new(
            Owner,
            "LightingOnly",
            9,
            ForwardDebugKind.Light,
            "All the light that a white, rough, non-metal surface reflects, in nits."
        ),
        new("SkyOcclusion", "Visibility", 10, ForwardDebugKind.SurfaceValue, null),
        new("ShadowMaps", "Cascades", 11, ForwardDebugKind.Surface, null),
        new("AmbientOcclusion", "Raw", 12, ForwardDebugKind.SurfaceValue, null),
        new("AmbientOcclusion", "BentNormal", 13, ForwardDebugKind.SurfaceValue, null),
        new(
            Owner,
            "SkyVolumeWeight",
            14,
            ForwardDebugKind.SurfaceValue,
            "How much of the sky occlusion effect of the volumes holds at each surface, from 0 to 1."
        ),
        new(
            Owner,
            "ContactShadows",
            15,
            ForwardDebugKind.SurfaceValue,
            "The part of the sun's or the moon's light that the contact shadows leave at each surface, from 0 to 1."
        ),
        new(Owner, "Depth", 0, ForwardDebugKind.Depth, "The distance to the nearest surface."),
        new(Owner, "Velocity", 0, ForwardDebugKind.Velocity, "The motion of each pixel."),
        new(
            Owner,
            "BannerFont",
            0,
            ForwardDebugKind.BannerFont,
            "The picture, with a line of the failure banner that shows every printable ASCII character of its font."
        ),
    ];

    private readonly Dictionary<string, ForwardDebugView> _views = [];

    public ForwardDebugViews(DebugViews views)
    {
        foreach (ViewRow row in _rows)
        {
            _views[$"{row.Owner}.{row.Name}"] = new ForwardDebugView(row.ShaderView, row.Kind);
            if (row.Summary is { } summary)
                Track(views.Register(new DebugView(row.Owner, row.Name, summary)));
        }
    }

    /// <summary>
    /// How the forward renderer draws the view that <paramref name="shown"/> is: one of its own, or one of a gem that
    /// fills its seams. Null for the finished picture or a view that another gem draws.
    /// </summary>
    public ForwardDebugView? Get(DebugView? shown) =>
        shown is { } key && _views.TryGetValue(key.Key, out ForwardDebugView view) ? view : null;

    /// <summary>
    /// A row of the table: the view's gem and name, its number in the shaders' <c>DebugView</c>, what the output
    /// shows, and its summary, or null for a view that another gem registers.
    /// </summary>
    private readonly record struct ViewRow(
        string Owner,
        string Name,
        uint ShaderView,
        ForwardDebugKind Kind,
        string? Summary
    );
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
