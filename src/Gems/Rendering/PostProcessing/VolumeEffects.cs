using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Magic.Debugging;
using Magic.DeferredRendering;
using Magic.Ecs.Components;
using Magic.Graphics.Api;
using Magic.Graphics.Gpu;
using Magic.Graphics.Graph;
using Magic.Graphics.Shaders;
using Magic.Graphics.Steps;
using Magic.Graphics.Views;
using Magic.Graphics.Worlds;
using Magic.Media;
using Magic.Utils;

namespace Magic.PostProcessing;

/// <summary>
/// The effects of the world's volumes for each view. For each view, it makes the <see cref="CameraView"/>: the pixel
/// effects and the camera effects at its camera, and the point effects that it sees. Then it writes the gem's own
/// point effect and Core's <see cref="Ambiance"/> components that have a <see cref="Volume"/> at each surface of the
/// view into the images that the shading reads.
/// </summary>
/// <remarks>
/// <para>
/// An effect is a material of a <see cref="Ecs.Components.PostProcessing"/>. One whose shader implements
/// <c>IPointEffect</c> is a point effect. Each other one holds at the camera: a pixel effect, whose shader implements
/// <c>IPixelEffect</c>, or a camera effect. The volumes apply in order of priority, the lowest first, and in the
/// order of the world where two have the same: each moves the params towards its own by its weight at the camera, as
/// the point effects do at each point. The effects run in the order that the volumes first name them.
/// </para>
/// <para>
/// A point effect holds at each point inside its volume. A view gets a row for each one whose volume it sees, with
/// where the volume is and the params of the material, for the shader that applies the effect to read at each point.
/// When it sees more volumes of one effect than apply, it gets the rows of the highest priority. Each
/// <see cref="Ambiance"/> with a volume gets a row in the same way, with its values as the params. The world's
/// ambiance, with no volume, is under them: the renderer applies it, and the surfaces step moves it towards theirs.
/// </para>
/// <para>
/// It has three render steps: the world, once a frame, which collects the effects of the volumes, the view, once
/// for each view, and the surfaces, once for each view after the renderer drew it. The surfaces step writes
/// <see cref="SurfaceImages.EnvironmentVisibility"/>, <see cref="SurfaceImages.AmbientLight"/> and
/// <see cref="SurfaceImages.AmbientFloor"/>. The steps run on the render thread.
/// </para>
/// </remarks>
public sealed class VolumeEffects
    : IRenderFrom<GpuWorld>,
        IRender<RenderView, CameraView>,
        IRenderFrom<VolumesViewInputs>
{
    /// <summary>
    /// The most volumes of one point effect that apply in a view. Each pixel that reads the effect tests each of
    /// them, so more cost each pixel. A view that sees more keeps those of the highest priority, which apply over the
    /// others, and the step logs a warning one time for the effect.
    /// </summary>
    private const int MaxPointVolumes = 64;

    /// <summary>
    /// The bytes of a point effect's params in a row, after its <see cref="GpuVolume"/>: the most that the point
    /// effect contract allows. The twin of the size of <c>PointEffectParams</c> in <c>Effect/IPointEffect.slang</c>.
    /// </summary>
    private const int PointParamsBytes = 64;

    /// <summary>
    /// The pixel effects and the camera effects of the world, the lowest priority first.
    /// </summary>
    private readonly List<Row> _cameraRows = [];

    /// <summary>
    /// The point effects of the world. The rows of one effect shader are together, the lowest priority first.
    /// </summary>
    private readonly List<Row> _pointRows = [];

    private readonly List<ViewCameraEffects> _cameraEffects = [];

    private readonly List<ViewPointEffects> _pointEffects = [];

    /// <summary>
    /// The point effect shaders that a view saw too many volumes of, each warned of one time.
    /// </summary>
    private readonly HashSet<ulong> _warned = [];

    /// <summary>
    /// The point effect shaders whose params are larger than <see cref="PointParamsBytes"/>, each warned of one time.
    /// </summary>
    private readonly HashSet<ulong> _tooLarge = [];

    /// <summary>
    /// The questions to the compiler for each effect shader: whether it implements <c>IPointEffect</c>, and whether
    /// it implements <c>IPixelEffect</c>.
    /// </summary>
    private readonly Dictionary<ShaderTypeArgument, (Task<Result<bool>> Point, Task<Result<bool>> Pixel)> _contracts =
    [];

    private readonly GpuMaterials _materials;

    private readonly IShaderCompiler _compiler;

    /// <summary>
    /// The module of the point effect that scales the sky's light.
    /// </summary>
    private readonly AssetHandle<Shader> _skyOcclusionEffect;

    private readonly ShaderEntry _surfaceVolumes;

    internal VolumeEffects(GpuMaterials materials, IShaderCompiler compiler, Assets assets)
    {
        _materials = materials;
        _compiler = compiler;
        _skyOcclusionEffect = assets.Find<Shader>("PostProcessing/SkyOcclusionEffect.slang");
        _surfaceVolumes = ShaderEntry.Create(assets, "PostProcessing/Surfaces", "WriteSurfaceVolumes");
    }

    /// <summary>
    /// The world step: takes the rows of the frame from Core's world on the GPU. An effect whose material still loads,
    /// or whose contracts the compiler has not told yet, has none yet.
    /// </summary>
    public void Render(in RenderFrame frame, RenderGraph graph, in GpuWorld world)
    {
        _cameraRows.Clear();
        _pointRows.Clear();
        int order = 0;
        foreach (
            (Ecs.Components.PostProcessing effects, Volume? shape, Transform? transform) in world.Frame.PostProcessings
        )
        {
            if (PostVolume.From(shape, transform) is not { } volume)
                continue;

            foreach (MaterialInstance effect in effects.Effects)
            {
                if (
                    effect.Handle == AssetHandle<Material>.None
                    || !_materials.TryGetParams(effect, out ShaderTypeArgument shader, out ReadOnlySpan<byte> packed)
                    || !TryGetContracts(shader, out bool isPoint, out bool isPixel)
                )
                    continue;

                Row row = new(shader.Module.Id, order++, volume, effect, isPixel, default);
                if (!isPoint)
                    _cameraRows.Add(row);
                else if (packed.Length <= PointParamsBytes)
                    _pointRows.Add(row);
                else if (_tooLarge.Add(row.Shader))
                    Log.Warn(
                        $"A point effect has params of {packed.Length} bytes, more than the {PointParamsBytes} that "
                            + "the contract allows; it does not apply."
                    );
            }
        }

        foreach ((Ambiance ambiance, Volume shape, Transform? transform) in world.Frame.Ambiances)
        {
            if (PostVolume.From(shape, transform) is { } volume)
                _pointRows.Add(
                    new Row(
                        ViewPointEffects.AmbianceRows,
                        order++,
                        volume,
                        default,
                        false,
                        GpuAmbiance.Create(ambiance)
                    )
                );
        }

        _cameraRows.Sort(static (a, b) => (a.Volume.Priority, a.Order).CompareTo((b.Volume.Priority, b.Order)));
        _pointRows.Sort(
            static (a, b) => (a.Shader, a.Volume.Priority, a.Order).CompareTo((b.Shader, b.Volume.Priority, b.Order))
        );
    }

    /// <summary>
    /// The view step: one of Core's views, with the pixel effects and the camera effects that hold at its camera, and
    /// the point effects that it sees.
    /// </summary>
    public CameraView? Render(in RenderFrame frame, RenderGraph graph, in RenderView view)
    {
        while (_cameraEffects.Count <= view.Index)
        {
            _cameraEffects.Add(new ViewCameraEffects());
            _pointEffects.Add(new ViewPointEffects());
        }

        // The pixel effects and the camera effects: the params of each, as the volumes at the camera blend them.
        ViewCameraEffects cameraEffects = _cameraEffects[view.Index];
        cameraEffects.Clear();
        List<CameraEffect> list = cameraEffects.EffectList;
        List<byte> bytes = cameraEffects.Bytes;
        foreach (Row row in _cameraRows)
        {
            float weight = row.Volume.GetWeight(view.Matrices.Position);
            if (
                weight <= 0
                || !_materials.TryGetParams(row.Effect, out ShaderTypeArgument shader, out ReadOnlySpan<byte> own)
            )
                continue;

            // Each shader is in the list once at most.
            int index = list.Count - 1;
            while (index >= 0 && list[index].Shader != shader)
            {
                index--;
            }

            if (index < 0)
            {
                // The first volume with the effect: its params, whole.
                index = list.Count;
                list.Add(new CameraEffect(shader, row.IsPixel, 0, (uint)bytes.Count));
                bytes.AddRange(own);

                // Whole numbers of 16 bytes, so that the struct of each effect starts where the shader can load it.
                CollectionsMarshal.SetCount(bytes, (bytes.Count + 15) & ~15);
            }

            // This layer covers its weight of what the layers under it left, and takes that part of the total, as
            // GetPointEffect of Effect/IPointEffect.slang does.
            CameraEffect effect = list[index];
            float total = effect.Weight + (weight * (1 - effect.Weight));
            float part = weight / total;
            Span<float> blended = MemoryMarshal.Cast<byte, float>(
                CollectionsMarshal.AsSpan(bytes).Slice((int)effect.ParamsOffset, own.Length / 4 * 4)
            );
            ReadOnlySpan<float> ownParams = MemoryMarshal.Cast<byte, float>(own[..(own.Length / 4 * 4)]);
            for (int i = 0; i < blended.Length; i++)
            {
                blended[i] = float.Lerp(blended[i], ownParams[i], part);
            }

            list[index] = effect with { Weight = total };
        }

        cameraEffects.Params = graph.GetRows(
            frame,
            PostProcessingResources.ViewCameraEffects,
            CollectionsMarshal.AsSpan(bytes)
        );
        if (frame.LacksResource)
            cameraEffects.Clear();

        // The point effects: a row for each one whose volume's sphere is in the view's frustum, so a view with none
        // in sight loops over none at each pixel.
        ViewPointEffects pointEffects = _pointEffects[view.Index];
        pointEffects.Clear();
        GpuFrustum frustum = GpuFrustum.FromClipFromWorld(view.Matrices.ClipFromWorld);
        int rowBytes = Unsafe.SizeOf<GpuVolume>() + PointParamsBytes;
        int firstOfShader = 0;
        for (int i = 0; i < _pointRows.Count; i++)
        {
            Row row = _pointRows[i];
            Vector4 sphere = row.Volume.Sphere;
            bool isSeen = frustum.IntersectsSphere(new Vector3(sphere.X, sphere.Y, sphere.Z), sphere.W);

            if (isSeen && row.Shader == ViewPointEffects.AmbianceRows)
            {
                GpuAmbiance ambiance = row.Ambiance;
                MemoryMarshal.Write(AddPointRow(pointEffects, row, rowBytes), in ambiance);
            }
            else if (isSeen && _materials.TryGetParams(row.Effect, out _, out ReadOnlySpan<byte> packed))
            {
                packed.CopyTo(AddPointRow(pointEffects, row, rowBytes));
            }

            if (i + 1 < _pointRows.Count && _pointRows[i + 1].Shader == row.Shader)
                continue;

            // The rows of this shader are complete. The last of them are those of the highest priority, which apply
            // over the others: the view keeps them, and drops the first ones past the most that apply.
            int dropped = Math.Max(pointEffects.Shaders.Count - firstOfShader - MaxPointVolumes, 0);
            pointEffects.Shaders.RemoveRange(firstOfShader, dropped);
            pointEffects.Bytes.RemoveRange(firstOfShader * rowBytes, dropped * rowBytes);
            if (dropped > 0 && _warned.Add(row.Shader))
                Log.Warn(
                    $"A view sees more than {MaxPointVolumes} volumes of one point effect; "
                        + $"only the {MaxPointVolumes} of the highest priority apply."
                );

            firstOfShader = pointEffects.Shaders.Count;
        }

        pointEffects.Rows = graph.GetRows(
            frame,
            PostProcessingResources.ViewPointEffects,
            CollectionsMarshal.AsSpan(pointEffects.Bytes)
        );
        if (frame.LacksResource)
            pointEffects.Clear();

        return new CameraView
        {
            View = view,
            CameraEffects = cameraEffects,
            PointEffects = pointEffects,
        };
    }

    /// <summary>
    /// The surfaces step: writes the images of each of the gem's point effects that the view sees.
    /// </summary>
    public void Render(in RenderFrame frame, RenderGraph graph, in VolumesViewInputs input)
    {
        RenderView view = input.GBuffer.View;
        ViewPointEffects effects = input.Camera.PointEffects;
        GpuPointEffects sky = effects.Find(_skyOcclusionEffect);
        GpuPointEffects ambiance = effects.FindRows(ViewPointEffects.AmbianceRows);
        if (sky.Count == 0 && ambiance.Count == 0)
            return;

        // The check comes before the step writes an image. An image that no step writes has its default in the
        // shading.
        if (!graph.IsReady(frame, _surfaceVolumes))
            return;

        ImageRef environmentVisibility =
            sky.Count > 0 ? graph.Write(SurfaceImages.EnvironmentVisibility, view.Size) : ImageRef.None;
        ImageRef ambientLight = ImageRef.None;
        ImageRef ambientFloor = ImageRef.None;
        if (ambiance.Count > 0)
        {
            ambientLight = graph.Write(SurfaceImages.AmbientLight, view.Size);
            ambientFloor = graph.Write(SurfaceImages.AmbientFloor, view.Size);
            if (ambientLight.IsNone || ambientFloor.IsNone)
                ambientLight = ambientFloor = ImageRef.None;
        }

        SurfaceVolumesConstants constants = new()
        {
            View = view.Row.Id,
            Depth = input.GBuffer.Depth.Id,
            Layers = input.GBuffer.Layers.Id,
            SkyEffects = sky,
            AmbianceEffects = ambiance,
            EnvironmentVisibility = environmentVisibility,
            AmbientLight = ambientLight,
            AmbientFloor = ambientFloor,
            WorldAmbiance = GpuAmbiance.Create(input.World.Frame.Ambiance),
            WorldIlluminance = input.World.Illuminance,
        };
        GpuBuffer buffer = graph.GetConstants(frame, PostProcessingResources.SurfaceVolumesConstants, constants);
        if (frame.LacksResource)
            return;

        graph
            .Compute("Volumes of the surfaces", _surfaceVolumes, new GpuConstants(buffer.Id), DeferredStage.Lighting)
            .Reads(buffer, view.Row, input.GBuffer.Depth, effects.Rows)
            .Reads(input.GBuffer.Layers)
            .Writes(environmentVisibility)
            .Writes(ambientLight)
            .Writes(ambientFloor)
            .DispatchOver(view.Size.Width, view.Size.Height);
    }

    /// <summary>
    /// Adds the row of <paramref name="row"/>'s volume to <paramref name="effects"/>, and returns its bytes after the
    /// <see cref="GpuVolume"/>, cleared, for the params.
    /// </summary>
    private static Span<byte> AddPointRow(ViewPointEffects effects, in Row row, int rowBytes)
    {
        GpuVolume volume = row.Volume.Volume;
        int start = effects.Bytes.Count;
        CollectionsMarshal.SetCount(effects.Bytes, start + rowBytes);
        Span<byte> pointRow = CollectionsMarshal.AsSpan(effects.Bytes)[start..];
        pointRow.Clear();
        MemoryMarshal.Write(pointRow, in volume);
        effects.Shaders.Add(row.Shader);
        return pointRow[Unsafe.SizeOf<GpuVolume>()..];
    }

    /// <summary>
    /// Gets whether <paramref name="shader"/> implements the point effect contract and the pixel effect contract.
    /// False until the compiler tells both. The first ask starts the questions.
    /// </summary>
    private bool TryGetContracts(ShaderTypeArgument shader, out bool isPoint, out bool isPixel)
    {
        if (!_contracts.TryGetValue(shader, out (Task<Result<bool>> Point, Task<Result<bool>> Pixel) asked))
        {
            asked = (
                _compiler.ReflectConformsAsync(shader, "IPointEffect", CancellationToken.None),
                _compiler.ReflectConformsAsync(shader, "IPixelEffect", CancellationToken.None)
            );
            _contracts[shader] = asked;
        }

        Task<Result<bool>> point = asked.Point;
        Task<Result<bool>> pixel = asked.Pixel;
        isPoint = false;
        isPixel = false;
        if (point.IsCompletedSuccessfully)
            isPoint = point.Result is { Ok: true, Value: true };

        if (pixel.IsCompletedSuccessfully)
            isPixel = pixel.Result is { Ok: true, Value: true };

        return point.IsCompleted && pixel.IsCompleted;
    }

    /// <summary>
    /// One effect material of one volume, or one <see cref="Ecs.Components.Ambiance"/>: its shader, or
    /// <see cref="ViewPointEffects.AmbianceRows"/> for an ambiance, its place in the world's order, its volume, the
    /// material, whether it is a pixel effect, and the values of an ambiance.
    /// </summary>
    private readonly record struct Row(
        ulong Shader,
        int Order,
        PostVolume Volume,
        MaterialInstance Effect,
        bool IsPixel,
        GpuAmbiance Ambiance
    );
}

/// <summary>
/// What the surfaces step takes: the G-buffer of one of Core's views, which the renderer drew, with the transparency's
/// layers, Core's world on the GPU this frame, for the world's light and ambiance, and the view's point effects.
/// </summary>
public readonly record struct VolumesViewInputs(GBuffer GBuffer, GpuWorld World, CameraView Camera);
