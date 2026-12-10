using System.Numerics;
using System.Runtime.InteropServices;
using Magic.Debugging;
using Magic.Ecs.Components;
using Magic.Graphics;
using Magic.Media;
using Magic.Utils;

namespace Magic.Volumes;

/// <summary>
/// The point effects of the world on the GPU: a row for each effect material of each <see cref="PostProcessing"/> that
/// holds at each point, with
/// where its volume is and the params of its material, for the shader that applies the effect to read at each point.
/// </summary>
/// <remarks>
/// The rows of one effect shader are together, the lowest priority first, and in the order of the world where two have
/// the same. A view gets the rows whose volume it sees. Render thread.
/// </remarks>
internal sealed class PointEffects(IGraphicsApi gpu, GpuMaterials materials)
{
    /// <summary>
    /// The most volumes of one effect that apply. Each pixel that reads the effect tests each of them, so more cost
    /// each pixel; the world logs a warning one time for an effect that has more.
    /// </summary>
    public const int MaxVolumes = 64;

    /// <summary>
    /// The bytes of an effect's params in a row, after its <see cref="GpuVolume"/>: the most that the point effect
    /// contract allows.
    /// </summary>
    private const int ParamsBytes = 64;

    private readonly List<Row> _rows = [];

    private readonly List<byte> _viewBytes = [];

    /// <summary>
    /// The planes of the convex volumes of the view in work, in each volume's own space in metres.
    /// </summary>
    private readonly List<Vector4> _viewPlanes = [];

    /// <summary>
    /// The rows that the view in work sees.
    /// </summary>
    private readonly List<Row> _seen = [];

    /// <summary>
    /// The effect shaders that the world had too many volumes of, each warned of one time.
    /// </summary>
    private readonly HashSet<ulong> _warned = [];

    /// <summary>
    /// The effect shaders whose params are larger than <see cref="ParamsBytes"/>, each warned of one time.
    /// </summary>
    private readonly HashSet<ulong> _tooLarge = [];

    /// <summary>
    /// Takes the rows of the frame from <paramref name="scene"/>. An effect whose material still loads has none yet.
    /// </summary>
    public void Collect(SceneFrame scene)
    {
        _rows.Clear();
        foreach (PostVolume volume in scene.PostVolumes)
        {
            foreach (MaterialInstance effect in volume.Effects.Effects)
            {
                if (
                    effect.Handle == Handle<Material>.None
                    || !materials.TryGetParams(
                        effect,
                        out ShaderTypeArgument shader,
                        out EffectKind kind,
                        out ReadOnlySpan<byte> packed
                    )
                    || kind != EffectKind.Point
                )
                    continue;

                if (packed.Length <= ParamsBytes)
                    _rows.Add(new Row(shader.Module.Id, _rows.Count, volume, effect));
                else if (_tooLarge.Add(shader.Module.Id))
                    Log.Warn(
                        $"A point effect has params of {packed.Length} bytes, more than the {ParamsBytes} that the contract allows; it does not apply."
                    );
            }
        }

        _rows.Sort(
            static (a, b) => (a.Shader, a.Volume.Priority, a.Order).CompareTo((b.Shader, b.Volume.Priority, b.Order))
        );

        // Keeps the first rows of each shader, which are those of the lowest priority.
        int kept = 0;
        int ofShader = 0;
        for (int i = 0; i < _rows.Count; i++)
        {
            ofShader = i > 0 && _rows[i].Shader == _rows[i - 1].Shader ? ofShader + 1 : 1;
            if (ofShader <= MaxVolumes)
                _rows[kept++] = _rows[i];
            else if (_warned.Add(_rows[i].Shader))
                Log.Warn(
                    $"The world has more than {MaxVolumes} volumes of one point effect; only the {MaxVolumes} of the lowest priority apply."
                );
        }

        _rows.RemoveRange(kept, _rows.Count - kept);
    }

