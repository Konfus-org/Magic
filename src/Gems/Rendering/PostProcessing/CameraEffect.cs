using Magic.Graphics.Shaders;

namespace Magic.PostProcessing;

/// <summary>
/// One effect at the camera of a view: the struct of its shader, whether it is a pixel effect, which a pass runs, how
/// much of it holds at the camera, from 0 to 1, and where its params start in
/// <see cref="ViewCameraEffects.Params"/>, in bytes.
/// </summary>
public readonly record struct CameraEffect(ShaderTypeArgument Shader, bool IsPixel, float Weight, uint ParamsOffset);
