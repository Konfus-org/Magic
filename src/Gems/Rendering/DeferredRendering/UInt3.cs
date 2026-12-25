namespace Magic.DeferredRendering;

/// <summary>
/// Three unsigned integers, as Bevy's <c>UVec3</c>.
/// </summary>
internal readonly record struct UInt3(uint X, uint Y, uint Z)
{
    public static UInt3 operator -(UInt3 left, UInt3 right) =>
        new(left.X - right.X, left.Y - right.Y, left.Z - right.Z);

    public static UInt3 Min(UInt3 left, UInt3 right) =>
        new(Math.Min(left.X, right.X), Math.Min(left.Y, right.Y), Math.Min(left.Z, right.Z));

    public static UInt3 Max(UInt3 left, UInt3 right) =>
        new(Math.Max(left.X, right.X), Math.Max(left.Y, right.Y), Math.Max(left.Z, right.Z));
}
