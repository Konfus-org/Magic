namespace Magic.ImGuiDebugUI;

/// <summary>
/// A change to one of ImGui's textures, queued in the frame that asked for it.
/// </summary>
/// <remarks>
/// The texture is the id that the UI gave it. The pixels are the whole texture as RGBA8, to make it or fill it again,
/// and null when ImGui let go of it.
/// </remarks>
internal readonly record struct DebugUITextureChange(ulong Texture, uint Frame, int Width, int Height, byte[]? Pixels);
