using System.Drawing;
using System.Numerics;
using System.Runtime.InteropServices;
using Magic.DeferredRendering;
using Magic.Graphics.Api;
using Magic.Graphics.Graph;
using Magic.Graphics.Output;
using Magic.Graphics.Shaders;
using Magic.Graphics.Steps;
using Magic.Graphics.Views;
using Magic.Graphics.Worlds;
using Magic.Media;
using Magic.Projects;
using Magic.Threading;
using Magic.Utils;

namespace Magic.SSCMReflections;

/// <summary>
/// The gem: a cube of the world's light around each camera, as Godot's <c>ReflectionProbe</c> with the update mode
/// Always that follows the camera (THIRD-PARTY-NOTICES.md). Each frame draws one face of each cube again as a capture
/// view of the world, in which the culling draws a far instance as its impostor, as it does for the camera.
/// </summary>
/// <remarks>
/// The capture step runs once a frame, before the views, and asks for the capture view of the face that the frame draws
/// of each cube, at its camera as the frame before saw it. The other steps run for each view. The light step filters
/// the camera's cube by roughness, from the frame after the cube's last face is new, a part in each of six frames, and
/// gives the filtered light to the shading of the smooth surfaces. The face step copies the HDR picture of a capture
/// view into its face of the cube, in nits; for a camera, it keeps where the camera is, draws the
/// <c>SSCMReflections.Faces</c> debug view, and counts the pixels that read the cube when no count is on its way. It
/// reads the count back a few frames later with no stall: while no pixel reads a cube, the gem asks for no capture view
/// of it and gives no light, so the frame pays nothing for the cube. The cube starts over when pixels need it again, and
/// when the render graph tells that it does not hold the faces, so an old cube never shows. Render thread.
/// </remarks>
public sealed class Renderer
    : Disposable,
        IGem,
        IRender<GpuWorld, CaptureViews>,
        IRender<RenderView, ReflectionLight>,
        IRender<CubeFaceInputs, Picture>
{
    /// <summary>
    /// Texels along an edge of a face of a cube. Most of a face's cost is the fixed work of a view, so a frame draws
    /// one small face of each cube.
    /// </summary>
    internal const int CubeFaceSize = 128;

    /// <summary>
    /// How many times larger than a face of the cube a capture view draws along each edge. The copy averages each
    /// block of texels into one, which smooths the steps of the edges: a capture view has no temporal anti-aliasing.
    /// </summary>
    private const int Supersampling = 2;

    /// <summary>
    /// The faces of a cube. A frame draws one, so the cube is new each 6 frames.
    /// </summary>
    private const int FaceCount = 6;

    /// <summary>
    /// The perceptual roughness at which the cube's light starts to fade into the sky's, and the roughness from which a
    /// surface takes the sky's light alone. The screen-space reflections end at 0.3, so up to 0.3 the cube fills what
    /// their rays miss, and from 0.3 on it is the reflection, with no grain.
    /// </summary>
    private const float FadePerceptualRoughness = 0.55f;

    private const float MaxPerceptualRoughness = 0.6f;

    /// <summary>
    /// The counts in a row that must find no pixel before the cube stops: about a quarter of a second at 100 frames a
    /// second, as a count comes back every few frames.
    /// </summary>
    private const int EmptyCountsToStop = 8;

    /// <summary>
    /// The field of view of a face, in degrees: a quarter turn, so the six faces meet.
    /// </summary>
    private const float FaceFieldOfView = 90;

    /// <summary>
    /// The gem's debug view: the six faces of the cube over the picture.
    /// </summary>
    private static readonly DebugView _facesView = new(
        "SSCMReflections",
        "Faces",
        "The six faces of the cube of light around each camera, +X, -X and +Y on top, -Y, +Z and -Z below."
    );

    /// <summary>
    /// How each face is turned: it looks along its axis, with the texels in the directions of <c>sample_cube_dir</c> in
    /// <c>DeferredRendering/CubeFaces.slang</c>. Each row is the world direction of the view's x, y and z.
    /// </summary>
    private static readonly Quaternion[] _faceRotations =
    [
        CreateFaceRotation(new Vector3(0, 0, -1), Vector3.UnitY, Vector3.UnitX),
        CreateFaceRotation(Vector3.UnitZ, Vector3.UnitY, -Vector3.UnitX),
        CreateFaceRotation(Vector3.UnitX, -Vector3.UnitZ, Vector3.UnitY),
        CreateFaceRotation(Vector3.UnitX, Vector3.UnitZ, -Vector3.UnitY),
        Quaternion.Identity,
        CreateFaceRotation(-Vector3.UnitX, Vector3.UnitY, -Vector3.UnitZ),
    ];

    private readonly ShaderEntry _copy;

    private readonly ShaderEntry _show;

    private readonly ShaderEntry _count;

    /// <summary>
    /// The filter of the cubes by roughness, with no diffuse map: the surfaces take their diffuse light from the sky.
    /// </summary>
    private readonly EnvironmentFilter _filter;

    /// <summary>
    /// The cube of each camera, by the index of its view.
    /// </summary>
    private readonly List<CameraCube> _cubes = [];

    /// <summary>
    /// The capture views that a frame asks for, at the start of an array that grows with the cubes.
    /// </summary>
    private CaptureView[] _captures = [];

    /// <summary>
    /// The part of a cube's filter that each frame records, from the frame after its last face is new: a face of
    /// level 0, the dearest, in each frame, and a level or a few small ones with it, so no frame pays for the whole
    /// filter.
    /// </summary>
    /// <remarks>
    /// It has a part for each face, so it ends before the next cube is whole.
    /// </remarks>
    private readonly FilterPart[][] _schedule;

    /// <summary>
    /// Makes the gem, and registers its debug view, <c>SSCMReflections.Faces</c>.
    /// </summary>
    public Renderer(Assets assets, DebugViews debugViews)
    {
        Track(debugViews.Register(_facesView));
        _copy = ShaderEntry.Create(assets, "SSCMReflections/Cube", "CopyCubeFace");
        _show = ShaderEntry.Create(assets, "SSCMReflections/Cube", "ShowCubeFaces");
        _count = ShaderEntry.Create(assets, "SSCMReflections/Cube", "CountReflectingPixels");
        _filter = new EnvironmentFilter(assets, "SSCM reflections", CubeFaceSize, false);
        _schedule = CreateSchedule(_filter.Levels);
    }

    /// <summary>
    /// The capture step: the face that this frame draws of each cube, at its camera.
    /// </summary>
    /// <returns>
    /// The capture views, or none while no pixel reads a cube, before a camera drew, or while the shader builds.
    /// </returns>
    public CaptureViews? Render(in RenderFrame frame, RenderGraph graph, in GpuWorld world)
    {
        if (!graph.IsReady(frame, _copy))
            return null;

        if (_captures.Length < _cubes.Count)
            _captures = new CaptureView[_cubes.Count];

        int count = 0;
        for (int view = 0; view < _cubes.Count; view++)
        {
            CameraCube cube = _cubes[view];
            // A camera that the last frame did not draw is gone.
            bool isDrawn = cube.IsDrawn;
            cube.IsDrawn = false;
            cube.CapturedFace = -1;
            if (!isDrawn || !IsNeeded(cube))
                continue;

            cube.CapturedFace = cube.NextFace;
            cube.NextFace = (cube.NextFace + 1) % FaceCount;
            _captures[count] = new CaptureView(
                cube.Position,
                _faceRotations[cube.CapturedFace],
                FaceFieldOfView,
                new Size(CubeFaceSize * Supersampling, CubeFaceSize * Supersampling),
                view
            );
            count++;
        }

        return count > 0 ? new CaptureViews(_captures.AsMemory(0, count)) : null;
    }

    /// <summary>
    /// The face step: a capture view's picture into its face of its camera's cube, or the camera's place, the count and
    /// the debug view.
    /// </summary>
    /// <returns>
    /// The debug view's picture while it shows on a camera's view; else none, and the picture stays.
    /// </returns>
    public Picture? Render(in RenderFrame frame, RenderGraph graph, in CubeFaceInputs input)
    {
        RenderView view = input.View;
        int camera = view.CaptureOf ?? view.Index;
        CameraCube cube = GetCube(camera);
        GpuTexture environment = _filter.GetEnvironment(frame.ForView(camera), graph).Resource;
        if (frame.LacksResource)
            return null;

        if (view.CaptureOf is not null)
        {
            CopyFace(graph, view, input.Picture, cube, environment);

            return null;
        }

        cube.Position = view.Matrices.Position;
        cube.IsDrawn = true;
        Count(frame, graph, input.GBuffer, cube);
        if (frame.DebugView != _facesView || !graph.IsReady(frame, _show))
            return null;

        return ShowFaces(frame, graph, view, input.Picture, environment);
    }

    /// <summary>
    /// The parts of the filter of a cube with <paramref name="levels"/> levels, one for each face. Each frame filters a
    /// face of level 0. The first also downsamples, and filters the levels from 5 on, which are small; the next four
    /// each filter one of the levels 1 to 4.
    /// </summary>
    private static FilterPart[][] CreateSchedule(int levels)
    {
        FilterPart[][] schedule = new FilterPart[FaceCount][];
        for (int frame = 0; frame < FaceCount; frame++)
        {
            List<FilterPart> parts = [new FilterPart(0, frame, 1)];
            if (frame == 0)
            {
                for (int level = 5; level < levels; level++)
                {
                    parts.Add(new FilterPart(level, 0, FaceCount));
                }
            }
            else if (frame < 5 && frame < levels)
            {
                parts.Add(new FilterPart(frame, 0, FaceCount));
            }

            schedule[frame] = [.. parts];
        }

        return schedule;
    }

    /// <summary>
    /// The rotation of a view whose x, y and z look along <paramref name="x"/>, <paramref name="y"/> and
    /// <paramref name="z"/> in the world.
    /// </summary>
    private static Quaternion CreateFaceRotation(Vector3 x, Vector3 y, Vector3 z) =>
        Quaternion.CreateFromRotationMatrix(
            new Matrix4x4(x.X, x.Y, x.Z, 0, y.X, y.Y, y.Z, 0, z.X, z.Y, z.Z, 0, 0, 0, 0, 1)
        );

    /// <summary>
    /// Starts a cube over from its first face: it gives no light until it is whole. A first face that this frame
    /// already draws stays.
    /// </summary>
    private static void Restart(CameraCube cube)
    {
        bool hasFirstFace = cube.CapturedFace == 0;
        cube.NextFace = hasFirstFace ? 1 : 0;
        cube.CapturedFace = hasFirstFace ? 0 : -1;
        cube.IsNew = false;
        cube.IsFiltered = false;
        cube.FilterStep = -1;
    }

    /// <summary>
    /// Whether pixels read the cube, as the last count that came back found. When they need it again after a time with
    /// none, the cube starts over.
    /// </summary>
    private static bool IsNeeded(CameraCube cube)
    {
        bool isNeeded = Volatile.Read(ref cube.IsNeeded);
        if (isNeeded && !cube.WasNeeded)
            Restart(cube);

        cube.WasNeeded = isNeeded;

        return isNeeded;
    }

    /// <summary>
    /// Reads the count of <paramref name="pixels"/> after its frame finishes on the GPU.
    /// </summary>
    private static async Task ReadCountAsync(RenderGraph graph, CameraCube cube, GpuBuffer pixels)
    {
        try
        {
            Result<ReadOnlyMemory<byte>> read = await graph
                .ReadBackAsync(pixels, 0, 4, CancellationToken.None)
                .ConfigureAwait(false);
            if (read.Ok)
            {
                // Some pixels turn the cube on at once; it turns off only after counts of none in a row, so a view at
                // the edge does not start the cube over and over.
                bool hasPixels = MemoryMarshal.Read<uint>(read.Value.Span) > 0;
                cube.EmptyCounts = hasPixels ? 0 : cube.EmptyCounts + 1;
                Volatile.Write(
                    ref cube.IsNeeded,
                    hasPixels || (Volatile.Read(ref cube.IsNeeded) && cube.EmptyCounts < EmptyCountsToStop)
                );
            }
        }
        finally
        {
            Volatile.Write(ref cube.IsReading, false);
        }
    }

    /// <summary>
    /// The light step: the filter of the camera's cube when its last face is new, and the filtered light.
    /// </summary>
    /// <returns>
    /// The cube's light, or none for a capture view, while no pixel reads the cube, before the first filter, or while
    /// the filter's shaders build.
    /// </returns>
    ReflectionLight? IRender<RenderView, ReflectionLight>.Render(
        in RenderFrame frame,
        RenderGraph graph,
        in RenderView view
    )
    {
        // A capture view takes the sky's specular light, so the cube does not reflect itself.
        if (view.CaptureOf is not null)
            return null;

        CameraCube cube = GetCube(view.Index);
        if (!IsNeeded(cube))
            return null;

        // The graph holds no face after a flush, for a new camera and before the first copy, so the cube starts over,
        // also while the shaders of the filter build. It also starts over when the filtered light is gone.
        Kept<GpuTexture> environment = _filter.GetEnvironment(frame, graph);
        if (environment.IsStale || (cube.IsFiltered && _filter.IsLightStale(frame, graph)))
            Restart(cube);

        if (!_filter.IsReady(frame, graph) || frame.LacksResource)
            return null;

        // A filter that runs ends first; a new cube starts the next.
        int step =
            cube.FilterStep >= 0 ? cube.FilterStep
            : cube.IsNew ? 0
            : -1;
        EnvironmentLight? light = _filter.Render(
            frame,
            graph,
            environment.Resource,
            step == 0,
            step >= 0 ? _schedule[step] : [],
            DeferredStage.Lighting
        );
        if (light is not { } filtered)
            return null;

        if (step == 0)
            cube.IsNew = false;

        if (step == _schedule.Length - 1)
            cube.IsFiltered = true;

        cube.FilterStep = step >= 0 && step + 1 < _schedule.Length ? step + 1 : -1;

        return cube.IsFiltered ? new ReflectionLight(filtered, FadePerceptualRoughness, MaxPerceptualRoughness) : null;
    }

    /// <summary>
    /// The cube of the camera whose view has the index <paramref name="view"/>.
    /// </summary>
    private CameraCube GetCube(int view)
    {
        while (_cubes.Count <= view)
        {
            _cubes.Add(new CameraCube());
        }

        return _cubes[view];
    }

    /// <summary>
    /// Records the count of the pixels of a camera's view that read its cube, and its readback when none is on its way.
    /// </summary>
    private void Count(in RenderFrame frame, RenderGraph graph, in GBuffer gbuffer, CameraCube cube)
    {
        // The buffer holds the count until the host reads it, so a frame counts only when no readback is on its way.
        if (Volatile.Read(ref cube.IsReading) || !graph.IsReady(frame, _count))
            return;

        GpuBuffer pixels = graph.GetBuffer(
            frame,
            new BufferDescription("SSCM reflections pixels", 4, BufferUsages.Storage | BufferUsages.Readback)
        );
        GpuBuffer constants = graph.GetConstants(
            frame,
            "SSCM reflections count constants",
            new NeedConstants
            {
                Depth = gbuffer.Depth.Id,
                Albedo = gbuffer.Albedo.Id,
                Layers = gbuffer.Layers.Id,
                Pixels = pixels.Id,
                MaxPerceptualRoughness = MaxPerceptualRoughness,
            }
        );
        ImageRef visibility = graph.Read(SurfaceImages.EnvironmentVisibility);
        if (frame.LacksResource)
            return;

        graph.Clear(pixels);
        graph
            .Compute(
                "Count SSCM reflections pixels",
                _count,
                new GpuConstants(constants.Id, visibility.Table.Id, visibility.Slot, visibility.Write),
                DeferredStage.Resolve
            )
            .Reads(constants, gbuffer.Depth, gbuffer.Albedo)
            .Reads(gbuffer.Layers)
            .Reads(visibility)
            .Writes(pixels)
            .DispatchOver(gbuffer.View.Size.Width, gbuffer.View.Size.Height);
        Volatile.Write(ref cube.IsReading, true);
        graph.ReadBack(pixels, DeferredStage.Resolve);
        ReadCountAsync(graph, cube, pixels).FireAndForget();
    }

    private void CopyFace(
        RenderGraph graph,
        in RenderView view,
        in Picture picture,
        CameraCube cube,
        GpuTexture environment
    )
    {
        if (cube.CapturedFace < 0)
            return;

        int face = cube.CapturedFace;
        cube.CapturedFace = -1;
        if (face == FaceCount - 1)
            cube.IsNew = true;

        graph
            .Compute(
                "SSCM reflections face",
                _copy,
                new GpuConstants(
                    picture.Hdr.Id,
                    environment.Id,
                    (uint)face,
                    BitConverter.SingleToUInt32Bits(1 / view.Exposure)
                ),
                DeferredStage.Resolve
            )
            .Reads(picture.Hdr)
            .Writes(environment, 0)
            .DispatchOver(CubeFaceSize, CubeFaceSize);
    }

    private Picture? ShowFaces(
        in RenderFrame frame,
        RenderGraph graph,
        in RenderView view,
        in Picture picture,
        GpuTexture environment
    )
    {
        GpuTexture shown = graph.GetTexture(
            frame,
            new TextureDescription(
                "SSCM reflections faces",
                picture.Size.Width,
                picture.Size.Height,
                GpuFormat.R16G16B16A16Sfloat
            )
        );
        if (frame.LacksResource)
            return null;

        graph
            .Compute(
                "SSCM reflections faces",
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
    /// The cube of one camera: where it stands, how far its faces and its filter are, and whether pixels read it.
    /// </summary>
    private sealed class CameraCube
    {
        /// <summary>
        /// Where the camera was in the last frame that drew it.
        /// </summary>
        public Vector3 Position;

        /// <summary>
        /// Whether a frame drew the camera since the last capture step.
        /// </summary>
        public bool IsDrawn;

        /// <summary>
        /// The face that the next frame draws.
        /// </summary>
        public int NextFace;

        /// <summary>
        /// The face of the capture view that the last capture step asked for, or -1 for none and after the face step
        /// copied it.
        /// </summary>
        public int CapturedFace = -1;

        /// <summary>
        /// Whether the last face is new since the last filter.
        /// </summary>
        public bool IsNew;

        /// <summary>
        /// Whether the filtered light holds the whole cube: false before the first filter ends.
        /// </summary>
        public bool IsFiltered;

        /// <summary>
        /// The part of <see cref="_schedule"/> that the next frame records, or -1 while the filter waits for a new
        /// cube.
        /// </summary>
        public int FilterStep = -1;

        /// <summary>
        /// Whether the last count that came back found pixels that read the cube. The task of the readback writes it.
        /// </summary>
        public bool IsNeeded;

        /// <summary>
        /// Whether the steps of the frames before saw <see cref="IsNeeded"/> true.
        /// </summary>
        public bool WasNeeded;

        /// <summary>
        /// The counts in a row that found no pixel. Only the task of the readback uses it, one at a time.
        /// </summary>
        public int EmptyCounts;

        /// <summary>
        /// Whether a readback of the count is on its way. The task of the readback clears it.
        /// </summary>
        public bool IsReading;
    }
}

/// <summary>
/// What the face step takes for each view: the view, its lit picture, and its G-buffer, which the count reads.
/// </summary>
public readonly record struct CubeFaceInputs(RenderView View, Picture Picture, GBuffer GBuffer);
