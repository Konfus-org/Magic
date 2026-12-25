using System.Drawing;
using System.Numerics;
using System.Runtime.InteropServices;
using Magic.DeferredRendering;
using Magic.Ecs;
using Magic.Ecs.Components;
using Magic.Graphics.Api;
using Magic.Graphics.Graph;
using Magic.Graphics.Output;
using Magic.Graphics.Shaders;
using Magic.Graphics.Steps;
using Magic.Graphics.Views;
using Magic.Graphics.Worlds;
using Magic.Media;
using Magic.Threading;

namespace Magic.ProbeReflections;

/// <summary>
/// The cubes of each <see cref="Reflection"/> that a view sees, and the probes that the shading of the view reads.
/// </summary>
/// <remarks>
/// <para>
/// The light step runs for each camera's view. It finds the probes whose boxes meet the view's frustum, at most
/// <see cref="GpuReflectionProbes.MaxCount"/>, nearest the camera first, and gives the shading the filtered light of
/// each one that has it. It filters a probe's cube once, in the frame after its last face is new. A view that sees no
/// probe gets none, and the frame records nothing for it.
/// </para>
/// <para>
/// The capture step runs once a frame, before the views. A probe that a view saw in the last frames, and whose cube is
/// missing, that moved, whose sun turned more than a texel of its cube or changed its light since its cube was drawn,
/// or whose world got its instances again since then, asks for one capture view a frame from its place: a face of its
/// cube. One probe draws at a time. The face step copies the capture view's picture into the face of the cube, in nits.
/// A probe keeps its cube while no view sees it, and draws it again only when it is lost, so it costs nothing out of
/// view.
/// </para>
/// <para>
/// Render thread, but for <see cref="Publish"/>.
/// </para>
/// </remarks>
internal sealed class Renderer
{
    /// <summary>
    /// The debug view of the probes: the six faces of the cube of the nearest probe that the view sees.
    /// </summary>
    internal static readonly DebugView FacesView = new(
        "ProbeReflections",
        "Faces",
        "The six faces of the cube of the nearest probe that the view sees, +X, -X and +Y on top, -Y, +Z and -Z below."
    );

    // Texels along an edge of a face of a cube. 128 is the lower-end value of Godot's setting
    // rendering/reflections/reflection_atlas/reflection_size (https://github.com/godotengine/godot, commit
    // 1c20993ef3873430525f437aba20de7a7996c312, servers/rendering/rendering_server.cpp: 256 on desktop, 128 on
    // mobile; MIT). Magic takes the lower value because the cost is six capture views of Supersampling
    // times this size, one a frame, and the filter's mip chain of the cube. The probes are for the rough reflection
    // of the sky and the nearby scene, so a face of 128 texels (about 0.7 degrees a texel) is enough.
    private const int CubeFaceSize = 128;

    // How many times larger than a face a capture view draws along each edge. The copy averages each block of texels
    // into one, which smooths the steps of the edges: a capture view has no temporal anti-aliasing. 2 is the least
    // that averages. It is Magic's own value, and no engine's default holds it: the copy is a box filter, so 2 gives
    // four samples for each texel at four times the cost of a capture view, and a larger value costs more for a
    // small gain on a cube that the filter blurs.
    private const int Supersampling = 2;

    // The field of view of a face, in degrees: a quarter turn, so the six faces meet.
    private const float FaceFieldOfView = 90;

    // The runs of the capture step after a view last saw a probe in which the probe still draws its cube. The capture
    // step runs before the light step of the views, so a probe that a view saw in the frame before is 1 run old.
    private const uint SeenRuns = 1;

    private readonly Mailbox<List<WorldProbe>> _published = new();

    private readonly Assets _assets;

    private readonly IEcs _ecs;

    private readonly ShaderEntry _copy;

    private readonly ShaderEntry _show;

    // The cube of each probe for each camera's view that saw it.
    private readonly Dictionary<(int View, Entity Probe), ProbeCube> _cubes = [];

    private readonly HashSet<Entity> _alive = [];

