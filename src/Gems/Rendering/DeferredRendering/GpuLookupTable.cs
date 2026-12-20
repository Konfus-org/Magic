using Magic.Graphics.Api;
using Magic.Graphics.Graph;
using Magic.Graphics.Steps;
using Magic.Media;
using Magic.Utils;

namespace Magic.DeferredRendering;

/// <summary>
/// A <see cref="LookupTable"/> on the GPU: a 3D texture with one slice for each slice of the table.
/// </summary>
/// <remarks>
/// A table of layers is 3D too, as Magic's textures have no array kind. A shader reads a layer at the centre of its
/// slice, where the filter gives the texels of that layer alone. The table loads from the first frame on. The texels
/// go to the GPU one time, and again only when the texture is stale, such as after it was made again. Render thread.
/// </remarks>
/// <param name="assets">The assets, which load the table.</param>
/// <param name="path">The asset path of the table. Its load starts at once.</param>
/// <param name="id">The texture of the table.</param>
/// <param name="failure">
/// What a frame without the table tells, as <see cref="RenderFrame.Fail"/> takes it.
/// </param>
public sealed class GpuLookupTable(Assets assets, string path, ResourceHandle<GpuTexture> id, string failure)
{
    /// <summary>
    /// The load of the table: the table, or why it did not load.
    /// </summary>
    private readonly Task<Result<LookupTable>> _table = assets.LoadAsync(
        assets.Find<LookupTable>(path),
        null,
        CancellationToken.None
    );

    /// <summary>
    /// The texture of the table for <paramref name="frame"/>.
    /// </summary>
    /// <returns>
    /// Null while the table loads, and when the frame cannot have it. The frame then has the failure.
    /// </returns>
    public GpuTexture? Get(in RenderFrame frame, RenderGraph graph)
    {
        Task<Result<LookupTable>> load = _table;
        if (!load.IsCompleted)
            return null;

        Result<LookupTable> table;
        if (load.IsCompletedSuccessfully)
            table = load.Result;
        else
            table = Result.Failure($"its load threw: {load.Exception?.GetBaseException().Message}");

        if (!table.Ok)
        {
            frame.Fail(RenderFailure.Resource, failure, table.Error);

            return null;
        }

        LookupTable asset = table.Value;
        Kept<GpuTexture> texture = graph.GetKept(
            frame.ForAllViews(),
            new TextureDescription(
                id,
                asset.Size,
                asset.Size,
                GpuFormat.R16G16B16A16Sfloat,
                TextureUsages.Sampled | TextureUsages.CopyDestination
            )
            {
                Kind = TextureKind.Texture3D,
                Depth = asset.Depth,
            }
        );
        if (frame.LacksResource || (texture.IsStale && !graph.Upload(texture.Resource, asset.Texels.Span)))
            return null;

        return texture.Resource;
    }
}
