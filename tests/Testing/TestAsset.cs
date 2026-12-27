namespace Magic.Testing;

/// <summary>
/// An asset file that the project of a <see cref="TestRun"/> holds from its start.
/// </summary>
/// <param name="Name">The name of the file.</param>
/// <param name="Id">The id in its sidecar.</param>
/// <param name="Type">The name of its asset type.</param>
/// <param name="Text">What the file holds.</param>
/// <param name="Gem">The gem whose own assets the file is one of; null for a file of the project.</param>
public readonly record struct TestAsset(string Name, ulong Id, string Type, string Text = "", string? Gem = null);
