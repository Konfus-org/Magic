using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using Magic.Debugging;
using Magic.Graphics.Api;
using Magic.Graphics.Graph;
using Magic.Graphics.Steps;
using Magic.Media;

namespace Magic.Graphics.Gpu;

/// <summary>
/// What failed of an asset that a mesh draws, as <c>AssetFailureKind</c> in <c>World/Failures.slang</c>.
/// </summary>
/// <remarks>
/// A param or a texture draws in stripes over the real surface, and the other kinds draw solid.
/// </remarks>
internal enum AssetFailureKind : byte
{
    Model,
    Material,
    Shader,
    Param,
    Texture,
}

/// <summary>
/// The failure table: a row for each failure that a mesh shows, with its kind and its text, as "Model failed:
/// Trees/Oak.fbx".
/// </summary>
/// <remarks>
/// An instance names its row, and row 0 is no failure. A row is made the first time that its failure is asked for, and
/// the log gets one error for it then. Render thread.
/// </remarks>
internal sealed class GpuFailures(GpuResources gpu, RenderGraph graph, Log log)
{
    // The bytes of a row, FailureRowBytes in the shader.
    private const int RowBytes = 64;

    // The characters of a row's text.
    private const int TextBytes = 56;

    private static readonly string[] _kinds = ["Model", "Material", "Shader", "Param", "Texture"];

    private readonly Dictionary<(AssetFailureKind, string), uint> _indices = [];

    // The rows, row 0 empty.
    private readonly List<byte> _rows = [.. new byte[RowBytes]];

    private bool _isSent;

    /// <summary>
    /// The buffer of the rows, after <see cref="Update"/>.
    /// </summary>
    public GpuBuffer Table { get; private set; }

    /// <summary>
    /// The path of the asset with <paramref name="id"/>, or its id where it has no file: what a failure names.
    /// </summary>
    public static string GetName(Assets assets, ulong id) =>
        assets.GetPath(id) ?? id.ToString(CultureInfo.InvariantCulture);

    /// <summary>
    /// The row of a failure of <paramref name="kind"/> of <paramref name="what"/>, which the first ask makes and logs.
    /// </summary>
    public uint Get(AssetFailureKind kind, string what, string reason)
    {
        if (_indices.TryGetValue((kind, what), out uint index))
            return index;

        index = (uint)(_rows.Count / RowBytes);
        _indices[(kind, what)] = index;
        string text = $"{_kinds[(int)kind]} failed: {what}";
        log.Error($"{text}: {reason}");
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
    /// <remarks>
    /// When the buffer was not made, <paramref name="frame"/> lacks a resource, and the next frame tries again.
    /// </remarks>
    public void Update(in RenderFrame frame)
    {
        GpuBuffer table = graph.GetBuffer(
            frame,
            BufferDescription.CreateGrowing(CoreResources.FailureTable, _rows.Count, minBytes: 1024)
        );
        if (table != Table)
            _isSent = false;

        Table = table;
        if (!_isSent)
            _isSent = gpu.Upload(frame, Table, CollectionsMarshal.AsSpan(_rows));
    }
}
