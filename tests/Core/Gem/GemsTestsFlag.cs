using Magic.Ecs;

namespace Magic.Tests.Gem;

/// <summary>
/// A component of another gem in <see cref="GemsTests"/>.
/// </summary>
internal struct GemsTestsFlag : IComponent
{
    public int Value;
}
