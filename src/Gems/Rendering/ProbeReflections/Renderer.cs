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
/// The light step runs for each camera's view. It finds the probes whose spheres meet the view's frustum, at most
/// <see cref="GpuReflectionProbes.MaxCount"/>, nearest the camera first, and gives the shading the filtered light of
/// each one that has it. It filters a probe's cube once, in the frame after its last face is new. A view that sees no
/// probe gets none, and the frame records nothing for it.
/// </para>
/// <para>
/// The capture step runs once a frame, before the views. A probe that a view saw in the last frames, and whose cube is
/// missing, that moved, or whose sun turned more than a texel of its cube since its cube was drawn, asks
/// for one capture view a frame from its place: a face of its cube. One probe draws at a time. The face step copies the
/// capture view's picture into the face of the light cube, in nits, and the distance to its nearest surfaces into the
/// face of the distance cube. A probe keeps its cubes while no view sees it, and draws them again only when one is lost,
/// so it costs nothing out of view.
/// </para>
/// <para>
/// Render thread, but for <see cref="Publish"/>.
/// </para>
/// </remarks>
public sealed class Renderer(Assets assets)
    : IRender<GpuWorld, CaptureViews>,
        IRender<ProbeFaceInputs, Picture>,
        IRender<RenderView, ReflectionProbes>
{
    /// <summary>
    /// The debug view of the probes: the six faces of the cube of the nearest probe that the view sees.
    /// </summary>
    internal static readonly DebugView FacesView = new(
        "ProbeReflections",
        "Faces",
        "The six faces of the cube of the nearest probe that the view sees, +X, -X and +Y on top, -Y, +Z and -Z below."
    );

    /// <summary>
    /// Texels along an edge of a face of a cube. 128 is the lower-end value of Godot's setting
    /// <c>rendering/reflections/reflection_atlas/reflection_size</c> (godotengine/godot, commit
    /// 1c20993ef3873430525f437aba20de7a7996c312, <c>servers/rendering/rendering_server.cpp</c>: 256 on desktop, 128 on
    /// mobile; MIT). Magic takes the lower value because the cost is six capture views of <see cref="Supersampling"/>
    /// times this size, one a frame, and the filter's mip chain of the cube. The probes are for the rough reflection
    /// of the sky and the nearby scene, so a face of 128 texels (about 0.7 degrees a texel) is enough.
    /// </summary>
    private const int CubeFaceSize = 128;

    /// <summary>
    /// How many times larger than a face a capture view draws along each edge. The copy averages each block of texels
    /// into one, which smooths the steps of the edges: a capture view has no temporal anti-aliasing. 2 is the least
    /// that averages. It is Magic's own value, and no engine's default holds it: the copy is a box filter, so 2 gives
    /// four samples for each texel at four times the cost of a capture view, and a larger value costs more for a
    /// small gain on a cube that the filter blurs.
    /// </summary>
    private const int Supersampling = 2;

    /// <summary>
    /// The format of the distance cube: a 32-bit float, which a storage image of every GPU can hold.
    /// </summary>
    private const GpuFormat DistanceFormat = GpuFormat.R32Sfloat;

    /// <summary>
    /// The field of view of a face, in degrees: a quarter turn, so the six faces meet.
    /// </summary>
    private const float FaceFieldOfView = 90;

    /// <summary>
    /// The frames after a view last saw a probe in which the probe still draws its cube. The capture step runs before
    /// the light step of the views, so a probe that a view saw in the frame before is 1 frame old.
    /// </summary>
    private const uint SeenFrames = 1;

    private readonly Mailbox<WorldProbes> _published = new();

    private readonly ShaderEntry _copy = ShaderEntry.Create(assets, "ProbeReflections/ProbeFace", "CopyProbeFace");

    private readonly ShaderEntry _show = ShaderEntry.Create(assets, "ProbeReflections/ProbeFace", "ShowProbeFaces");

    /// <summary>
    /// The cube of each probe for each camera's view that saw it.
    /// </summary>
    private readonly Dictionary<(int View, Entity Probe), ProbeCube> _cubes = [];

    private readonly HashSet<Entity> _alive = [];

    /// <summary>
    /// The nearest probe with light that each camera's view saw, by the view's index, for the debug view.
    /// </summary>
    private readonly Dictionary<int, ProbeCube> _nearest = [];

    private readonly List<(int View, Entity Probe)> _gone = [];

    private readonly List<(float Distance, int Index)> _inView = [];

    /// <summary>
    /// The light and the distance cube of each probe of a view, which its row of the shading names.
    /// </summary>
    private readonly Resource[] _linked = new Resource[2 * GpuReflectionProbes.MaxCount];

    private readonly CaptureView[] _capture = new CaptureView[1];

    /// <summary>
    /// The probes of the world that the game thread published last.
    /// </summary>
    private WorldProbes? _probes;

    /// <summary>
    /// The probe whose faces are being drawn, or none.
    /// </summary>
    private ProbeCube? _capturing;

    private uint _frame;

    private int _cubeNames;

    /// <summary>
    /// Gives the renderer the probes of <paramref name="ecs"/>. Game thread.
    /// </summary>
    public void Publish(IEcs ecs)
    {
        List<WorldProbe> probes = _published.Back.Probes;
        probes.Clear();
        foreach (EcsChunk<Transform, Reflection> chunk in ecs.Query<Transform, Reflection>())
        {
            for (int i = 0; i < chunk.Entities.Length; i++)
            {
                probes.Add(new WorldProbe(chunk.Entities[i], chunk.First[i].Position, chunk.Second[i]));
            }
        }

        _published.Publish();
    }

    /// <summary>
    /// The capture step: keeps the cube of each probe, and asks for the face that this frame draws.
    /// </summary>
    /// <returns>The capture view of the face, or none while no probe in view draws its cube.</returns>
    public CaptureViews? Render(in RenderFrame frame, RenderGraph graph, in GpuWorld world)
    {
        _frame++;
        _probes = _published.TakeNewest();
        Keep(frame, graph);
        if (!graph.IsReady(frame, _copy))
            return null;

        Vector3 sun = world.Sun?.DirectionToLight ?? Vector3.Zero;

        // A cube draws one face a frame, so a sun that turns a texel costs a sixth of a cube in each of 6 frames, and
        // not a whole cube in one. The source of the method: Godot's reflection probe update, which runs one step of a
        // probe each frame, in RendererSceneCull::_render_reflection_probe_step and reflection_probe_render_list of
        // servers/rendering/renderer_scene_cull.cpp (godotengine/godot, commit 1c20993ef3873430525f437aba20de7a7996c312,
        // MIT). The order of the faces and the restart on a turn of the sun are Magic's own.
        if (_capturing is null)
        {
            foreach (ProbeCube cube in _cubes.Values)
            {
                // A whole cube that the filter has not yet taken is not drawn over.
                if (_frame - cube.SeenFrame <= SeenFrames && !cube.IsNew && IsOld(cube, sun))
                {
                    cube.CaptureCentre = cube.Position;
                    cube.CaptureSun = sun;
                    cube.NextFace = 0;
                    _capturing = cube;
                    break;
                }
            }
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
    /// The face step: the picture and the depth of the capture view of a probe into its face of the probe's cubes, or the
    /// debug view.
    /// </summary>
    /// <returns>The debug view's picture while it shows on a camera's view; else none, and the picture stays.</returns>
    public Picture? Render(in RenderFrame frame, RenderGraph graph, in ProbeFaceInputs input)
    {
        RenderView view = input.View;
        if (view.CaptureOf is null)
            return frame.DebugView == FacesView ? ShowFaces(frame, graph, view, input.Picture) : null;

        // The capture step asks for one capture view a frame, the one of the cube that it draws.
        if (_capturing is not { } cube || view.CaptureOf != cube.View)
            return null;

        RenderFrame cubeFrame = frame.ForView(cube.View);
        GpuTexture environment = cube.Filter.GetEnvironment(cubeFrame, graph).Resource;
        GpuTexture distance = GetDistanceCube(cubeFrame, graph, cube, cube.DrawnDistance).Resource;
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
                Depth = view.Depth.Id,
                View = view.Row.Id,
                Distance = distance.Id,
                Centre = cube.CaptureCentre,
            }
        );
        if (frame.LacksResource)
            return null;

        graph
            .Compute("Probe face", _copy, new GpuConstants(constants.Id), DeferredStage.Resolve)
            .Reads(constants, picture, view.Depth, view.Row)
            .Writes(environment, 0)
            .Writes(distance, 0)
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
    public ReflectionProbes? Render(in RenderFrame frame, RenderGraph graph, in RenderView view)
    {
        // A capture view takes the room light fill, so a probe does not reflect itself.
        if (view.CaptureOf is not null)
            return null;

        if (_probes is not { Probes.Count: > 0 } world)
        {
            _nearest.Remove(view.Index);

            return null;
        }

        FindInView(view, world.Probes);
        GpuReflectionProbes rows = default;
        int count = 0;
        foreach ((_, int index) in _inView)
        {
            if (count == GpuReflectionProbes.MaxCount)
                break;

            WorldProbe probe = world.Probes[index];
            ProbeCube cube = GetCube(view.Index, probe);
            cube.SeenFrame = _frame;
            if (!cube.HasCube || !cube.Filter.IsReady(frame, graph))
                continue;

            // The cube that the graph holds while a probe draws it again is part old and part new: the filter keeps
            // the light of the last whole cube, and the shading keeps its distance cube and centre, so the three
            // agree.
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
            {
                cube.ShadedDistance = cube.DrawnDistance;
                cube.ShadedCentre = cube.CaptureCentre;
            }

            GpuTexture distance = GetDistanceCube(frame, graph, cube, cube.ShadedDistance).Resource;
            cube.IsNew = false;
            cube.IsLit = true;
            if (count == 0)
                _nearest[view.Index] = cube;

            rows[count] = CreateRow(cube, probe, filtered, distance);
            _linked[2 * count] = filtered.Constants;
            _linked[(2 * count) + 1] = distance;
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

        graph.Link(buffer, _linked.AsSpan(0, 2 * count));

        return new ReflectionProbes(buffer);
    }

    /// <summary>
    /// Whether a probe draws its cube again: it has none, it moved, or its sun turned more than a texel of the cube
    /// (<see cref="EnvironmentFilter.TexelAngleCosine"/>), so that the light and the shadows in the cube moved by a
    /// texel.
    /// </summary>
    private static bool IsOld(ProbeCube cube, Vector3 sun)
    {
        // The places are copies of the same value, so a probe that did not move has its capture centre exactly.
        if (!cube.HasCube || cube.Position != cube.CaptureCentre)
            return true;

        // A sun that rises or sets turns the light more than any turn.
        if (sun == Vector3.Zero || cube.CaptureSun == Vector3.Zero)
            return sun != cube.CaptureSun;

        return Vector3.Dot(sun, cube.CaptureSun) < cube.Filter.TexelAngleCosine;
    }

    private static GpuReflectionProbe CreateRow(
        ProbeCube cube,
        in WorldProbe probe,
        in EnvironmentLight light,
        GpuTexture distance
    ) =>
        new()
        {
            Centre = cube.ShadedCentre,
            Radius = probe.Probe.Radius,
            Blend = probe.Probe.Blend,
            Environment = light.Constants.Id,
            Distance = distance.Id,
            FaceSize = CubeFaceSize,
        };

    /// <summary>
    /// The metres from <paramref name="point"/> to the sphere that <paramref name="probe"/> reaches: 0 inside it.
    /// </summary>
    private static float GetDistanceToSphere(Vector3 point, in WorldProbe probe) =>
        MathF.Max(Vector3.Distance(point, probe.Position) - probe.Probe.Radius, 0);

    /// <summary>
    /// One of the two distance cubes of <paramref name="cube"/>, which the graph keeps for the probe's camera view.
    /// </summary>
    private static Kept<GpuTexture> GetDistanceCube(
        in RenderFrame frame,
        RenderGraph graph,
        ProbeCube cube,
        int index
    ) =>
        graph.GetKept(
            frame,
            new TextureDescription(cube.Distances[index], CubeFaces.Count * CubeFaceSize, CubeFaceSize, DistanceFormat)
        );

    /// <summary>
    /// The debug view: the faces of the nearest probe's cube over the picture, or none while the view sees no probe.
    /// </summary>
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

    /// <summary>
    /// Fills <see cref="_inView"/> with the probes whose spheres meet the view's frustum, nearest the camera first.
    /// </summary>
    private void FindInView(in RenderView view, List<WorldProbe> probes)
    {
        GpuFrustum frustum = GpuFrustum.FromClipFromWorld(view.Matrices.ClipFromWorld);
        _inView.Clear();
        for (int i = 0; i < probes.Count; i++)
        {
            if (frustum.IntersectsSphere(probes[i].Position, probes[i].Probe.Radius))
                _inView.Add((GetDistanceToSphere(view.Matrices.Position, probes[i]), i));
        }

        _inView.Sort();
    }

    /// <summary>
    /// The cube of <paramref name="probe"/> for the camera's view <paramref name="view"/>, made when it is new, at the
    /// probe's place.
    /// </summary>
    private ProbeCube GetCube(int view, in WorldProbe probe)
    {
        if (!_cubes.TryGetValue((view, probe.Entity), out ProbeCube? cube))
        {
            int name = _cubeNames++;
            cube = new ProbeCube(
                view,
                new EnvironmentFilter(assets, $"Probe {name}", CubeFaceSize, hasDiffuse: false),
                [new($"Probe {name} distance 0"), new($"Probe {name} distance 1")]
            );
            _cubes.Add((view, probe.Entity), cube);
        }

        cube.Position = probe.Position;

        return cube;
    }

    /// <summary>
    /// Asks the graph for each cube and its light, so it keeps them while no view sees the probe, and draws a cube
    /// again when the graph lost it. A probe that the world no longer holds loses its cube.
    /// </summary>
    private void Keep(in RenderFrame frame, RenderGraph graph)
    {
        _alive.Clear();
        foreach (WorldProbe probe in _probes?.Probes ?? [])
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
            // Each ask keeps its cube for this frame, so all are asked first. A cube that the graph lost counts only
            // while it holds what the probe needs: the light cube while it has a cube or draws one, the drawn
            // distance cube while it draws or waits for the filter, and the shaded one while the probe is lit.
            bool isEnvironmentStale = cube.Filter.GetEnvironment(cubeFrame, graph).IsStale;
            bool isDrawnStale = GetDistanceCube(cubeFrame, graph, cube, cube.DrawnDistance).IsStale;
            bool isShadedStale = GetDistanceCube(cubeFrame, graph, cube, cube.ShadedDistance).IsStale;
            bool isLightLost = cube.Filter.IsLightStale(cubeFrame, graph);
            bool isDrawing = cube == _capturing && cube.NextFace > 0;
            bool isCubeLost =
                (isEnvironmentStale && (cube.HasCube || isDrawing))
                || (isDrawnStale && (isDrawing || cube.IsNew))
                || (isShadedStale && cube.IsLit);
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

    /// <summary>
    /// The twin of <c>CopyProbeFaceConstants</c> in <c>ProbeReflections/ProbeFace.slang</c>.
    /// </summary>
    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    private record struct CopyProbeFaceConstants
    {
        public uint Picture;

        public uint Cube;

        public uint Face;

        public float NitsPerUnit;

        public uint Depth;

        public uint View;

        public uint Distance;

        public Vector3 Centre;
    }

    /// <summary>
    /// A probe of the world as the game thread saw it.
    /// </summary>
    private readonly record struct WorldProbe(Entity Entity, Vector3 Position, Reflection Probe);

    /// <summary>
    /// The probes of the world that the game thread publishes each frame.
    /// </summary>
    private sealed class WorldProbes
    {
        public List<WorldProbe> Probes { get; } = [];
    }

    /// <summary>
    /// The cube of one probe for one camera's view: where it was drawn from, and its light.
    /// </summary>
    private sealed class ProbeCube(int view, EnvironmentFilter filter, ResourceHandle<GpuTexture>[] distances)
    {
        /// <summary>
        /// The camera's view whose shadows and light the capture views use, and whose graph keeps the cube.
        /// </summary>
        public int View { get; } = view;

        public EnvironmentFilter Filter { get; } = filter;

        /// <summary>
        /// The probe's two distance cubes in the graph: the one that the shading reads, and the one that the capture
        /// draws.
        /// </summary>
        public ResourceHandle<GpuTexture>[] Distances { get; } = distances;

        /// <summary>
        /// The index of the distance cube that the shading reads: that of the cube whose light the filter made last.
        /// </summary>
        public int ShadedDistance { get; set; }

        /// <summary>
        /// The index of the distance cube that the capture draws.
        /// </summary>
        public int DrawnDistance => 1 - ShadedDistance;

        /// <summary>
        /// The centre of the cube whose light and distance the shading reads.
        /// </summary>
        public Vector3 ShadedCentre { get; set; }

        /// <summary>
        /// Where the probe is.
        /// </summary>
        public Vector3 Position { get; set; }

        /// <summary>
        /// Where the probe was when its cube started to be drawn: the point that all its faces are drawn from.
        /// </summary>
        public Vector3 CaptureCentre { get; set; }

        /// <summary>
        /// The direction to the sun when the cube started to be drawn, or zero for no sun.
        /// </summary>
        public Vector3 CaptureSun { get; set; }

        /// <summary>
        /// The face that the next capture view draws.
        /// </summary>
        public int NextFace { get; set; }

        /// <summary>
        /// Whether all six faces of a cube were drawn.
        /// </summary>
        public bool HasCube { get; set; }

        /// <summary>
        /// Whether the cube is whole and not yet filtered.
        /// </summary>
        public bool IsNew { get; set; }

        /// <summary>
        /// Whether the filter made the light of a cube.
        /// </summary>
        public bool IsLit { get; set; }

        /// <summary>
        /// The frame in which a view last saw the probe.
        /// </summary>
        public uint SeenFrame { get; set; }
    }
}

/// <summary>
/// What the face step takes for each view: the view and its lit picture.
/// </summary>
public readonly record struct ProbeFaceInputs(RenderView View, Picture Picture);