    // The nearest probe with light that each camera's view saw, by the view's index, for the debug view.
    private readonly Dictionary<int, ProbeCube> _nearest = [];

    private readonly List<(int View, Entity Probe)> _gone = [];

    private readonly List<(float Distance, int Index)> _inView = [];

    // The light of each probe of a view, which its row of the shading names.
    private readonly Resource[] _linked = new Resource[GpuReflectionProbes.MaxCount];

    private readonly CaptureView[] _capture = new CaptureView[1];

    // The probes of the world that the game thread published last.
    private List<WorldProbe>? _probes;

    // The probe whose faces are being drawn, or none.
    private ProbeCube? _capturing;

    private int _cubeNames;

    // The runs of the capture step. The frames without a world have none, so a probe stays seen across them and draws
    // its cube at once after them.
    private uint _captureRuns;

    internal Renderer(Assets assets, IEcs ecs)
    {
        _assets = assets;
        _ecs = ecs;
        _copy = ShaderEntry.Create(assets, "ProbeReflections/ProbeFace", "CopyProbeFace");
        _show = ShaderEntry.Create(assets, "ProbeReflections/ProbeFace", "ShowProbeFaces");
    }

    /// <summary>
    /// Gives the renderer the probes of the world.
    /// </summary>
    /// <remarks>
    /// Call it on the game thread.
    /// </remarks>
    public void Publish()
    {
        List<WorldProbe> probes = _published.Back;
        probes.Clear();
        foreach (EcsChunk<Transform, Reflection> chunk in _ecs.Query<Transform, Reflection>())
        {
            for (int i = 0; i < chunk.Entities.Length; i++)
            {
                Transform transform = chunk.First[i];
                probes.Add(new WorldProbe(chunk.Entities[i], transform.Position, transform.Rotation, chunk.Second[i]));
            }
        }

        _published.Publish();
    }

    /// <summary>
    /// The capture step: keeps the cube of each probe, and asks for the face that this frame draws.
    /// </summary>
    /// <returns>The capture view of the face, or none while no probe in view draws its cube.</returns>
    public CaptureViews? RenderCaptures(in RenderFrame frame, RenderGraph graph, in GpuWorld world)
    {
        _captureRuns++;
        _probes = _published.TakeNewest();
        KeepCubes(frame, graph);
        if (!graph.IsReady(frame, _copy))
            return null;

        Sun? sun = world.Sun;
        (int Count, uint Version) instances = (world.InstanceCount, world.InstancesVersion);

        // A cube draws one face a frame, so a sun that turns a texel costs a sixth of a cube in each of 6 frames, and
        // not a whole cube in one. The source of the method: Godot's reflection probe update, which runs one step of a
        // probe each frame, in RendererSceneCull::_render_reflection_probe_step and reflection_probe_render_list of
        // servers/rendering/renderer_scene_cull.cpp (https://github.com/godotengine/godot, commit
        // 1c20993ef3873430525f437aba20de7a7996c312, MIT). The order of the faces and the restart on a turn of the sun
        // are Magic's own.
        if (_capturing is null && FindOldCube(sun, instances) is { } old)
        {
            old.CaptureCentre = old.Position;
            old.CaptureSun = sun;
            old.CaptureInstances = instances;
            old.NextFace = 0;
            _capturing = old;
        }

        if (_capturing is not { } capturing)
            return null;

        // A face's texels lie in the directions of sample_cube_dir in DeferredRendering/CubeFaces.slang.
        _capture[0] = new CaptureView(
            capturing.CaptureCentre,
            Quaternion.CreateFromRotationMatrix(CubeFaces.GetRotation(capturing.NextFace)),
            FaceFieldOfView,
            new Size(CubeFaceSize * Supersampling, CubeFaceSize * Supersampling),
            capturing.View
        );

        return new CaptureViews(_capture);
    }

