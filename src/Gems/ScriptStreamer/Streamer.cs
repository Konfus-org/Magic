using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Text.Json;
using Magic.Debugging;
using Magic.Ecs;
using Magic.Ecs.Components;
using Magic.Events;
using Magic.Media;
using Magic.Projects;
using Magic.Scripting;
using Magic.Threading;
using Magic.Utils;
using Magic.Worlds;

namespace Magic.ScriptStreamer;

/// <summary>
/// Runs a copy of each script that an entity's <see cref="ScriptContainer"/> holds, from the frame after the handle comes until
/// the handle or the entity goes.
/// </summary>
/// <remarks>
/// Each <see cref="Update"/> starts the scripts that have no copy, when the world is not loading, and gives each copy
/// the values of its slot that changed since it took them. It loads the <see cref="Script"/> and asks it for each
/// copy. A script that does not load, as when no gem reads its language, goes to the log one time and stays on its
/// entity. When the file of a script changes, its copies stop, and new copies start from the script as it loads again.
/// Each hook stops the copies whose entity or handle went. If a copy cannot be made or started, or a hook throws, the
/// error is logged and the handle is taken off the entity. A behaviour far from the cameras updates less often
/// (<see cref="Pacing"/>), unless its entity is global. Game thread.
/// </remarks>
internal sealed class Streamer(World world, Assets assets, Services services) : Disposable, IHookIntoWorldSave
{
    /// <summary>
    /// The state of a copy as JSON, which a save keeps and a copy from a save takes up.
    /// </summary>
    private readonly ScriptState _state = new();

    /// <summary>
    /// The copies that run, by their entity and script, in the order that they started.
    /// </summary>
    private readonly OrderedDictionary<(Entity Entity, AssetHandle<Script> Script), Copy> _attached = [];

    /// <summary>
    /// The slots whose copy is to be started or given the values that changed, found in the query and worked on after
    /// it, as a start can change the entities.
    /// </summary>
    private readonly List<(Entity Entity, ScriptSlot Slot)> _matching = [];

    /// <summary>
    /// Where the cameras are, as of this frame's <see cref="Update"/>.
    /// </summary>
    private readonly List<Vector3> _cameras = [];

    /// <summary>
    /// Each script that an entity names, once it has loaded or failed to; null while it loads. A load writes it on its
    /// own thread.
    /// </summary>
    private readonly ConcurrentDictionary<AssetHandle<Script>, Result<Script>?> _loaded = new();

    /// <summary>
    /// The scripts that did not load, each logged one time.
    /// </summary>
    private readonly HashSet<AssetHandle<Script>> _unmade = [];

