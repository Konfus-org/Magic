using System.Diagnostics.CodeAnalysis;
using System.Numerics;

namespace Magic.Media;

/// <summary>
/// How much of what is behind a <see cref="Material"/> shows through it, which picks the pipeline it is drawn with.
/// </summary>
public enum Transparency : byte
{
    Opaque,

    /// <summary>
    /// Opaque, but pixels the surface makes less opaque than its alpha cutoff are not drawn.
    /// </summary>
    Masked,

    /// <summary>
    /// Blended over what is behind it, drawn after everything opaque.
    /// </summary>
    Transparent,
}

/// <summary>
/// How a <see cref="Material"/>'s alpha mixes it with what is behind it, as Bevy's <c>AlphaMode</c>: a finer choice
/// than <see cref="Transparency"/>, for a material that sets it.
/// </summary>
/// <remarks>
/// The source is Bevy v0.20.1, https://github.com/bevyengine/bevy/tree/v0.20.1.
/// </remarks>
public enum AlphaMode : byte
{
    /// <summary>
    /// The alpha is not used: the surface hides what is behind it.
    /// </summary>
    Opaque,

    /// <summary>
    /// Opaque, but pixels whose alpha is less than the material's cutoff are not drawn.
    /// </summary>
    Mask,

    /// <summary>
    /// The colour mixes with what is behind it by its alpha.
    /// </summary>
    Blend,

    /// <summary>
    /// The colour is already multiplied by its alpha.
    /// </summary>
    /// <remarks>
    /// It adds to what is behind it, which the alpha dims.
    /// </remarks>
    Premultiplied,

    /// <summary>
    /// The colour, multiplied by its alpha, adds to what is behind it.
    /// </summary>
    Add,

    /// <summary>
    /// The colour multiplies what is behind it, mixed by its alpha, as a stained glass does.
    /// </summary>
    Multiply,
}

/// <summary>
/// The light that goes through a <see cref="Material"/>, as through glass or leaves: the transmission of Bevy's
/// <c>StandardMaterial</c>.
/// </summary>
/// <remarks>
/// A material with no transmission lets none through, unless its shader is translucent. The source is
/// crates/bevy_pbr/src/pbr_material.rs of Bevy v0.20.1
/// (https://github.com/bevyengine/bevy/blob/v0.20.1/crates/bevy_pbr/src/pbr_material.rs).
/// </remarks>
public sealed record MaterialTransmission
{
    /// <summary>
    /// The part of the light that is not reflected that goes straight through, 0 to 1.
    /// </summary>
    /// <remarks>
    /// Above 0, the material draws after the opaque ones and refracts them. Null for a translucent shader takes one
    /// less its surface's alpha.
    /// </remarks>
    public float? Specular { get; init; }

    /// <summary>
    /// The part of the diffuse light that goes through and scatters, 0 to 1, as through paper or leaves.
    /// </summary>
    public float Diffuse { get; init; }

    /// <summary>
    /// Metres that the light goes through inside the surface, which bends what shows through it.
    /// </summary>
    /// <remarks>
    /// 0 is a thin pane.
    /// </remarks>
    public float Thickness { get; init; }

    /// <summary>
    /// The index of refraction: 1.5 for glass, 1.33 for water.
    /// </summary>
    public float Ior { get; init; } = 1.5f;

    /// <summary>
    /// Metres in the surface after which the light that goes through has <see cref="AttenuationColor"/>.
    /// </summary>
    /// <remarks>
    /// Null is no attenuation.
    /// </remarks>
    public float? AttenuationDistance { get; init; }

    /// <summary>
    /// The colour of the light that goes through, after <see cref="AttenuationDistance"/>.
    /// </summary>
    public Color AttenuationColor { get; init; } = new(1, 1, 1);
}

/// <summary>
/// What a surface looks like: a material shader, values for the parameters of its struct, and how much shows through.
/// </summary>
/// <remarks>
/// The shader is a module that implements the material contract of the shader library. A <c>.mat</c> file is this class
/// as JSON: <c>{ "shader": { "id": 10001 }, "params": { "roughness": { "x": 0.8 } } }</c>. Set the params, the
/// transparency and the sides only on the game thread; you can set them while it is drawn. A change shows from the next
/// frame and holds until the material is made again when its file changes. The world does not save it.
/// </remarks>
public sealed class Material : IAsset<Material>
{
    public required AssetHandle<Shader> Shader { get; init; }

