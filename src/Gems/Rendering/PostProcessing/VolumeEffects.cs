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
using Magic.Resources.Components;
using Magic.Utils;

namespace Magic.PostProcessing;

/// <summary>
/// The effects of the world's volumes for each view.
/// </summary>
/// <remarks>
/// <para>
/// For each view, it makes the <see cref="CameraView"/>: the pixel effects and the camera effects at its camera, and
/// the point effects that it sees. Then it writes the gem's own point effect and Core's <see cref="Ambiance"/>
/// components that have a <see cref="Volume"/> at each surface of the view into the images that the shading reads.
/// </para>
/// <para>
/// An effect is a material of a <see cref="Resources.Components.PostProcessing"/>. One whose shader implements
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
internal sealed class VolumeEffects
{
    // The most volumes of one point effect that apply in a view. Each pixel that reads the effect tests each of
    // them, so more cost each pixel. A view that sees more keeps those of the highest priority, which apply over the
    // others, and the step logs a warning one time for the effect.
    private const int MaxPointVolumes = 64;

    // The bytes of a point effect's params in a row, after its GpuVolume: the most that the point
    // effect contract allows. The twin of the size of PointEffectParams in PostProcessing/Effect/IPointEffect.slang.
    private const int PointParamsBytes = 64;

    // The lists of the WorldEffects of the frame.
    private readonly List<Row> _cameraRows = [];

    private readonly List<Row> _pointRows = [];

    // The camera effects of the view in work, and their params.
    private readonly List<CameraEffect> _cameraEffects = [];

    private readonly List<byte> _cameraParams = [];

    // The point effect rows of the view in work, and the effect shader of each.
    private readonly List<byte> _viewPointRows = [];

    private readonly List<ulong> _viewPointShaders = [];

    // The point effect shaders that a view saw too many volumes of, each warned of one time.
    private readonly HashSet<ulong> _warned = [];

    // The point effect shaders whose params are larger than PointParamsBytes, each logged one time.
    private readonly HashSet<ulong> _tooLarge = [];

    // The questions to the compiler for each effect shader: whether it implements IPointEffect, and whether
    // it implements IPixelEffect. The failure is what the frame is told when the compiler gives no answer.
    private readonly Dictionary<
        ShaderTypeArgument,
        (Task<Result<bool>> Point, Task<Result<bool>> Pixel, string Failure)
    > _contracts = [];

    private readonly GpuMaterials _materials;

    private readonly IShaderCompiler _compiler;

    private readonly Log _log;

    // The module of the point effect that scales the sky's light.
    private readonly AssetHandle<Shader> _skyOcclusionEffect;

    private readonly ShaderEntry _surfaceVolumes;

    internal VolumeEffects(GpuMaterials materials, IShaderCompiler compiler, Assets assets, Log log)
    {
        _materials = materials;
        _compiler = compiler;
        _log = log;
        _skyOcclusionEffect = assets.Find<Shader>("PostProcessing/SkyOcclusionEffect.slang");
        _surfaceVolumes = ShaderEntry.Create(assets, "PostProcessing/SurfaceVolumes", "WriteSurfaceVolumes");
    }

    /// <summary>
    /// The world step: takes the rows of the frame from Core's world on the GPU.
    /// </summary>
    /// <remarks>
    /// An effect whose material still loads, or whose contracts the compiler has not told yet, has none yet.
    /// </remarks>
    /// <returns>The effects, whose lists the next frame writes again.</returns>
    public WorldEffects? RenderWorld(in RenderFrame frame, RenderGraph _, in GpuWorld world)
    {
        _cameraRows.Clear();
        _pointRows.Clear();
        int order = 0;
        foreach (
            (Resources.Components.PostProcessing effects, Volume? shape, Transform? transform) in world
                .Frame
                .PostProcessings
        )
        {
            if (PostVolume.Create(shape, transform) is not { } volume)
                continue;

            foreach (MaterialInstance effect in effects.Effects)
            {
                AddEffect(frame, effect, volume, ref order);
            }
        }

        foreach ((Ambiance ambiance, Volume shape, Transform? transform) in world.Frame.Ambiances)
        {
            if (PostVolume.Create(shape, transform) is { } volume)
            {
                _pointRows.Add(
                    new Row(
                        ViewPointEffects.AmbianceRows,
                        nameof(Ambiance),
                        order++,
                        volume,
                        default,
                        false,
                        GpuAmbiance.Create(ambiance)
                    )
                );
            }
        }

        _cameraRows.Sort(
            static (left, right) => (left.Volume.Priority, left.Order).CompareTo((right.Volume.Priority, right.Order))
        );
        _pointRows.Sort(
            static (left, right) =>
                (left.Shader, left.Volume.Priority, left.Order).CompareTo(
                    (right.Shader, right.Volume.Priority, right.Order)
                )
        );

        return new WorldEffects(_cameraRows, _pointRows);
    }

