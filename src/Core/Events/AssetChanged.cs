namespace Magic.Events;

/// <summary>
/// Tells that the file of an asset, or a file that it is made from, changed, whether or not anything holds the asset.
/// </summary>
/// <remarks>
/// <paramref name="Type"/> is the type of the asset, or null when no gem declares the type that its <c>.meta</c>
/// names, and for a generated asset. One message is published for
/// each asset, after the files are indexed again, so an ask for the asset reads its file as it is now. A cache of what
/// was made from the asset, such as the GPU's or the world's, loads it again: a load that is asked for then waits for
/// the new asset.
/// </remarks>
public record struct AssetChanged(ulong Id, Type? Type) : IEvent
{
    public bool IsHandled { get; set; }
}