    /// <summary>
    /// The face step: the picture of the capture view of a probe into its face of the probe's cube, or the debug
    /// view.
    /// </summary>
    /// <returns>The debug view's picture while it shows on a camera's view; else none, and the picture stays.</returns>
    public Picture? RenderFace(in RenderFrame frame, RenderGraph graph, in ProbeFaceInputs input)
    {
        RenderView view = input.View;
        if (view.CaptureOf is null)
            return frame.DebugView == FacesView ? ShowFaces(frame, graph, view, input.Picture) : null;

        // The capture step asks for one capture view a frame, the one of the cube that it draws.
        if (_capturing is not { } cube || view.CaptureOf != cube.View)
            return null;

        RenderFrame cubeFrame = frame.ForView(cube.View);
        GpuTexture environment = cube.Filter.GetEnvironment(cubeFrame, graph).Resource;
        GpuTexture picture = input.Picture.Hdr;
        GpuBuffer constants = graph.GetConstants(
            frame,
            ProbeReflectionsResources.ProbeFaceConstants,
            new CopyProbeFaceConstants
            {
                Picture = picture.Id,
                Cube = environment.Id,
                Face = (uint)cube.NextFace,
                NitsPerUnit = 1 / view.Exposure,
            }
        );
        if (frame.LacksResource)
            return null;

        graph
            .Compute("Probe face", _copy, new GpuConstants(constants.Id), DeferredStage.Resolve)
            .Reads(constants, picture)
            .Writes(environment, 0)
            .DispatchOver(CubeFaceSize, CubeFaceSize);
        cube.NextFace++;
        if (cube.NextFace == CubeFaces.Count)
        {
            cube.HasCube = true;
            cube.IsNew = true;
            _capturing = null;
        }

        return null;
    }

    /// <summary>
    /// The light step: the probes that the view sees, with their light, and the filter of a probe whose cube is new.
    /// </summary>
    /// <returns>The probes, or none for a capture view and while the view sees no probe with light.</returns>
    public ReflectionProbes? RenderProbes(in RenderFrame frame, RenderGraph graph, in RenderView view)
    {
        // A capture view takes the room light fill, so a probe does not reflect itself.
        if (view.CaptureOf is not null)
            return null;

        if (_probes is not { Count: > 0 } probes)
        {
            _nearest.Remove(view.Index);

            return null;
        }

        FindProbesInView(view, probes);
        GpuReflectionProbes rows = default;
        int count = 0;
        foreach ((_, int index) in _inView)
        {
            if (count == GpuReflectionProbes.MaxCount)
                break;

            WorldProbe probe = probes[index];
            // The cube of the probe for this view, made when it is new, at the probe's place.
            if (!_cubes.TryGetValue((view.Index, probe.Entity), out ProbeCube? cube))
            {
                EnvironmentFilter filter = new(_assets, $"Probe {_cubeNames++}", CubeFaceSize, hasDiffuse: false);
                cube = new ProbeCube(view.Index, filter);
                _cubes.Add((view.Index, probe.Entity), cube);
            }

            cube.Position = probe.Position;
            cube.SeenRun = _captureRuns;
            if (!cube.HasCube || !cube.Filter.IsReady(frame, graph))
                continue;

            // The cube that the graph holds while a probe draws it again is part old and part new: the filter keeps
            // the light of the last whole cube, and the shading keeps its centre, so the two agree.
            bool isFiltered = cube.IsNew;
            GpuTexture environment = cube.Filter.GetEnvironment(frame, graph).Resource;
            EnvironmentLight? light = cube.Filter.Render(
                frame,
                graph,
                environment,
                isFiltered,
                isFiltered ? cube.Filter.Whole : [],
                DeferredStage.Lighting
            );
            if (light is not { } filtered)
                continue;

            if (isFiltered)
                cube.ShadedCentre = cube.CaptureCentre;

            cube.IsNew = false;
            cube.IsLit = true;
            if (count == 0)
                _nearest[view.Index] = cube;

            rows[count] = new GpuReflectionProbe
            {
                Center = cube.ShadedCentre,
                Environment = filtered.Constants.Id,
                Rotation = probe.Rotation,
                HalfSize = probe.Probe.Size / 2,
                Falloff = probe.Probe.Falloff,

                // Bevy's ParallaxCorrection::Auto: with no size of its own, the reflected box is the box that the probe
                // lights.
                ReflectedHalfSize =
                    (probe.Probe.ReflectedSize == Vector3.Zero ? probe.Probe.Size : probe.Probe.ReflectedSize) / 2,
            };
            _linked[count] = filtered.Constants;
            count++;
        }

        // A view that sees no lit probe shows none in the debug view.
        if (count == 0)
        {
            _nearest.Remove(view.Index);

            return null;
        }

        GpuBuffer buffer = graph.GetConstants(frame, ProbeReflectionsResources.ReflectionProbes, rows);
        if (frame.LacksResource)
            return null;

        graph.Link(buffer, _linked.AsSpan(0, count));

        return new ReflectionProbes(buffer);
    }

