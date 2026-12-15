using System.Numerics;

namespace Magic.ImGuiDebugUI;

/// <summary>
/// One draw of a <see cref="DebugUIFrame"/>.
/// </summary>
/// <remarks>
/// The clip rectangle is left, top, right and bottom in target pixels. The texture is the id that the UI gave it. The
/// indices and vertices count from the start of the frame's.
/// </remarks>
internal readonly record struct DebugUIDraw(
    Vector4 Clip,
    ulong Texture,
    uint IndexCount,
    uint FirstIndex,
    uint FirstVertex
);
