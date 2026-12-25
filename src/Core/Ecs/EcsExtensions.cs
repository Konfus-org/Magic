using Magic.Ecs.Components;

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
                for (int i = 0; i < chunk.Entities.Length; i++)
                {
                    if (chunk.First[i].Has(Tag.Player))
                        return chunk.Second[i];
                }
            }

            return null;
        }
    }
}
