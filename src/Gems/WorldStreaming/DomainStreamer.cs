using System.Drawing;
using System.Numerics;
using Magic.Debugging;
using Magic.Ecs;
using Magic.Graphics.Views;
using Magic.Media;
using Magic.Platform;
using Magic.Resources.Components;
using Magic.Utils;
using Magic.Worlds;

namespace Magic.WorldStreaming;

/// <summary>
/// Loads each domain with bounds of the open realm that a camera is near or sees, and unloads the ones that no camera
/// was near or saw for a time.
/// </summary>
/// <remarks>
/// <para>
/// A camera sees as far as its <see cref="Camera.Far"/>, so a camera with no far limit loads each domain in front of
/// it. Only a camera that draws into the window counts.
/// </para>
/// <para>
/// It starts one load in each frame, the nearest domain first, because the entities of a domain arrive in one frame.
/// What is loaded is read from the world in each frame, so a domain that a save put back is one of its own. Game
/// thread.
/// </para>
/// </remarks>
internal sealed class DomainStreamer(StreamingSettings settings, IWindow? window, Log log) : IWorldStreaming
{
    // The loads that run, by the domain and the place where it goes.
    private readonly Dictionary<(AssetHandle<Domain>, Vector3), Task<Result<LoadedDomain>>> _loads = [];

    // The domains of the world, by the same key. Filled again in each frame.
    private readonly Dictionary<(AssetHandle<Domain>, Vector3), LoadedDomain> _loaded = [];

    // The domains with bounds of the realm.
    private readonly HashSet<(AssetHandle<Domain>, Vector3)> _streamed = [];

    // The domains that did not load. Each is tried one time for a realm, so the log has its error one time.
    private readonly HashSet<(AssetHandle<Domain>, Vector3)> _failed = [];

    // The app time at which a camera was last near each domain or saw it.
    private readonly Dictionary<(AssetHandle<Domain>, Vector3), double> _wantedSecs = [];

    private readonly List<(AssetHandle<Domain>, Vector3)> _ended = [];

    // The cameras of the frame.
    private readonly List<(Vector3 Position, GpuFrustum Frustum)> _views = [];

    private LoadedRealm? _realm;

    public void Update(World world, in Frame frame)
    {
        if (!ReferenceEquals(world.Realm, _realm))
            SetRealm(world.Realm);

        EndLoads(world);
        if (_realm is null)
            return;

        ReadViews(world.Entities);
        _loaded.Clear();
        foreach (LoadedDomain domain in world.Domains)
        {
            _loaded[(domain.Asset, domain.Position)] = domain;
        }

        (AssetHandle<Domain> Asset, Vector3 Position)? nearest = null;
        float least = float.PositiveInfinity;
        foreach (RealmDomain entry in _realm.Domains)
        {
            if (entry.Bounds is not { } bounds)
                continue;

            (AssetHandle<Domain>, Vector3) key = (entry.Domain, bounds.Min);
            float distance = GetDistance(bounds);
            bool isWanted = distance <= settings.Distance || IsSeen(bounds);
            if (isWanted)
                _wantedSecs[key] = frame.AppSec;

            if (_loaded.TryGetValue(key, out LoadedDomain? loaded))
            {
                // A domain that something else loaded, such as a save, gets the same time to be wanted.
                if (!_wantedSecs.TryGetValue(key, out double wantedSec))
                    _wantedSecs[key] = wantedSec = frame.AppSec;

                if (frame.AppSec - wantedSec < settings.UnloadSec)
                    continue;

                world.Unload(loaded);
                _wantedSecs.Remove(key);
            }
            else if (isWanted && distance < least && !_loads.ContainsKey(key) && !_failed.Contains(key))
            {
                least = distance;
                nearest = key;
            }
        }

        if (nearest is { } next)
        {
            _loads[next] = world.LoadAsync(next.Asset, next.Position, progress: null, CancellationToken.None);
        }
    }

    private void SetRealm(LoadedRealm? realm)
    {
        _realm = realm;
        _failed.Clear();
        _wantedSecs.Clear();
        _streamed.Clear();
        foreach (RealmDomain entry in realm?.Domains ?? [])
        {
            if (entry.Bounds is { } bounds)
                _streamed.Add((entry.Domain, bounds.Min));
        }
    }

    // Takes each load that ended out of _loads. A domain that arrives after its realm closed is unloaded.
    private void EndLoads(World world)
    {
        foreach (((AssetHandle<Domain>, Vector3) key, Task<Result<LoadedDomain>> load) in _loads)
        {
            if (!load.IsCompleted)
                continue;

            _ended.Add(key);
            Result<LoadedDomain> loaded = load is { IsCompletedSuccessfully: true, Result: { } result }
                ? result
                : Result.Failure(load.Exception?.Message ?? "The load was cancelled.");
            if (!loaded.Ok)
            {
                _failed.Add(key);
                log.Error($"The domain at {key.Item2} did not load: {loaded.Error}");
            }
            else if (!_streamed.Contains(key))
                world.Unload(loaded.Value);
        }

        foreach ((AssetHandle<Domain>, Vector3) key in _ended)
        {
            _loads.Remove(key);
        }

        _ended.Clear();
    }

    private void ReadViews(IEcs ecs)
    {
        // A headless run has no window: its cameras see as into a 16:9 one.
        Size size = window is null ? new Size(16, 9) : new Size(window.Width, window.Height);
        _views.Clear();
        foreach (EcsChunk<Transform, Camera> chunk in ecs.Query<Transform, Camera>())
        {
            for (int i = 0; i < chunk.Entities.Length; i++)
            {
                Camera camera = chunk.Second[i];
                if (!camera.Target.IsWindow)
                    continue;

                // As the renderer makes the view: the camera looks along its +Z, without scale.
                Transform transform = chunk.First[i];
                Matrix4x4 worldFromView =
                    Matrix4x4.CreateFromQuaternion(Quaternion.Normalize(transform.Rotation))
                    * Matrix4x4.CreateTranslation(transform.Position);
                Matrix4x4.Invert(worldFromView, out Matrix4x4 viewFromWorld);
                Rectangle section = camera.Target.GetWindowSection(size);
                Matrix4x4 clipFromView = ViewMatrices.CreatePerspectiveInfiniteReverse(
                    camera.FieldOfView * (MathF.PI / 180),
                    Math.Max(section.Width, 1) / (float)Math.Max(section.Height, 1),
                    camera.Near
                );
                GpuFrustum frustum = GpuFrustum
                    .FromClipFromWorld(viewFromWorld * clipFromView)
                    .WithFar(viewFromWorld, camera.Far);
                _views.Add((transform.Position, frustum));
            }
        }
    }

    // The metres from the nearest camera to the nearest place of the bounds, 0 for a camera in them, and infinity with
    // no camera.
    private float GetDistance(Bounds bounds)
    {
        float least = float.PositiveInfinity;
        foreach ((Vector3 position, GpuFrustum _) in _views)
        {
            Vector3 outside = Vector3.Max(Vector3.Max(bounds.Min - position, position - bounds.Max), Vector3.Zero);
            least = Math.Min(least, outside.Length());
        }

        return least;
    }

    // Whether a camera sees the sphere around the bounds.
    private bool IsSeen(Bounds bounds)
    {
        Vector3 center = (bounds.Min + bounds.Max) / 2;
        float radius = (bounds.Max - bounds.Min).Length() / 2;
        foreach ((Vector3 _, GpuFrustum frustum) in _views)
        {
            if (frustum.IntersectsSphere(center, radius))
                return true;
        }

        return false;
    }
}
