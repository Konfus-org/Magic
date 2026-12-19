// A view that a gem writes on the GPU in the frame, such as a cascade that a shadow gem fits to the depths of the
// frame. The culling reads it in place of the view's row from the CPU (CasterViews in CasterViews.cs).
module "DeferredRendering/Culling/CullView";

// The twin of GpuCullView in GpuCullView.cs.
public struct GpuCullView
{
    public float4x4 clip_from_world;
    // The planes of the frustum that keeps the casters, each as its normal into the frustum and its distance: left,
    // right, bottom, top, near (none) and far.
    public float4 planes[6];
    public float texel_size;
    // A value that the gem that writes the view keeps for itself. The culling does not read it.
    public float extra;
    // The least radius in metres of an instance's bounding sphere that the view keeps.
    public float min_radius;
    // 1 when the view keeps no instance in this frame: the culling skips it, and its list has no draw.
    public uint is_skipped;
}
