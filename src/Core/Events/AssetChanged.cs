namespace Magic.Events;

/// <summary>
/// Tells that the file of an asset, or a file that it is made from, changed, whether or not anything holds the asset.
/// </summary>
/// <remarks>
/// <paramref name="Type"/> is the type of the asset, or null when nothing reads its file. One message is published for
/// each asset, after the files are indexed again, so an ask for the asset reads its file as it is now. A cache of what
/// was made from the asset, such as the GPU's, loads it again. A held asset also gets <see cref="AssetReloaded"/> once
/// it has loaded again.
/// </remarks>
public record struct AssetChanged(ulong Id, Type? Type) : IEvent
{
    public bool IsHandled { get; set; }
}
