namespace Magic.Media;

/// <summary>
/// The application's icon: a <c>.icon</c> file naming the image a window shows in its title bar and task bar,
/// <c>{ "image": { "id": 7436761896624509111 } }</c>.
/// </summary>
public sealed class Icon : IAsset<Icon>
{
    public required AssetHandle<Texture> Image { get; init; }

    public void AddHandles(ISet<ulong> ids) => Image.AddTo(ids);
}
