using System.Runtime.InteropServices;

namespace Magic.DeferredRendering;

/// <summary>
/// Four unsigned integers, as a shader's <c>uint4</c>.
/// </summary>
[StructLayout(LayoutKind.Sequential, Pack = 4)]
internal readonly record struct UInt4(uint X, uint Y, uint Z, uint W);
