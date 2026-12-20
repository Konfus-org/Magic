// The camera effect contract: an effect whose params hold at the camera of a view, such as how strong the bloom
// is. A module implements it in a struct named for its file, whose fields are the effect's params by name: numbers
// alone. A .mat names the module and sets the params, and a PostProcessing component names the .mat. Beside a Volume,
// the renderer blends the params of the volumes that the camera is in, with the weight of each. The gem that owns the
// effect reads the blended params and their weight, and moves its own values towards them by the weight, so the
// effect fades in as the camera goes into the volume. The contract has no code: the gem's own passes apply the values.
module "PostProcessing/Effect/ICameraEffect";

// The contract is IDefaultInitializable, so that the renderer can make the struct with its initializers: a param that
// a .mat leaves out takes the initializer of its field, or 0 with none.
public interface ICameraEffect : IDefaultInitializable
{
}
