using Magic.Ecs.Components;
using Magic.Resources.Components;

namespace Magic.Ecs;

/// <summary>
/// What more than one gem asks of the entity world the same way.
/// </summary>
public static class EcsExtensions
{
    extension(IEcs ecs)
    {
        /// <summary>
        /// The transform of the first entity tagged player that has one; null when none has.
        /// </summary>
        public Transform? FindPlayer()
        {
            foreach (EcsChunk<Tags, Transform> chunk in ecs.Query<Tags, Transform>())
            {
                int player = FindPlayerIndex(chunk.First);
                if (player >= 0)
                    return chunk.Second[player];
            }

            return null;
        }
    }

    // The index of the first tags that have the player's, or -1 when none has it.
    private static int FindPlayerIndex(ReadOnlySpan<Tags> all)
    {
        for (int i = 0; i < all.Length; i++)
        {
            if (all[i].Has(Tag.Player))
                return i;
        }

        return -1;
    }
}
