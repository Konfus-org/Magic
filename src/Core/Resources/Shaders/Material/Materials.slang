// Writes the row of a material that sets no param: every field of the material shader's struct at its initializer.
// The renderer reads it back once for each material shader, and packs each material's params over a copy of it.
module "Magic/Material/Materials";
import Magic.Core.Heap;
import Magic.Core.Pass;

// The header's x is the heap id of the buffer that gets the row. TMaterial is IDefaultInitializable, as each contract
// of a material shader is: with that, TMaterial() runs the initializers of the struct. With no constraint it gives
// zeros.
[shader("compute")]
[numthreads(1, 1, 1)]
public void WriteMaterialDefaults<TMaterial : IDefaultInitializable>()
{
    BufferRef row = { GetPassHeader().x };
    row.Store<TMaterial>(0u, TMaterial());
}