    // Whether a probe draws its cube again: it has none, it moved, the world's instances were made again or changed
    // in count, its sun turned more than a texel of the cube (EnvironmentFilter.TexelAngleCosine), so
    // that the light and the shadows in the cube moved by a texel, or its sun changed in another way. It is the rule
    // of the sky's light (SkyLight.Render of the Sky gem). The moon at midnight stands where the sun
    // stood at noon, so the direction alone does not tell a new light.
    private static bool IsOld(ProbeCube cube, Sun? sun, (int Count, uint Version) instances)
    {
        // The places are copies of the same value, so a probe that did not move has its capture centre exactly.
        if (!cube.HasCube || cube.Position != cube.CaptureCentre)
            return true;

        // A cube that was drawn while the world loaded shows a world without its instances.
        if (instances != cube.CaptureInstances)
            return true;

        if (sun is not { } now || cube.CaptureSun is not { } drawn)
            return sun != cube.CaptureSun;

        return now with { DirectionToLight = drawn.DirectionToLight } != drawn
            || Vector3.Dot(now.DirectionToLight, drawn.DirectionToLight) < cube.Filter.TexelAngleCosine;
    }

    // Finds the first cube of a probe in view that must be drawn again, or none. A whole cube that the filter has not
    // yet taken is not drawn over.
    private ProbeCube? FindOldCube(Sun? sun, (int Count, uint Version) instances)
    {
        foreach (ProbeCube cube in _cubes.Values)
        {
            if (_captureRuns - cube.SeenRun <= SeenRuns && !cube.IsNew && IsOld(cube, sun, instances))
                return cube;
        }

        return null;
    }

    // The debug view: the faces of the nearest probe's cube over the picture, or none while the view sees no probe.
    private Picture? ShowFaces(in RenderFrame frame, RenderGraph graph, in RenderView view, in Picture picture)
    {
        if (!_nearest.TryGetValue(view.Index, out ProbeCube? cube) || !graph.IsReady(frame, _show))
            return null;

        GpuTexture environment = cube.Filter.GetEnvironment(frame.ForView(cube.View), graph).Resource;
        GpuTexture shown = graph.GetTexture(
            frame,
            new TextureDescription(
                ProbeReflectionsResources.ProbeFaces,
                picture.Size.Width,
                picture.Size.Height,
                GpuFormat.R16G16B16A16Sfloat
            )
        );
        if (frame.LacksResource)
            return null;

        graph
            .Compute(
                "Probe faces",
                _show,
                new GpuConstants(environment.Id, shown.Id, BitConverter.SingleToUInt32Bits(view.Exposure)),
                DeferredStage.Resolve
            )
            .Reads(environment)
            .Writes(shown)
            .DispatchOver(picture.Size.Width, picture.Size.Height);

        return picture with
        {
            Hdr = shown,
        };
    }

    // Fills _inView with the probes whose boxes can meet the view's frustum, by the sphere round each
    // box, nearest the camera first.
    private void FindProbesInView(in RenderView view, List<WorldProbe> probes)
    {
        GpuFrustum frustum = GpuFrustum.FromClipFromWorld(view.Matrices.ClipFromWorld);
        _inView.Clear();
        for (int i = 0; i < probes.Count; i++)
        {
            WorldProbe probe = probes[i];
            float radius = probe.Probe.Size.Length() / 2;
            if (!frustum.IntersectsSphere(probe.Position, radius))
                continue;

            // The metres from the camera to the sphere: 0 inside it.
            float distance = MathF.Max(Vector3.Distance(view.Matrices.Position, probe.Position) - radius, 0);
            _inView.Add((distance, i));
        }

        _inView.Sort();
    }

