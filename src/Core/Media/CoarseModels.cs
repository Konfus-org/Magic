using System.Globalization;

namespace Magic.Media;

/// <summary>
/// How a gem asks for the coarse model of a model, and how the gem that makes it reads the ask, so that neither gem
/// knows the other.
/// </summary>
/// <remarks>
/// A coarse model is a generated asset (<see cref="Assets.GetGenerated{T, TMade}"/>) of a model whose <c>.meta</c> has
/// the tag <see cref="Tag"/>. Its name is the most metres that its surface can be from the model's, so it can stand in
/// for the model where an error that large is less than a pixel. It holds fewer triangles and vertices than the
/// model, so a far model takes less memory. Its meshes keep the borders that the model's meshes share.
/// </remarks>
public static class CoarseModels
{
    /// <summary>
    /// The tag of the generator of coarse models.
    /// </summary>
    public const string Tag = "coarse";

    /// <summary>
    /// The name of the coarse model whose surface can be <paramref name="error"/> metres from the model's.
    /// </summary>
    public static string GetName(float error) => error.ToString(CultureInfo.InvariantCulture);

    /// <summary>
    /// The metres of error that <paramref name="name"/> names, or false when it names none above 0.
    /// </summary>
    public static bool TryGetError(string name, out float error) =>
        float.TryParse(name, NumberStyles.Float, CultureInfo.InvariantCulture, out error)
        && float.IsFinite(error)
        && error > 0;
}
