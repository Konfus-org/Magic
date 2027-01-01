using System.Collections.Concurrent;
using System.Numerics;
using System.Threading.Channels;
using Magic.Ecs;
using Magic.Resources.Components;
using RendererComponent = Magic.Resources.Components.Renderer;

namespace Magic.Graphics.Worlds;

/// <summary>
/// The renderers that came, changed or went in one frame of the game thread.
/// </summary>
/// <remarks>
/// The lists are reused: the render thread gives a batch back when it has applied it.
/// </remarks>
internal sealed class RendererChanges
{
    public List<RendererItem> Changed { get; } = [];

    public List<Entity> Removed { get; } = [];
}

/// <summary>
/// Hands the render thread only what changed of the world's renderers, through a channel, so no change is lost and a
/// frame copies only the chunks that the ECS wrote since the last.
/// </summary>
/// <remarks>
/// A chunk that the ECS wrote, its components changed or an entity came or went, is sent whole. An entity that went is
/// found when fewer renderers are left than were sent: then each one sent is checked. Game thread.
/// </remarks>
internal sealed class RendererPublisher
{
    private readonly Channel<RendererChanges> _changes = Channel.CreateUnbounded<RendererChanges>(
        new UnboundedChannelOptions { SingleReader = true, SingleWriter = true }
    );

    private readonly ConcurrentQueue<RendererChanges> _returned = new();

    private readonly HashSet<Entity> _sent = [];

    private readonly List<Entity> _gone = [];

    private long _version = -1;

    public ChannelReader<RendererChanges> Reader => _changes.Reader;

    /// <summary>
    /// Gives a batch that the render thread applied back to be filled again.
    /// </summary>
    /// <remarks>
    /// Render thread.
    /// </remarks>
    public void Return(RendererChanges changes) => _returned.Enqueue(changes);

    public void Publish(IEcs ecs)
    {
        RendererChanges changes = _returned.TryDequeue(out RendererChanges? reused) ? reused : new RendererChanges();
        changes.Changed.Clear();
        changes.Removed.Clear();
        int count = 0;
        EcsQuery<EcsChunk<Transform, RendererComponent>> query = ecs.Query<Transform, RendererComponent>();
        foreach (EcsChunk<Transform, RendererComponent> chunk in query)
        {
            count += chunk.Entities.Length;
            if (chunk.Written <= _version)
                continue;

            for (int i = 0; i < chunk.Entities.Length; i++)
            {
                Entity entity = chunk.Entities[i];
                Matrix4x4 world = chunk.First[i].Matrix;
                changes.Changed.Add(new RendererItem(entity, world, chunk.Second[i]));
                _sent.Add(entity);
            }
        }

        _version = query.Version;
        if (_sent.Count > count)
            RemoveGone(ecs, changes);

        if (changes.Changed.Count == 0 && changes.Removed.Count == 0)
        {
            _returned.Enqueue(changes);

            return;
        }

        _changes.Writer.TryWrite(changes);
    }

    // Finds each renderer that was sent and is not there now, and tells the render thread that it went.
    private void RemoveGone(IEcs ecs, RendererChanges changes)
    {
        _gone.Clear();
        foreach (Entity entity in _sent)
        {
            if (!ecs.IsAlive(entity) || !ecs.Has<Transform>(entity) || !ecs.Has<RendererComponent>(entity))
                _gone.Add(entity);
        }

        foreach (Entity entity in _gone)
        {
            _sent.Remove(entity);
            changes.Removed.Add(entity);
        }
    }
}
