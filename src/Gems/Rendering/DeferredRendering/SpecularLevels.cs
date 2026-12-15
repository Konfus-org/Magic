using System.Runtime.CompilerServices;

namespace Magic.DeferredRendering;

/// <summary>
/// The heap ids of the textures of the specular map's levels: <c>ENVIRONMENT_MAP_MAX_LEVELS</c> of
/// <c>DeferredRendering/EnvironmentLight.slang</c>.
/// </summary>
[InlineArray(13)]
public struct SpecularLevels : IEquatable<SpecularLevels>
{
    private uint _first;

    public static bool operator ==(SpecularLevels left, SpecularLevels right) => left.Equals(right);

    public static bool operator !=(SpecularLevels left, SpecularLevels right) => !left.Equals(right);

    public readonly bool Equals(SpecularLevels other) => ((ReadOnlySpan<uint>)this).SequenceEqual(other);

    public override readonly bool Equals(object? obj) => obj is SpecularLevels other && Equals(other);

    public override readonly int GetHashCode()
    {
        HashCode hash = default;
        foreach (uint item in (ReadOnlySpan<uint>)this)
        {
            hash.Add(item);
        }

        return hash.ToHashCode();
    }
}
