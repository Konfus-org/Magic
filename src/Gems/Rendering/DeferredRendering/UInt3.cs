namespace Magic.DeferredRendering;

/// <summary>
/// Three unsigned integers, as Bevy's <c>UVec3</c>.
/// </summary>
internal readonly record struct UInt3(uint X, uint Y, uint Z)
{
    public static UInt3 operator -(UInt3 a, UInt3 b) => new(a.X - b.X, a.Y - b.Y, a.Z - b.Z);

    public static UInt3 Min(UInt3 a, UInt3 b) => new(Math.Min(a.X, b.X), Math.Min(a.Y, b.Y), Math.Min(a.Z, b.Z));

    public static UInt3 Max(UInt3 a, UInt3 b) => new(Math.Max(a.X, b.X), Math.Max(a.Y, b.Y), Math.Max(a.Z, b.Z));
}
