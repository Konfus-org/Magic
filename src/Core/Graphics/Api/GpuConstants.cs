using System.Runtime.InteropServices;

namespace Magic.Graphics.Api;

/// <summary>
/// The 16 bytes a pass pushes to its shaders: a small pass's values, or in <see cref="X"/> the heap id of its
/// constants.
/// </summary>
/// <remarks>
/// Shaders read them as the header of <c>Core/Pass.slang</c>, with the same four names.
/// </remarks>
[StructLayout(LayoutKind.Sequential)]
public readonly record struct GpuConstants(uint X, uint Y = 0, uint Z = 0, uint W = 0);
