namespace Magic.Testing;

/// <summary>
/// The test collection of the classes whose tests make a world with the ArchEcs gem, and not with
/// <see cref="FakeEcs"/>.
/// </summary>
/// <remarks>
/// Arch keeps its worlds and its component types in static tables, and only one thread at a time can change them. So
/// these tests run one after another, while the other classes of the project run at the same time.
/// </remarks>
public sealed class ArchWorlds;
