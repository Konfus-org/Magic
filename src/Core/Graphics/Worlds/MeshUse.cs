namespace Magic.Graphics.Worlds;

/// <summary>
/// How a mesh of a <see cref="GpuWorld"/> is drawn.
/// </summary>
/// <param name="InstanceCount">The instances that draw it.</param>
/// <param name="FirstInstance">The index of the first of them in <see cref="GpuWorld.Instances"/>.</param>
/// <param name="Batch">The batch of that instance in <see cref="GpuWorld.Batches"/>.</param>
/// <param name="Flags">The flags of that instance.</param>
public readonly record struct MeshUse(int InstanceCount, int FirstInstance, int Batch, InstanceBits Flags);