    /// <summary>
    /// How much of what is behind it shows through.
    /// </summary>
    public Transparency Transparency { get; set; }

    /// <summary>
    /// How its alpha mixes it with what is behind it, when it needs more than <see cref="Transparency"/> gives.
    /// </summary>
    /// <remarks>
    /// Null takes it from <see cref="Transparency"/>: opaque, masked as <see cref="AlphaMode.Mask"/>, and transparent
    /// as <see cref="AlphaMode.Blend"/>.
    /// </remarks>
    public AlphaMode? AlphaMode { get; set; }

    /// <summary>
    /// The alpha under which a masked material draws nothing.
    /// </summary>
    public float AlphaCutoff { get; set; } = 0.5f;

    /// <summary>
    /// The light that goes through it, or null for none beyond what a translucent shader lets through.
    /// </summary>
    public MaterialTransmission? Transmission { get; set; }

    /// <summary>
    /// Whether it casts shadows.
    /// </summary>
    /// <remarks>
    /// Null casts them when it is opaque or masked and lets no light through.
    /// </remarks>
    public bool? CastsShadows { get; set; }

    /// <summary>
    /// Its back faces are drawn too.
    /// </summary>
    public bool IsDoubleSided { get; set; }

    /// <summary>
    /// Values by the case-sensitive names of the fields of the shader's struct; a field left out takes its initializer.
    /// </summary>
    /// <remarks>
    /// Its values change, never the dictionary, so the renderer sees each change.
    /// </remarks>
    public MaterialParamDictionary Params { get; init; } = [];
}

/// <summary>
/// One material parameter of any shader type; the declaration in the shader says which part is read.
/// </summary>
/// <remarks>
/// A scalar reads <see cref="X"/> (a bool is non-zero), a vector <see cref="X"/> to <see cref="W"/>, a colour
/// <see cref="R"/> to <see cref="A"/>, a texture <see cref="Texture"/> or <see cref="RenderTexture"/>, and a curve
/// <see cref="Curve"/>. In a file: <c>{ "x": 0.8 }</c>, <c>{ "r": 1, "g": 0.5, "b": 0, "a": 1 }</c>,
/// <c>{ "texture": { "id": 1234 } }</c>, <c>{ "curve": { "id": 3364 } }</c>. A part left out is 0 or none. It is
/// a value that never changes: to change a param, set another in its place, and the dictionary counts the change. It
/// converts from a number, a vector, a colour or a texture's handle, so
/// <c>material.Params["tint"] = new Color(1, 0, 0)</c> sets one.
/// </remarks>
[SuppressMessage(
    "Usage",
    "CA2225:Operator overloads have named alternates",
    Justification = "Gems and scripts are C#, where the conversion is how a param is written; a FromSingle beside "
        + "each would be a second way to write the same thing."
)]
public sealed record MaterialParam
{
    public float X { get; init; }

    public float Y { get; init; }

    public float Z { get; init; }

    public float W { get; init; }

    public float R { get; init; }

    public float G { get; init; }

    public float B { get; init; }

    public float A { get; init; }

    public AssetHandle<Texture> Texture { get; init; }

    /// <summary>
    /// A texture a camera draws into, sampled in place of <see cref="Texture"/>.
    /// </summary>
    public AssetHandle<RenderTexture> RenderTexture { get; init; }

    public AssetHandle<Curve> Curve { get; init; }

    /// <summary>
    /// A scalar, or a bool as 0 or 1.
    /// </summary>
    public static implicit operator MaterialParam(float x) => new() { X = x };

    public static implicit operator MaterialParam(Vector2 value) => new() { X = value.X, Y = value.Y };

    public static implicit operator MaterialParam(Vector3 value) =>
        new()
        {
            X = value.X,
            Y = value.Y,
            Z = value.Z,
        };

    public static implicit operator MaterialParam(Vector4 value) =>
        new()
        {
            X = value.X,
            Y = value.Y,
            Z = value.Z,
            W = value.W,
        };

    public static implicit operator MaterialParam(Color color) =>
        new()
        {
            R = color.R,
            G = color.G,
            B = color.B,
            A = color.A,
        };

    public static implicit operator MaterialParam(AssetHandle<Texture> texture) => new() { Texture = texture };
}
