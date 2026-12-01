// The impostor row of a mesh, which an impostor gem fills for each mesh and the culling reads: the twin of GpuImpostor
// in the Impostors gem's Rows.cs. A mesh whose frame_texels is 0 has no impostor.
module "ForwardRendering/ImpostorRow";
import Core.Heap;

public struct GpuImpostor
{
    // The colour of each view, with its coverage in a.
    public TextureRef albedo;
    // The normal of each view in its own frame, and the depth in a.
    public TextureRef normal_depth;
    // The occlusion, the roughness and the metallic of each view.
    public TextureRef orm;
    public SamplerRef sampler;
    // The views along each side of the grid.
    public uint frames;
    // The texels along each side of a view; 0 for no impostor yet.
    public float frame_texels;
    public uint pad0;
    public uint pad1;
}
