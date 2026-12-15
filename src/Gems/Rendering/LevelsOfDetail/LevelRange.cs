using System.Runtime.InteropServices;

namespace Magic.LevelsOfDetail;

/// <summary>
/// One level of detail of a mesh.
/// </summary>
/// <param name="Mesh">The index of the mesh in its model.</param>
/// <param name="FirstIndex">Its first index in <see cref="ModelLevels.Indices"/>.</param>
/// <param name="IndexCount">Its count of indices.</param>
/// <param name="Error">How far it can be from the mesh, in the mesh's metres.</param>
[StructLayout(LayoutKind.Sequential, Pack = 4)]
internal readonly record struct LevelRange(int Mesh, int FirstIndex, int IndexCount, float Error);
