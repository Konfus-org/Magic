using Magic.Graphics.Api;
using Magic.Graphics.Features;
using Magic.Graphics.Graph;
using Magic.Media;
using Magic.Media.Pipeline;
using Magic.Utils;

namespace Magic.DeferredRendering;

/// <summary>
/// A <see cref="LookupTable"/> on the GPU: a 3D texture with one slice for each slice of the table.
/// </summary>
/// <remarks>
/// A table of layers is 3D too, as Magic's textures have no array kind. A shader reads a layer at the center of its
/// slice, where the filter gives the texels of that layer alone. The table loads from the first frame on, and
/// again when its file changed: the table before stays in use until the new one loaded, and when its file does not
/// load. The texels go to the GPU one time for each load, and again only when the texture is stale, such as after it
/// was made again. Render thread.
/// </remarks>
/// <param name="assets">The assets, which load the table.</param>
/// <param name="path">The asset path of the table. Its load starts at once.</param>
/// <param name="handle">The texture of the table.</param>
/// <param name="failure">
/// What a frame without the table tells, as <see cref="RenderFrame.Fail"/> takes it.
/// </param>
public sealed class GpuLookupTable(Assets assets, string path, ResourceHandle<GpuTexture> handle, string failure)
{
    // The file of the table as the last load found it, before the load, so that a change during the load is seen. The
    // assets give a file that changed as another object, so a frame sees a change without an ask that allocates.
    private IndexedFile? _file = assets.FindFile(path);

    // The load of the table that runs: the table, or why it did not load. Null when it ended.
    private Task<Result<LookupTable>>? _load = LoadAsync(assets, path);

    // The table that loaded last.
    private LookupTable? _table;

    // Counts the tables that loaded: the texture holds the texels of one of them.
    private int _version;

    // Why the last load failed.
    private string _error = string.Empty;

    /// <summary>
    /// The texture of the table for <paramref name="frame"/>.
    /// </summary>
    /// <returns>
    /// Null while the table loads, and when the frame cannot have it. The frame then has the failure.
    /// </returns>
    public GpuTexture? Get(in RenderFrame frame, RenderGraph graph)
    {
        TakeLoad();
        if (_table is not { } asset)
        {
            if (_load is null)
                frame.Fail(RenderFailureKind.Resource, failure, _error);

            return null;
        }

        Kept<GpuTexture> texture = graph.GetKept(
            frame.ForAllViews(),
            new TextureDescription(
                handle,
                asset.Size,
                asset.Size,
                GpuFormat.R16G16B16A16Sfloat,
                TextureUsages.Sampled | TextureUsages.CopyDestination
            )
            {
                Kind = TextureKind.Texture3D,
                Depth = asset.Depth,
            },
            _version
        );
        if (frame.LacksResource || (texture.IsStale && !graph.Upload(frame, texture.Resource, asset.Texels.Span)))
            return null;

        return texture.Resource;
    }

    private static Task<Result<LookupTable>> LoadAsync(Assets assets, string path) =>
        assets.LoadAsync(assets.Find<LookupTable>(path), null, CancellationToken.None);

    // Starts a load when the file changed since the last one, and takes in a load that ended.
    private void TakeLoad()
    {
        if (_load is null && assets.FindFile(path) is var file && !ReferenceEquals(file, _file))
        {
            _file = file;
            _load = LoadAsync(assets, path);
        }

        if (_load is not { IsCompleted: true } load)
            return;

        _load = null;

        // The run ends, which is no fault of the file.
        if (load.IsCanceled)
            return;

        Result<LookupTable> loaded;
        if (load.IsCompletedSuccessfully)
            loaded = load.Result;
        else
            loaded = Result.Failure($"its load threw: {load.Exception?.GetBaseException().Message}");

        if (!loaded.Ok)
        {
            _error = loaded.Error;

            return;
        }

        _table = loaded.Value;
        _version++;
    }
}
