using System.Reflection;

namespace Magic.Utils;

/// <summary>
/// What a <see cref="Type"/> known only at run time gives.
/// </summary>
internal static class TypeExtensions
{
    // Makes a new instance on each call and keeps nothing, so the load context of a gem unloads with its types.
    public static Result<object> CreateDefault(this Type type)
    {
        try
        {
            return Activator.CreateInstance(type) is { } made
                ? Result.Success(made)
                : Result.Failure($"a {type.Name} has no value without values.");
        }
        catch (Exception ex) when (ex is MissingMethodException or MemberAccessException or TargetInvocationException)
        {
            return Result.Failure($"a {type.Name} cannot be made without values: {ex.Message}");
        }
    }
}
