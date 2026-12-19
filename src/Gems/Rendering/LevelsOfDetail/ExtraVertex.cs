using System.Numerics;
using System.Runtime.InteropServices;

namespace Magic.LevelsOfDetail;

/// <summary>
/// An extra vertex of a pruned level, as the cache of <see cref="ModelLevels"/> holds it: a copy of the mesh's vertex
/// <see cref="Source"/> at <see cref="Position"/>.
/// </summary>
[StructLayout(LayoutKind.Sequential)]
internal readonly record struct ExtraVertex(int Source, Vector3 Position);
