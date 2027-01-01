using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Text.Json;
using Magic.Debugging;
using Magic.Ecs;
using Magic.Ecs.Components;
using Magic.Events;
using Magic.Files;
using Magic.Media;
using Magic.Resources.Components;
using Magic.Scripting;
using Magic.Threading;
using Magic.Utils;
using Magic.Worlds;

namespace Magic.CSharpScripting;

/// <summary>
/// Runs a copy of each script that an entity's <see cref="ScriptContainer"/> holds, from the frame after the handle
/// comes until the handle or the entity goes.
/// </summary>
/// <remarks>
/// Each <see cref="Update"/> starts the scripts that have no copy, when the world is not loading, and gives each copy
/// the values of its slot that changed since it took them. It loads the <see cref="Script"/> and asks it for each
/// copy. A script that does not load, as when no gem reads its language, goes to the log one time and stays on its
/// entity. When the file of a script changes, its copies stop, and new copies start from the script as it loads again,
/// with the state of the copies that stopped. Each hook stops the copies whose entity or handle went. If a copy cannot
/// be made or started, or a hook throws, the error is logged and the script stays idle on its entity: no copy of it
/// runs there until its file or the values of its slot change, or the next run. A behavior far from the cameras updates
/// less often (<see cref="Pacing"/>), unless its entity is global. Game thread.
/// </remarks>
internal sealed class Streamer(World world, Assets assets, JsonFormat json, PacingSettings pacing, Log log)
    : Disposable,
        IHookIntoWorldSave
{
    // The state of a copy as JSON, which a save keeps and a copy from a save takes up.
    private readonly ScriptState _state = new(json, log);

    // The copies that run, by their entity and script, in the order that they started.
    private readonly OrderedDictionary<(Entity Entity, AssetHandle<Script> Script), Copy> _attached = [];

    // The slots whose script failed on their entity, as they were then. Each is tried again when its slot or the file of
    // its script changes.
    private readonly HashSet<(Entity Entity, ScriptSlot Slot)> _idle = [];

    // The slots whose copy is to be started or given the values that changed, found in the query and worked on after
    // it, as a start can change the entities.
    private readonly List<(Entity Entity, ScriptSlot Slot)> _matching = [];

    // Where the cameras are, as of this frame's Update.
    private readonly List<Vector3> _cameras = [];

    // Each script that an entity names, once it has loaded or failed to; null while it loads. A load writes it on its
    // own thread.
    private readonly ConcurrentDictionary<AssetHandle<Script>, Result<Script>?> _loaded = new();

    /// <summary>
    /// Writes the state of each copy that runs into its slot of the entity's <see cref="ScriptContainer"/>, so a save,
    /// or an entity that is made again after its file changed, keeps it and the next copy starts with it.
    /// </summary>
    public void OnWorldSaving()
    {
        // From the last to the first, as a copy that refuses the values of its slot leaves the list.
        for (int i = _attached.Count - 1; i >= 0; i--)
        {
            ((Entity entity, AssetHandle<Script> script), Copy copy) = _attached.GetAt(i);
            if (IsNamed(entity, script))
                TryKeepState(entity, script, copy);
        }
    }

    internal void Update(in Frame frame)
    {
        foreach (AssetChanged changed in frame.Events.Get<AssetChanged>())
        {
            if (changed.Type == typeof(Script))
                Forget(new AssetHandle<Script>(changed.Id));
        }

        if (!world.IsLoading)
            MatchSlots();

        _cameras.Clear();
        foreach (EcsChunk<Transform, Camera> chunk in world.Entities.Query<Transform, Camera>())
        {
            for (int i = 0; i < chunk.Entities.Length; i++)
            {
                _cameras.Add(chunk.First[i].Position);
            }
        }

        Run(Hook.Update, frame);
    }

    internal void FixedUpdate(in Frame frame) => Run(Hook.FixedUpdate, frame);

    internal void LateUpdate(in Frame frame) => Run(Hook.LateUpdate, frame);

    /// <inheritdoc/>
    protected override void OnDispose()
    {
        foreach (((Entity entity, _), Copy copy) in _attached)
        {
            End(entity, copy.Script);
        }

        _attached.Clear();
    }

    // The slot of script in container, or an empty one when no slot holds it.
    private static ScriptSlot GetSlot(in ScriptContainer container, AssetHandle<Script> script)
    {
        foreach (ScriptSlot slot in container)
        {
            if (slot.Script == script)
                return slot;
        }

        return default;
    }

    [SuppressMessage(
        "Design",
        "CA1031:Do not catch general exception types",
        Justification = "Whatever a script throws as it ends, it is logged, and the others end."
    )]
    private void End(Entity entity, IScript script)
    {
        try
        {
            script.Stop();
        }
        catch (Exception ex)
        {
            log.Error($"Script {script.GetType().Name} on {entity} threw as it ended: {ex}");
        }
    }

    // Makes the copies match the slots of the entities: a copy of each script that an entity names and has none of,
    // and the values of a slot that changed given to the copy that runs it.
    private void MatchSlots()
    {
        // The set lets an entry go while a loop reads it.
        foreach ((Entity entity, ScriptSlot slot) in _idle)
        {
            if (
                !IsNamed(entity, slot.Script)
                || GetSlot(world.Entities.Get<ScriptContainer>(entity), slot.Script) != slot
            )
                _idle.Remove((entity, slot));
        }

        _matching.Clear();
        foreach (EcsChunk<ScriptContainer> chunk in world.Entities.Query<ScriptContainer>())
        {
            for (int i = 0; i < chunk.Entities.Length; i++)
            {
                FindMatching(chunk.Entities[i], chunk.First[i]);
            }
        }

        foreach ((Entity entity, ScriptSlot slot) in _matching)
        {
            // A start before this one can destroy the entity or take the handle off.
            if (!IsNamed(entity, slot.Script))
                continue;

            if (_attached.TryGetValue((entity, slot.Script), out Copy? copy))
            {
                Tune(copy, slot, entity);

                continue;
            }

            if (Start(entity, slot) is not { } started)
                continue;

            if (started.Ok)
                _attached.Add((entity, slot.Script), new Copy(started.Value, slot.Values));
            else
                KeepIdle(entity, slot.Script, $"stays idle: {started.Error}");
        }
    }

    // Adds to _matching each slot of the entity that has no copy and is not idle, or whose copy has not taken up its
    // values.
    private void FindMatching(Entity entity, in ScriptContainer container)
    {
        foreach (ScriptSlot slot in container)
        {
            if (slot.Script != AssetHandle<Script>.None && !IsTakenUp(entity, slot) && !_idle.Contains((entity, slot)))
                _matching.Add((entity, slot));
        }
    }

    // Whether the copy of slot runs on entity with the set of values that the
    // slot holds now.
    private bool IsTakenUp(Entity entity, ScriptSlot slot) =>
        _attached.TryGetValue((entity, slot.Script), out Copy? copy) && slot.Values == copy.Values;

    // Gives copy the values that its slot holds now, so a CLI line or a file that changed them reaches the script while
    // it runs. A copy that refuses them ends, and the result is false.
    [SuppressMessage(
        "Design",
        "CA1031:Do not catch general exception types",
        Justification = "Whatever a setter of the script throws, it is logged and the script ends. The others go on."
    )]
    private bool Tune(Copy copy, ScriptSlot slot, Entity entity)
    {
        try
        {
            _state.Set(world.ScriptValueSets.Get(slot.Values), copy.Script, entity);
        }
        catch (Exception ex)
        {
            End(entity, copy.Script);
            _attached.Remove((entity, slot.Script));
            KeepIdle(entity, slot.Script, $"threw as it took up new values and stays idle: {ex}");

            return false;
        }

        copy.Values = slot.Values;

        return true;
    }

    // Whether entity is alive and its ScriptContainer holds script.
    private bool IsNamed(Entity entity, AssetHandle<Script> script) =>
        world.Entities.IsAlive(entity)
        && world.Entities.Has<ScriptContainer>(entity)
        && world.Entities.Get<ScriptContainer>(entity).Has(script);

    // Writes the state of copy into the slot of script on entity, for the copy that comes after it. Values that the
    // copy has not taken up yet are a part of that state, so it takes them up first. A copy that refuses them ends, and
    // the result is false.
    private bool TryKeepState(Entity entity, AssetHandle<Script> script, Copy copy)
    {
        ScriptSlot slot = GetSlot(world.Entities.Get<ScriptContainer>(entity), script);
        if (!IsTakenUp(entity, slot) && !Tune(copy, slot, entity))
            return false;

        List<KeyValuePair<string, JsonElement>> state = _state.Read(copy.Script);
        ref ScriptContainer container = ref world.Entities.Mutate<ScriptContainer>(entity);
        container.Keep(script, world.ScriptValueSets.Add(CollectionsMarshal.AsSpan(state)));

        // The copy holds what was just read out of it, so the set that the slot now has is no new values.
        copy.Values = GetSlot(in container, script).Values;

        return true;
    }

    // Logs why script failed on entity, and leaves its slot idle as it is now, so it is not tried again in each frame.
    private void KeepIdle(Entity entity, AssetHandle<Script> script, string why)
    {
        log.Error($"Script {assets.GetPath(script) ?? script.ToString()} on {entity} {why}");
        if (IsNamed(entity, script))
            _idle.Add((entity, GetSlot(world.Entities.Get<ScriptContainer>(entity), script)));
    }

    // Stops each copy of script and forgets what loaded of it, so the next MatchSlots starts its copies from the script
    // as it loads now, with the state of the copies that stop. An idle one starts too.
    private void Forget(AssetHandle<Script> script)
    {
        _loaded.TryRemove(script, out _);
        // From the last copy to the first: the copies stop in the reverse of the order that they started in.
        for (int i = _attached.Count - 1; i >= 0; i--)
        {
            ((Entity entity, AssetHandle<Script> attached), Copy copy) = _attached.GetAt(i);
            if (attached != script)
                continue;

            if (IsNamed(entity, script) && !TryKeepState(entity, script, copy))
                continue;

            End(entity, copy.Script);
            _attached.RemoveAt(i);
        }

        // Last, as a copy that refused its values just now is idle too.
        _idle.RemoveWhere(idle => idle.Slot.Script == script);
    }

    private async Task LoadAsync(AssetHandle<Script> script)
    {
        Result<Script> loaded = await assets.LoadAsync(script, null, CancellationToken.None).ConfigureAwait(false);
        if (!loaded.Ok)
            log.Error($"Script {assets.GetPath(script) ?? script.ToString()} runs nowhere: {loaded.Error}");

        _loaded[script] = loaded;
    }

    // Makes a copy of the script of slot for entity, sets the values of the slot on it and starts it, or gives why not.
    // A copy that throws in that ends here. It is null while the script loads, and when it did not load, which the log
    // tells one time.
    [SuppressMessage(
        "Design",
        "CA1031:Do not catch general exception types",
        Justification = "Whatever a script throws as the copy is made or started, the entity goes without it."
    )]
    private Result<IScript>? Start(Entity entity, ScriptSlot slot)
    {
        if (!_loaded.TryGetValue(slot.Script, out Result<Script>? loaded))
        {
            _loaded[slot.Script] = null;
            LoadAsync(slot.Script).FireAndForget(log);
        }

        if (loaded is not { Ok: true, Value: { } script })
            return null;

        IScript? copy = null;
        try
        {
            Result<IScript> made = script.Create();
            if (!made.Ok)
                return made;

            copy = made.Value;
            _state.Set(world.ScriptValueSets.Get(slot.Values), copy, entity);
            copy.Start(entity, world);

            return made;
        }
        catch (Exception ex)
        {
            // Stop undoes what the copy did before it threw, such as a subscription to an event.
            if (copy is not null)
                End(entity, copy);

            return Result.Failure($"it threw as it was made or started: {ex}");
        }
    }

    // A copy whose entity or handle went ends, also when a behavior before it in the same hook did that. Update and
    // LateUpdate get the time since the last update of the behavior, so it moves as far as it would at each frame.
    [SuppressMessage(
        "Design",
        "CA1031:Do not catch general exception types",
        Justification = "Whatever a behavior throws, it is logged and the behavior ends. The others go on."
    )]
    private void Run(Hook hook, in Frame frame)
    {
        for (int i = 0; i < _attached.Count; i++)
        {
            ((Entity entity, AssetHandle<Script> script), Copy copy) = _attached.GetAt(i);
            if (!IsNamed(entity, script))
            {
                End(entity, copy.Script);
                _attached.RemoveAt(i--);

                continue;
            }

            try
            {
                // A system works over many entities, so it runs each frame, wherever its own entity is.
                if (copy.Script is ISystem system && hook == Hook.Update)
                    system.Run(frame, world);
                else if (copy.Script is IBehavior behavior)
                    RunBehavior(hook, entity, copy, behavior, frame);
            }
            catch (Exception ex)
            {
                End(entity, copy.Script);
                _attached.RemoveAt(i--);
                KeepIdle(entity, script, $"threw in {hook} and stays idle: {ex}");
            }
        }
    }

    // Calls hook on behavior, when it is due in this frame.
    private void RunBehavior(Hook hook, Entity entity, Copy copy, IBehavior behavior, in Frame frame)
    {
        // Update works out how often the behavior is due, and LateUpdate keeps to what Update found. A global entity,
        // or one with no place, is due each frame.
        if (hook == Hook.Update)
        {
            bool isGlobal = world.Entities.Has<Tags>(entity) && world.Entities.Get<Tags>(entity).Has(Tag.Global);
            copy.IntervalFrames =
                isGlobal || !world.Entities.Has<Transform>(entity)
                    ? 1
                    : Pacing.GetIntervalFrames(
                        world.Entities.Get<Transform>(entity).Position,
                        CollectionsMarshal.AsSpan(_cameras),
                        pacing
                    );
        }

        if (hook != Hook.FixedUpdate && !Pacing.IsDue(entity, frame.Index, copy.IntervalFrames))
            return;

        switch (hook)
        {
            case Hook.Update:
                behavior.Update(copy.GetCallFrame(frame), entity, world);

                break;
            case Hook.FixedUpdate:
                behavior.FixedUpdate(frame, entity, world);

                break;
            case Hook.LateUpdate:
                behavior.LateUpdate(copy.GetCallFrame(frame), entity, world);
                copy.LastCalled = frame;

                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(hook), hook, "There is no such hook.");
        }
    }

    // A hook of IBehavior.
    private enum Hook : byte
    {
        Update,
        FixedUpdate,
        LateUpdate,
    }

    // A copy of a script that runs on an entity, and how often it updates.
    private sealed class Copy(IScript script, ScriptValues values)
    {
        public IScript Script { get; } = script;

        // The values of its slot that it took up last.
        public ScriptValues Values { get; set; } = values;

        // The frames between two updates, as this frame's Update found.
        public int IntervalFrames { get; set; } = 1;

        // The frame of its last LateUpdate, or null before the first.
        public Frame? LastCalled { get; set; }

        // Gets frame with the time since LastCalled as its deltas.
        public Frame GetCallFrame(in Frame frame) =>
            LastCalled is { } last
                ? frame with
                {
                    AppDeltaSec = frame.AppSec - last.AppSec,
                    SimDeltaSec = frame.SimSec - last.SimSec,
                }
                : frame;
    }
}
