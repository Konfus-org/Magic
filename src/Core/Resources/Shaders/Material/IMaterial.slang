// The material contract: a module implements it in a struct named for its file, whose fields are the material's params
// by name, laid out scalar. A TextureRef field is a texture param, read with the SamplerRef field named for it with
// "Sampler" after. A .mat names the module and sets the params. The passes that draw a mesh are generic over the struct
// (EvaluateMaterialSurface in Surface/MaterialSurface.slang): each fragment loads the struct from its instance's
// material row and turns into a surface. A material has no vertex stage: the pass's vertex stage puts the triangle on
// screen, and the material says what it is made of there. A translucent material, such as glass, declares
// `static const uint Translucent = 1;`: it draws over the lit picture, letting what is behind through. A porous
// material, such as foliage, declares `static const uint Porous = 1;`: the sky's light goes through the gaps of its
// surface.
module "Magic/Material/IMaterial";

import Magic.Surface.Surface;

// The contract is IDefaultInitializable, so that the renderer can make the struct with its initializers: a param that
// a .mat leaves out takes the initializer of its field, or 0 with none.
public interface IMaterial : IDefaultInitializable
{
    SurfaceOutputs Evaluate(SurfaceInputs inputs);
}