    /// <summary>
    /// The view step: gives one of Core's views the effects that hold at its camera and those that it sees.
    /// </summary>
    /// <returns>The view with its effects, whose lists the next view writes again.</returns>
    public CameraView? RenderCameraView(in RenderFrame frame, RenderGraph graph, in CameraViewInputs input)
    {
        RenderView view = input.View;
        // Without the world step, which pauses after it throws, the view keeps the volumes that the step had collected.
        // The view goes on, as the tonemap needs it.
        WorldEffects effects = input.Effects ?? new WorldEffects(_cameraRows, _pointRows);

        // The pixel effects and the camera effects: the params of each, as the volumes at the camera blend them.
        List<CameraEffect> list = _cameraEffects;
        List<byte> bytes = _cameraParams;
        list.Clear();
        bytes.Clear();
        foreach (Row row in effects.CameraRows)
        {
            float weight = row.Volume.GetWeight(view.Matrices.Position);
            if (
                weight <= 0
                || !_materials.TryGetParams(row.Effect, out ShaderTypeArgument shader, out ReadOnlySpan<byte> own)
            )
            {
                continue;
            }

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

        GpuBuffer cameraParams = graph.GetRows(
            frame,
            PostProcessingResources.ViewCameraEffects,
            CollectionsMarshal.AsSpan(bytes)
        );
        ViewCameraEffects cameraEffects = frame.LacksResource
            ? default
            : new ViewCameraEffects(cameraParams, list, bytes);

        // The point effects: a row for each one whose volume's sphere is in the view's frustum, so a view with none
        // in sight loops over none at each pixel.
        List<Row> pointRows = effects.PointRows;
        _viewPointRows.Clear();
        _viewPointShaders.Clear();
        GpuFrustum frustum = GpuFrustum.FromClipFromWorld(view.Matrices.ClipFromWorld);
        int rowBytes = Unsafe.SizeOf<GpuVolume>() + PointParamsBytes;
        int firstOfShader = 0;
        for (int i = 0; i < pointRows.Count; i++)
        {
            Row row = pointRows[i];
            Vector4 sphere = row.Volume.Sphere;
            bool isSeen = frustum.IntersectsSphere(new Vector3(sphere.X, sphere.Y, sphere.Z), sphere.W);

            if (isSeen && row.Shader == ViewPointEffects.AmbianceRows)
            {
                GpuAmbiance ambiance = row.Ambiance;
                MemoryMarshal.Write(AddPointRow(row, rowBytes), in ambiance);
            }
            else if (isSeen && _materials.TryGetParams(row.Effect, out _, out ReadOnlySpan<byte> packed))
            {
                packed.CopyTo(AddPointRow(row, rowBytes));
            }

            if (i + 1 < pointRows.Count && pointRows[i + 1].Shader == row.Shader)
                continue;

            // The rows of this shader are complete. The last of them are those of the highest priority, which apply
            // over the others: the view keeps them, and drops the first ones past the most that apply.
            int dropped = Math.Max(_viewPointShaders.Count - firstOfShader - MaxPointVolumes, 0);
            _viewPointShaders.RemoveRange(firstOfShader, dropped);
            _viewPointRows.RemoveRange(firstOfShader * rowBytes, dropped * rowBytes);
            if (dropped > 0 && _warned.Add(row.Shader))
            {
                _log.Warn(
                    $"A view sees more than {MaxPointVolumes} volumes of the point effect {row.Name}; "
                        + $"only the {MaxPointVolumes} of the highest priority apply."
                );
            }

            firstOfShader = _viewPointShaders.Count;
        }

        GpuBuffer viewPointRows = graph.GetRows(
            frame,
            PostProcessingResources.ViewPointEffects,
            CollectionsMarshal.AsSpan(_viewPointRows)
        );

        return new CameraView
        {
            View = view,
            CameraEffects = cameraEffects,
            PointEffects = frame.LacksResource ? default : new ViewPointEffects(viewPointRows, _viewPointShaders),
        };
    }

    /// <summary>
    /// The surfaces step: writes the images of each of the gem's point effects that the view sees.
    /// </summary>
    public void RenderVolumes(in RenderFrame frame, RenderGraph graph, in VolumeSurfaceInputs input)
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
            sky.Count > 0 ? graph.Write(frame, SurfaceImages.EnvironmentVisibility, view.Size) : ImageRef.None;
        ImageRef ambientLight = ImageRef.None;
        ImageRef ambientFloor = ImageRef.None;
        if (ambiance.Count > 0)
        {
            ambientLight = graph.Write(frame, SurfaceImages.AmbientLight, view.Size);
            ambientFloor = graph.Write(frame, SurfaceImages.AmbientFloor, view.Size);
            if (ambientLight.IsNone || ambientFloor.IsNone)
                ambientLight = ambientFloor = ImageRef.None;
        }

        WriteSurfaceVolumesConstants constants = new()
        {
            View = view.Row,
            Depth = input.GBuffer.Depth,
            Layers = input.GBuffer.Layers,
            SkyEffects = sky,
            AmbianceEffects = ambiance,
            EnvironmentVisibility = environmentVisibility,
            AmbientLight = ambientLight,
            AmbientFloor = ambientFloor,
            WorldAmbiance = GpuAmbiance.Create(input.World.Frame.Ambiance),
            WorldIlluminance = input.World.Illuminance,
        };
        GpuBuffer buffer = graph.GetConstants(frame, PostProcessingResources.WriteSurfaceVolumesConstants, constants);
        if (frame.LacksResource)
            return;

        graph
            .Compute("Write surface volumes", _surfaceVolumes, new GpuConstants(buffer.Id), DeferredStage.Lighting)
            .Reads(buffer, view.Row, input.GBuffer.Depth, effects.Rows)
            .Reads(input.GBuffer.Layers)
            .Writes(environmentVisibility)
            .Writes(ambientLight)
            .Writes(ambientFloor)
            .DispatchOver(view.Size.Width, view.Size.Height);
    }

