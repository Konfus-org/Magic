namespace Magic.ImGuiDebugUI.Tests;

/// <summary>
/// The test collection of the classes whose tests make a context of Dear ImGui.
/// </summary>
/// <remarks>
/// ImGui keeps the context that its calls work on in one static pointer of its library. So these tests run one after
/// another, while the other classes of the project run at the same time.
/// </remarks>
public sealed class ImGuiContexts;
