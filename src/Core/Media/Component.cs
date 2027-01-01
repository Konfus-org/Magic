namespace Magic.Media;

/// <summary>
/// A component type as an asset: the <c>.cs</c> file of its struct, whose <c>.meta</c> holds the id that a file names
/// the component by.
/// </summary>
/// <remarks>
/// The file has the name of the struct, as <c>Transform.cs</c> for <c>Transform</c>, and it is in an asset directory:
/// the <c>Resources</c> folder of Core or of a gem, or the folder of a project. So a struct can get a new name with
/// its file, and each file that holds it still reads. Nothing loads this asset: it only gives the id.
/// </remarks>
public sealed class Component : IAsset<Component>;
