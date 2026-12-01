// Writes the row of a material that sets no param: every field of the material shader's struct at its initializer.
// The renderer reads it back once for each material shader, and packs each material's params over a copy of it.
module "ForwardRendering/Materials";
import Core.Heap;
import Core.Pass;
import Material.IMaterial;
import Surface.Surface;
import ForwardRendering.MaterialSurface;

// The header's x is the heap id of the buffer that gets the row.
[shader("compute")]
[numthreads(1, 1, 1)]
public void WriteMaterialDefaults<TMaterial : IMaterial>()
{
    BufferRef row = { GetPassHeader().x };
    row.Store<TMaterial>(0u, TMaterial());
}
