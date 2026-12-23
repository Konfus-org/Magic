namespace Magic.Testing;

/// <summary>
/// An asset file that the project of a <see cref="TestRun"/> holds from its start: the name of the file, the id of
/// its sidecar, and the name of its asset type.
/// </summary>
public readonly record struct TestAsset(string Name, ulong Id, string Type);
