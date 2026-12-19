using Magic.Graphics.Graph;
using Magic.Graphics.Worlds;

namespace Magic.DeferredRendering.Culling;

public static class DrawPassExtensions
{
    extension(DrawPass pass)
    {
        /// <summary>
        /// Draws the draws that the culling kept of <paramref name="batch"/>, the <paramref name="index"/>th batch of
        /// the world, in list <paramref name="list"/> of <paramref name="draws"/>, with the indices of the lists.
        /// </summary>
        public void DrawBatch(in DrawLists draws, int list, int index, in DrawBatch batch) =>
            pass.DrawIndexedIndirectCount(
                draws.Indices,
                draws.Arguments,
                draws.Counts,
                [draws.GetRange(list, index, batch)]
            );
    }
}