    // Asks the graph for each cube and its light, so it keeps them while no view sees the probe, and draws a cube
    // again when the graph lost it. A probe that the world no longer holds loses its cube.
    private void KeepCubes(in RenderFrame frame, RenderGraph graph)
    {
        _alive.Clear();
        foreach (WorldProbe probe in _probes ?? [])
        {
            _alive.Add(probe.Entity);
        }

        _gone.Clear();
        foreach (((int view, Entity entity) key, ProbeCube cube) in _cubes)
        {
            if (!_alive.Contains(key.entity))
            {
                _gone.Add(key);

                continue;
            }

            RenderFrame cubeFrame = frame.ForView(cube.View);
            // Each ask keeps its cube for this frame, so both are asked first. A cube that the graph lost counts only
            // while the probe has a cube or draws one.
            bool isEnvironmentStale = cube.Filter.GetEnvironment(cubeFrame, graph).IsStale;
            bool isLightLost = cube.Filter.IsLightStale(cubeFrame, graph);
            bool isDrawing = cube == _capturing && cube.NextFace > 0;
            bool isCubeLost = isEnvironmentStale && (cube.HasCube || isDrawing);
            if (isCubeLost || (isLightLost && cube.IsLit && !cube.IsNew))
            {
                cube.HasCube = false;
                cube.IsNew = false;
                cube.IsLit = false;
                cube.NextFace = 0;
            }
        }

        foreach ((int view, Entity entity) key in _gone)
        {
            if (_cubes[key] == _capturing)
                _capturing = null;

            if (_nearest.TryGetValue(key.view, out ProbeCube? nearest) && nearest == _cubes[key])
                _nearest.Remove(key.view);

            _cubes.Remove(key);
        }
    }

    // The twin of CopyProbeFaceConstants in ProbeReflections/ProbeFace.slang.
    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    private record struct CopyProbeFaceConstants
    {
        public uint Picture;

        public uint Cube;

        public uint Face;

        public float NitsPerUnit;
    }

    // A probe of the world as the game thread saw it.
    private readonly record struct WorldProbe(Entity Entity, Vector3 Position, Quaternion Rotation, Reflection Probe);

    // The cube of one probe for one camera's view: where it was drawn from, and its light.
    private sealed class ProbeCube(int view, EnvironmentFilter filter)
    {
        // The camera's view whose shadows and light the capture views use, and whose graph keeps the cube.
        public int View { get; } = view;

        public EnvironmentFilter Filter { get; } = filter;

        // The centre of the cube whose light the shading reads.
        public Vector3 ShadedCentre { get; set; }

        // Where the probe is.
        public Vector3 Position { get; set; }

        // Where the probe was when its cube started to be drawn: the point that all its faces are drawn from.
        public Vector3 CaptureCentre { get; set; }

        // The sun when the cube started to be drawn, or none.
        public Sun? CaptureSun { get; set; }

        // The count of the world's instances when the cube started to be drawn, and the count of the times that they
        // were made again.
        public (int Count, uint Version) CaptureInstances { get; set; }

        // The face that the next capture view draws.
        public int NextFace { get; set; }

        // Whether all six faces of a cube were drawn.
        public bool HasCube { get; set; }

        // Whether the cube is whole and not yet filtered.
        public bool IsNew { get; set; }

        // Whether the filter made the light of a cube.
        public bool IsLit { get; set; }

        // The run of the capture step in whose frame a view last saw the probe.
        public uint SeenRun { get; set; }
    }
}

/// <summary>
/// What the face step takes for each view: the view and its lit picture.
/// </summary>
internal readonly record struct ProbeFaceInputs(RenderView View, Picture Picture);