    // The answer of a question that ended, also when it threw or was canceled.
    private static Result<bool> GetAnswer(Task<Result<bool>> question)
    {
        if (question.IsCompletedSuccessfully)
            return question.Result;

        return Result.Failure(question.Exception?.InnerException?.Message ?? "the question was canceled.");
    }

    // Adds the row of one effect material of volume, and counts it in order. It adds none while the material loads or
    // the compiler has not told the contracts of its shader.
    private void AddEffect(in RenderFrame frame, MaterialInstance effect, in PostVolume volume, ref int order)
    {
        if (
            effect.Handle == AssetHandle<Material>.None
            || !_materials.TryGetParams(effect, out ShaderTypeArgument shader, out ReadOnlySpan<byte> packed)
            || !TryGetContracts(frame, shader, out bool isPoint, out bool isPixel)
        )
        {
            return;
        }

        Row row = new(shader.Module.Id, shader.Type, order++, volume, effect, isPixel, default);
        if (!isPoint)
            _cameraRows.Add(row);
        else if (packed.Length <= PointParamsBytes)
            _pointRows.Add(row);
        else if (_tooLarge.Add(row.Shader))
        {
            _log.Error(
                $"The point effect {row.Name} has params of {packed.Length} bytes, more than the {PointParamsBytes} "
                    + "that the contract allows; it does not apply."
            );
        }
    }

