using System.Numerics;
using System.Runtime.InteropServices;
using Magic.Ecs.Components;
using Magic.Media;
using Magic.Utils;

namespace Magic.Graphics;

/// <summary>
/// Core's camera effects step: the effects of the world that hold at a camera. For each view, it makes the
/// <see cref="CameraView"/>: the pixel effects and the camera effects at its camera, each with its params as the volumes
/// there blend them and with its weight.
/// </summary>
/// <remarks>
/// An effect is a material of a <see cref="PostProcessing"/> whose shader implements the pixel effect contract or
/// the camera effect contract. The
/// volumes apply in order of priority, the lowest first, and in the order of the world where two have the same: each
/// moves the params towards its own by its weight at the camera, as the point effects do at each point. The effects
/// run in the order that the volumes first name them. It has two render steps: the scene, once a frame, which collects
/// the effects of the volumes, and the view, once for each view. The steps run on the render thread. Core makes it
/// when a gem provides the GPU.
/// </remarks>
internal sealed class CameraEffectsStep(IGraphicsApi gpu, GpuMaterials materials)
    : IRenderFrom<CameraEffectsSceneInputs>,
        IRender<CameraEffectsInputs, CameraView>
{
    private readonly List<Row> _rows = [];

    private readonly List<ViewCameraEffects> _views = [];

    /// <summary>
    /// The scene step: takes the rows of the frame from Core's scene. An effect whose material still loads has none
    /// yet.
    /// </summary>
    public void Render(in RenderFrame frame, RenderGraph graph, in CameraEffectsSceneInputs input)
    {
        SceneFrame scene = input.Scene.Frame;
        _rows.Clear();
        foreach (PostVolume volume in scene.PostVolumes)
        {
            foreach (MaterialInstance effect in volume.Effects.Effects)
            {
                if (
                    effect.Handle != Handle<Material>.None
                    && materials.TryGetParams(effect, out _, out EffectKind kind, out _)
                    && kind != EffectKind.Point
                )
                    _rows.Add(new Row(_rows.Count, volume, effect));
            }
        }

        _rows.Sort(static (a, b) => (a.Volume.Priority, a.Order).CompareTo((b.Volume.Priority, b.Order)));
    }

    /// <summary>
    /// The view step: one of Core's views, with the camera effects that hold at its camera.
    /// </summary>
    public CameraView? Render(in RenderFrame frame, RenderGraph graph, in CameraEffectsInputs input)
    {
        RenderView view = input.View;
        ViewCameraEffects effects = Upload(graph, view.Index, view.Matrices.Position, out string? error);
        if (error is not null)
            frame.Fail(RenderFailure.Resource, "The pixel and camera effects are not applied", error);

        return new CameraView { View = view, CameraEffects = effects };
    }

    /// <summary>
    /// Blends the effects at <paramref name="camera"/> and uploads their params. With <paramref name="error"/> when
    /// the params were not uploaded: the view then has no effects.
    /// </summary>
    private ViewCameraEffects Upload(RenderGraph graph, int view, Vector3 camera, out string? error)
    {
        error = null;
        while (_views.Count <= view)
        {
            _views.Add(new ViewCameraEffects());
        }

        ViewCameraEffects effects = _views[view];
        effects.Clear();
        List<CameraEffect> list = effects.EffectList;
        List<byte> bytes = effects.Bytes;
        foreach (Row row in _rows)
        {
            float weight = row.Volume.GetWeight(camera);
            if (
                weight <= 0
                || !materials.TryGetParams(
                    row.Effect,
                    out ShaderTypeArgument shader,
                    out EffectKind kind,
                    out ReadOnlySpan<byte> own
                )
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
                list.Add(new CameraEffect(shader, kind, 0, (uint)bytes.Count));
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

        if (list.Count == 0)
            return effects;

        Result<GpuBuffer> buffer = gpu.GetBuffer(
            new BufferDescription(
                "View camera effects",
                (long)BitOperations.RoundUpToPowerOf2((ulong)Math.Max(bytes.Count, 256))
            ),
            view
        );
        if (!buffer.Ok || !graph.Upload(buffer.Value, CollectionsMarshal.AsSpan(bytes)))
        {
            error = buffer.Ok ? "the upload ring has no room." : buffer.Error;
            effects.Clear();

            return effects;
        }

        effects.Params = buffer.Value;

        return effects;
    }

    /// <summary>
    /// One pixel or camera effect material of one volume: its place in the world's order, its volume and the material.
    /// </summary>
    private readonly record struct Row(int Order, PostVolume Volume, MaterialInstance Effect);
}

/// <summary>
/// What the camera effects' scene step takes: Core's scene of the frame.
/// </summary>
internal readonly record struct CameraEffectsSceneInputs(GpuScene Scene);

/// <summary>
/// What the camera effects' view step takes: one of Core's views.
/// </summary>
internal readonly record struct CameraEffectsInputs(RenderView View);
