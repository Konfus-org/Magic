using System.Runtime.InteropServices;
using System.Text;
using Magic.Debugging;
using Magic.Graphics;
using Magic.Utils;

namespace Magic.ForwardRendering;

/// <summary>
/// What failed of an asset that a mesh draws, as <c>FailureKind</c> in <c>ForwardRendering/Failures.slang</c>. A param or
/// a texture draws in stripes over the real surface, and the other kinds draw solid.
/// </summary>
internal enum FailureKind : byte
{
    Model,
    Material,
    MaterialShader,
    Param,
    Texture,
}

/// <summary>
/// The failure table: a row for each failure that a mesh shows, with its kind and its text, as "Model failed:
/// Trees/Oak.fbx". An instance names its row, and row 0 is no failure.
/// </summary>
/// <remarks>
/// A row is made the first time that its failure is asked for, and the log gets one error for it then. Render thread.
/// </remarks>
internal sealed class Failures(IGraphicsApi gpu)
{
    /// <summary>
    /// The bytes of a row, <c>GpuFailureBytes</c> in the shader.
    /// </summary>
    private const int RowBytes = 64;

    /// <summary>
    /// The characters of a row's text.
    /// </summary>
    private const int TextBytes = 56;

    private static readonly string[] _kinds = ["Model", "Material", "Shader", "Param", "Texture"];

    private readonly Dictionary<(FailureKind, string), uint> _indices = [];

    /// <summary>
    /// The rows, row 0 empty.
    /// </summary>
    private readonly List<byte> _rows = [.. new byte[RowBytes]];

    private bool _isSent;

    /// <summary>
    /// The buffer of the rows, after <see cref="Update"/>.
    /// </summary>
    public GpuBuffer Table { get; private set; }

    /// <summary>
    /// The row of a failure of <paramref name="kind"/> of <paramref name="what"/>, which the first ask makes and logs.
    /// </summary>
    public uint Get(FailureKind kind, string what, string why)
    {
        if (_indices.TryGetValue((kind, what), out uint index))
            return index;

        index = (uint)(_rows.Count / RowBytes);
        _indices[(kind, what)] = index;
        string text = $"{_kinds[(int)kind]} failed: {what}";
        Log.Error($"{text}. {why}");
        Span<byte> row = stackalloc byte[RowBytes];
        row.Clear();
        _ = Ascii.FromUtf16(text, row.Slice(4, TextBytes), out int length);
        MemoryMarshal.Write(row, (uint)kind | ((uint)length << 16));
        _rows.AddRange(row);
        _isSent = false;

        return index;
    }

    /// <summary>
    /// Asks for the table's buffer and sends the rows that it does not have.
    /// </summary>
    /// <returns>False when the buffer was not made; the next frame tries again.</returns>
    public bool Update(RenderGraph graph)
    {
        Result<GpuBuffer> table = gpu.GetBuffer(
            new BufferDescription(
                "Failure table",
                (long)System.Numerics.BitOperations.RoundUpToPowerOf2((ulong)Math.Max(_rows.Count, 1024))
            )
        );
        if (!table.Ok)
            return false;

        if (table.Value != Table)
            _isSent = false;

        Table = table.Value;
        if (!_isSent)
            _isSent = graph.Upload(Table, CollectionsMarshal.AsSpan(_rows));

        return true;
    }
}
