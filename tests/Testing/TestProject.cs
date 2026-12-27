using System.Collections.Immutable;
using Magic.Media;

namespace Magic.Testing;

/// <summary>
/// The project that a <see cref="TestRun"/> opens, and the disk that it is on.
/// </summary>
public sealed record TestProject
{
    /// <summary>
    /// The asset files that the project holds from its start.
    /// </summary>
    public ImmutableArray<TestAsset> Assets { get; init; } = [];

    /// <summary>
    /// The asset files of Magic's own, such as the default asset of a type.
    /// </summary>
    public ImmutableArray<TestAsset> BuiltIn { get; init; } = [];

    /// <summary>
    /// The disk. Give a run the disk of the run before it, for what the one leaves to the other.
    /// </summary>
    public MemoryFileSystem Files { get; init; } = new();

    /// <summary>
    /// The domain that <see cref="TestRun.StartWorld"/> opens; none opens the default one.
    /// </summary>
    public AssetHandle<Domain> EntryPoint { get; init; }

    /// <summary>
    /// What is put at the spawn of a domain; none puts nothing.
    /// </summary>
    public AssetHandle<Prefab> Player { get; init; }

    /// <summary>
    /// Whether the run has no window.
    /// </summary>
    public bool IsHeadless { get; init; }

    /// <summary>
    /// The app that started the run, as <c>--owner</c> on the command line names it; null for none.
    /// </summary>
    public AppOwner? Owner { get; init; }

    /// <summary>
    /// What shows while a domain replaces the world; null for the one of the engine, which a test does not have.
    /// </summary>
    public AssetHandle<Domain>? LoadingScreen { get; init; }
}