    // Gets whether shader implements the point effect contract and the pixel effect contract.
    // False until the compiler tells both. The first ask starts the questions. A question that failed reads as no, and
    // the frame is told: the params of a camera effect still apply, but a point effect or a pixel effect does not.
    private bool TryGetContracts(in RenderFrame frame, ShaderTypeArgument shader, out bool isPoint, out bool isPixel)
    {
        if (
            !_contracts.TryGetValue(
                shader,
                out (Task<Result<bool>> Point, Task<Result<bool>> Pixel, string Failure) asked
            )
        )
        {
            asked = (
                _compiler.ReflectConformsAsync(shader, "IPointEffect", CancellationToken.None),
                _compiler.ReflectConformsAsync(shader, "IPixelEffect", CancellationToken.None),
                $"The contracts of the effect {shader.Type} are not known"
            );
            _contracts[shader] = asked;
        }

        isPoint = false;
        isPixel = false;
        if (!asked.Point.IsCompleted || !asked.Pixel.IsCompleted)
            return false;

        // Only the end of the run cancels a question, and that is no failure of the shader.
        if (asked.Point.IsCanceled || asked.Pixel.IsCanceled)
            return false;

        Result<bool> point = GetAnswer(asked.Point);
        Result<bool> pixel = GetAnswer(asked.Pixel);
        if (!point.Ok || !pixel.Ok)
            frame.Fail(RenderFailureKind.Shader, asked.Failure, point.Ok ? pixel.Error : point.Error);

        isPoint = point is { Ok: true, Value: true };
        isPixel = pixel is { Ok: true, Value: true };

        return true;
    }

    // Adds the row of row's volume to the rows of the view, and returns its bytes after the
    // GpuVolume, cleared, for the params.
    private Span<byte> AddPointRow(in Row row, int rowBytes)
    {
        GpuVolume volume = row.Volume.Volume;
        int start = _viewPointRows.Count;
        CollectionsMarshal.SetCount(_viewPointRows, start + rowBytes);
        Span<byte> pointRow = CollectionsMarshal.AsSpan(_viewPointRows)[start..];
        pointRow.Clear();
        MemoryMarshal.Write(pointRow, in volume);
        _viewPointShaders.Add(row.Shader);

        return pointRow[Unsafe.SizeOf<GpuVolume>()..];
    }

    // One effect material of one volume, or one Resources.Components.Ambiance: its shader, or
    // ViewPointEffects.AmbianceRows for an ambiance, its name for the log, its place in the world's order, its volume,
    // the material, whether it is a pixel effect, and the values of an ambiance.
    internal readonly record struct Row(
        ulong Shader,
        string Name,
        int Order,
        PostVolume Volume,
        MaterialInstance Effect,
        bool IsPixel,
        GpuAmbiance Ambiance
    );
}

/// <summary>
/// The effects of the world's volumes in one frame, for the view step.
/// </summary>
/// <param name="CameraRows">The pixel effects and the camera effects, the lowest priority first.</param>
/// <param name="PointRows">
/// The point effects. The rows of one effect shader are together, the lowest priority first.
/// </param>
internal readonly record struct WorldEffects(List<VolumeEffects.Row> CameraRows, List<VolumeEffects.Row> PointRows);

/// <summary>
/// What the view step takes: one of Core's views, and the effects of the world's volumes, or null in a frame in which
/// the world step did not end.
/// </summary>
internal readonly record struct CameraViewInputs(RenderView View, WorldEffects? Effects);

/// <summary>
/// What the surfaces step takes: the G-buffer of one of Core's views, Core's world, and the view with its effects.
/// </summary>
/// <remarks>
/// The renderer drew the G-buffer, with the transparency's layers. The world gives its light and its ambiance, and the
/// step reads the point effects of the view.
/// </remarks>
internal readonly record struct VolumeSurfaceInputs(GBuffer GBuffer, GpuWorld World, CameraView Camera);