    /// <summary>
    /// Uploads the rows whose volume's sphere is in <paramref name="frustum"/>, so a view with none in sight loops over
    /// none at each pixel. None when the view sees no volume, and with <paramref name="error"/> when the rows were not
    /// uploaded: the view then has none. <see cref="Find"/> then finds the rows of each effect.
    /// </summary>
    public GpuBuffer Upload(RenderGraph graph, int view, in FrustumPlanes frustum, out string? error)
    {
        error = null;
        _viewBytes.Clear();
        _viewPlanes.Clear();
        _seen.Clear();
        ReadOnlySpan<Vector4> sides = frustum.AsSpan();
        foreach (Row row in _rows)
        {
            Vector4 sphere = row.Volume.Sphere;
            bool isSeen = true;
            foreach (Vector4 side in sides)
            {
                isSeen &=
                    Vector3.Dot(new Vector3(side.X, side.Y, side.Z), new Vector3(sphere.X, sphere.Y, sphere.Z))
                        + side.W
                        + sphere.W
                    > 0;
            }

            if (isSeen && materials.TryGetParams(row.Effect, out _, out _, out _))
                _seen.Add(row);
        }

        // The rows, then the planes of the convex volumes, which each row points at.
        int rowBytes = Marshal.SizeOf<GpuVolume>() + ParamsBytes;
        foreach (Row row in _seen)
        {
            _ = materials.TryGetParams(row.Effect, out _, out _, out ReadOnlySpan<byte> packed);
            GpuVolume volume = row.Volume.Volume with
            {
                FirstPlane = (uint)((_seen.Count * rowBytes) + (_viewPlanes.Count * Marshal.SizeOf<Vector4>())),
                PlaneCount = (uint)row.Volume.Planes.Length,
            };
            Vector3 scale =
                new Vector3(volume.HalfSizeAndBlend.X, volume.HalfSizeAndBlend.Y, volume.HalfSizeAndBlend.Z) * 2;
            foreach (Vector4 plane in row.Volume.Planes)
            {
                // The plane after the scale: its normal divides by the scale, and is made of length 1 again.
                Vector3 normal = new Vector3(plane.X, plane.Y, plane.Z) / scale;
                _viewPlanes.Add(new Vector4(normal, plane.W) / normal.Length());
            }

            int start = _viewBytes.Count;
            CollectionsMarshal.SetCount(_viewBytes, start + rowBytes);
            Span<byte> bytes = CollectionsMarshal.AsSpan(_viewBytes)[start..];
            bytes.Clear();
            MemoryMarshal.Write(bytes, in volume);
            packed.CopyTo(bytes[Marshal.SizeOf<GpuVolume>()..]);
        }

        _viewBytes.AddRange(MemoryMarshal.AsBytes(CollectionsMarshal.AsSpan(_viewPlanes)));

        if (_viewBytes.Count == 0)
            return GpuBuffer.None;

        Result<GpuBuffer> rows = gpu.GetBuffer(
            new BufferDescription(
                "View point effects",
                (long)BitOperations.RoundUpToPowerOf2((ulong)Math.Max(_viewBytes.Count, 256))
            ),
            view
        );
        if (!rows.Ok || !graph.Upload(rows.Value, CollectionsMarshal.AsSpan(_viewBytes)))
        {
            error = rows.Ok ? "the upload ring has no room." : rows.Error;
            _seen.Clear();

            return GpuBuffer.None;
        }

        return rows.Value;
    }

    /// <summary>
    /// Finds the rows in <paramref name="rows"/> of the effect whose struct <paramref name="effect"/> declares, from the
    /// last <see cref="Upload"/>; a count of 0 when the view sees none. The rows of one shader are together.
    /// </summary>
    public GpuPointEffects Find(GpuBuffer rows, Handle<Shader> effect)
    {
        int first = 0;
        while (first < _seen.Count && _seen[first].Shader != effect.Id)
            first++;

        if (first == _seen.Count)
            return default;

        int count = 1;
        while (first + count < _seen.Count && _seen[first + count].Shader == effect.Id)
        {
            count++;
        }

        return new GpuPointEffects
        {
            Rows = rows.Id,
            First = (uint)first,
            Count = (uint)count,
        };
    }

    /// <summary>
    /// One effect material of one volume: its shader, its place in the world's order, its volume and the material.
    /// </summary>
    private readonly record struct Row(ulong Shader, int Order, PostVolume Volume, MaterialInstance Effect);
}
