using Magic.Graphics.Shaders;

namespace Magic.PostProcessing;

/// <summary>
/// One effect at the camera of a view.
/// </summary>
/// <param name="Shader">The struct of its shader.</param>
/// <param name="IsPixel">Whether it is a pixel effect, which a pass runs.</param>
/// <param name="Weight">How much of it holds at the camera, from 0 to 1.</param>
/// <param name="ParamsOffset">Where its params start in <see cref="ViewCameraEffects.Params"/>, in bytes.</param>
public readonly record struct CameraEffect(ShaderTypeArgument Shader, bool IsPixel, float Weight, uint ParamsOffset);