    /// <summary>
    /// Writes the state of each copy that runs into its slot of the entity's <see cref="ScriptContainer"/>, so the save
    /// or the domain that opens again keeps it and the copy that comes from it takes it up in place of a start.
    /// </summary>
    public void OnWorldSaving()
    {
        foreach (((Entity entity, AssetHandle<Script> script), Copy copy) in _attached)
        {
            if (!IsNamed(entity, script))
                continue;

            List<KeyValuePair<string, JsonElement>> state = _state.Read(copy.Script);
            ref ScriptContainer container = ref world.Mutate<ScriptContainer>(entity);
            container.Keep(script, CollectionsMarshal.AsSpan(state));

            // The copy holds what the save just read out of it, so the set that the slot now has is no new values.
            copy.Values = GetValues(in container, script);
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

        FindCameras();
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

    [SuppressMessage(
        "Design",
        "CA1031:Do not catch general exception types",
        Justification = "Whatever a script throws as it ends, it is logged, and the others end."
    )]
    private static void End(Entity entity, IScript script)
    {
        try
        {
            script.Stop();
        }
        catch (Exception ex)
        {
            Log.Error($"Script {script.GetType().Name} on {entity} threw as it ended: {ex}");
        }
    }

    /// <summary>
    /// The values that the slot of <paramref name="script"/> holds in <paramref name="container"/>, or none when no
    /// slot holds it.
    /// </summary>
    private static ScriptValues GetValues(in ScriptContainer container, AssetHandle<Script> script)
    {
        foreach (ScriptSlot slot in container)
        {
            if (slot.Script == script)
                return slot.Values;
        }

        return ScriptValues.None;
    }

    /// <summary>
    /// Makes the copies match the slots of the entities: a copy of each script that an entity names and has none of,
    /// and the values of a slot that changed given to the copy that runs it.
    /// </summary>
    private void MatchSlots()
    {
        _matching.Clear();
        foreach (EcsChunk<ScriptContainer> chunk in world.Query<ScriptContainer>())
        {
            for (int i = 0; i < chunk.Entities.Length; i++)
            {
                foreach (ScriptSlot slot in chunk.First[i])
                {
                    if (slot.Script != AssetHandle<Script>.None && !IsTakenUp(chunk.Entities[i], slot))
                        _matching.Add((chunk.Entities[i], slot));
                }
            }
        }

        foreach ((Entity entity, ScriptSlot slot) in _matching)
        {
            // A start before this one can destroy the entity or take the handle off.
            if (!IsNamed(entity, slot.Script))
                continue;

            if (_attached.TryGetValue((entity, slot.Script), out Copy? copy))
                Tune(copy, slot, entity);
            else if (Start(entity, slot) is { } started)
            {
                if (started.Ok)
                    _attached.Add((entity, slot.Script), new Copy(started.Value, slot.Values));
                else
                    TakeOff(entity, slot.Script, $"is left off: {started.Error}");
            }
        }
    }

    /// <summary>
    /// Whether the copy of <paramref name="slot"/> runs on <paramref name="entity"/> with the set of values that the
    /// slot holds now.
    /// </summary>
    private bool IsTakenUp(Entity entity, ScriptSlot slot) =>
        _attached.TryGetValue((entity, slot.Script), out Copy? copy) && slot.Values == copy.Values;

    /// <summary>
    /// Gives <paramref name="copy"/> the values that its slot holds now, so a console line or a file that changed
    /// them reaches the script while it runs.
    /// </summary>
    [SuppressMessage(
        "Design",
        "CA1031:Do not catch general exception types",
        Justification = "Whatever a setter of the script throws, it is logged and the script ends. The others go on."
    )]
    private void Tune(Copy copy, ScriptSlot slot, Entity entity)
    {
        try
        {
            _state.Set(slot.Values, copy.Script, entity);
        }
        catch (Exception ex)
        {
            // The next hook finds the handle gone, ends the copy and takes it off the list.
            TakeOff(entity, slot.Script, $"threw as it took up new values and ends: {ex}");

            return;
        }

        copy.Values = slot.Values;
    }

    /// <summary>
    /// Finds where each <see cref="Camera"/> is.
    /// </summary>
    private void FindCameras()
    {
        _cameras.Clear();
        foreach (EcsChunk<Transform, Camera> chunk in world.Query<Transform, Camera>())
        {
            for (int i = 0; i < chunk.Entities.Length; i++)
            {
                _cameras.Add(chunk.First[i].Position);
            }
        }
    }

    /// <summary>
    /// Gets the frames between two updates of the behaviour of <paramref name="entity"/>: 1 for a global entity or one
    /// with no place, else by its distance from the nearest camera.
    /// </summary>
    private int GetIntervalFrames(Entity entity)
    {
        bool isGlobal = world.Has<Tags>(entity) && world.Get<Tags>(entity).Has(Tag.Global);
        if (isGlobal || !world.Has<Transform>(entity))
            return 1;

        return Pacing.GetIntervalFrames(world.Get<Transform>(entity).Position, CollectionsMarshal.AsSpan(_cameras));
    }

    /// <summary>
    /// Whether <paramref name="entity"/> is alive and its <see cref="ScriptContainer"/> holds <paramref name="script"/>.
    /// </summary>
    private bool IsNamed(Entity entity, AssetHandle<Script> script) =>
        world.IsAlive(entity) && world.Has<ScriptContainer>(entity) && world.Get<ScriptContainer>(entity).Has(script);

    /// <summary>
    /// Logs why <paramref name="script"/> failed on <paramref name="entity"/>, and takes its handle off the entity, so it
    /// is not tried again.
    /// </summary>
    private void TakeOff(Entity entity, AssetHandle<Script> script, string why)
    {
        Log.Error($"Script {assets.GetPath(script) ?? script.ToString()} on {entity} {why}");
        if (IsNamed(entity, script))
            world.Mutate<ScriptContainer>(entity).Remove(script);
    }

    /// <summary>
    /// Stops each copy of <paramref name="script"/> and forgets what loaded of it, so the next <see cref="MatchSlots"/>
    /// starts its copies from the script as it loads now.
    /// </summary>
    private void Forget(AssetHandle<Script> script)
    {
        _loaded.TryRemove(script, out _);
        _unmade.Remove(script);
        for (int i = _attached.Count - 1; i >= 0; i--)
        {
            ((Entity entity, AssetHandle<Script> attached), Copy copy) = _attached.GetAt(i);
            if (attached != script)
                continue;

            End(entity, copy.Script);
            _attached.RemoveAt(i);
        }
    }

    /// <summary>
    /// The loaded <paramref name="script"/>; null while it loads, and when it did not load, which the log tells one
    /// time.
    /// </summary>
    private Script? FindLoaded(AssetHandle<Script> script)
    {
        if (!_loaded.TryGetValue(script, out Result<Script>? loaded))
        {
            _loaded[script] = null;
            LoadAsync(script).FireAndForget();
        }

        if (loaded is not { } done)
            return null;

        if (!done.Ok && _unmade.Add(script))
            Log.Error($"Script {assets.GetPath(script) ?? script.ToString()} runs nowhere: {done.Error}");

        return done.Ok ? done.Value : null;
    }

    private async Task LoadAsync(AssetHandle<Script> script) =>
        _loaded[script] = await assets.LoadAsync(script, null, CancellationToken.None).ConfigureAwait(false);

    /// <summary>
    /// Makes a copy of the script of <paramref name="slot"/> for <paramref name="entity"/>, sets the values of the slot
    /// on it and starts it, or gives why not; null while the script loads, and when it did not load.
    /// </summary>
    [SuppressMessage(
        "Design",
        "CA1031:Do not catch general exception types",
        Justification = "Whatever a script throws as the copy is made or started, the entity goes without it."
    )]
    private Result<IScript>? Start(Entity entity, ScriptSlot slot)
    {
        if (FindLoaded(slot.Script) is not { } script)
            return null;

        try
        {
            Result<IScript> made = script.Create();
            if (!made.Ok)
                return made;

            _state.Set(slot.Values, made.Value, entity);
            made.Value.Start(entity, world, services);

            return made;
        }
        catch (Exception ex)
        {
            return Result.Failure($"it threw as it was made or started: {ex}");
        }
    }

    /// <summary>
    /// Calls <paramref name="hook"/> on each behaviour, in the order that they started. A copy whose entity or handle
    /// went ends instead, also when a behaviour before it in the same hook did that. A behaviour that throws ends.
    /// </summary>
    /// <remarks>
    /// <see cref="IBehavior.FixedUpdate"/> runs at each step. <see cref="IBehavior.Update"/> and
    /// <see cref="IBehavior.LateUpdate"/> run only in the frames that the behaviour is due, with the time since its last
    /// update as the frame's deltas, so it moves as far as it would at each frame.
    /// </remarks>
    [SuppressMessage(
        "Design",
        "CA1031:Do not catch general exception types",
        Justification = "Whatever a behaviour throws, it is logged and the behaviour ends. The others go on."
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
                _attached.RemoveAt(i);
                i--;
                TakeOff(entity, script, $"threw in {hook} and ends: {ex}");
            }
        }
    }

    /// <summary>
    /// Calls <paramref name="hook"/> on <paramref name="behavior"/>, when it is due in this frame.
    /// </summary>
    private void RunBehavior(Hook hook, Entity entity, Copy copy, IBehavior behavior, in Frame frame)
    {
        // Update works out how often the behaviour is due, and LateUpdate keeps to what Update found.
        if (hook == Hook.Update)
            copy.IntervalFrames = GetIntervalFrames(entity);

        if (hook != Hook.FixedUpdate && !Pacing.IsDue(entity, frame.Index, copy.IntervalFrames))
            return;

        switch (hook)
        {
            case Hook.Update:
                behavior.Update(copy.GetCallFrame(frame));
                break;
            case Hook.FixedUpdate:
                behavior.FixedUpdate(frame);
                break;
            case Hook.LateUpdate:
                behavior.LateUpdate(copy.GetCallFrame(frame));
                copy.LastCalled = frame;
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(hook), hook, "There is no such hook.");
        }
    }

    /// <summary>
    /// A hook of <see cref="IBehavior"/>.
    /// </summary>
    private enum Hook : byte
    {
        Update,
        FixedUpdate,
        LateUpdate,
    }

    /// <summary>
    /// A copy of a script that runs on an entity, and how often it updates.
    /// </summary>
    private sealed class Copy(IScript script, ScriptValues values)
    {
        public IScript Script { get; } = script;

        /// <summary>
        /// The values of its slot that it took up last.
        /// </summary>
        public ScriptValues Values { get; set; } = values;

        /// <summary>
        /// The frames between two updates, as this frame's <see cref="Update"/> found.
        /// </summary>
        public int IntervalFrames { get; set; } = 1;

        /// <summary>
        /// The frame of its last <see cref="IBehavior.LateUpdate"/>, or null before the first.
        /// </summary>
        public Frame? LastCalled { get; set; }

        /// <summary>
        /// Gets <paramref name="frame"/> with the time since <see cref="LastCalled"/> as its deltas.
        /// </summary>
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
