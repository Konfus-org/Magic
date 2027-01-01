using Magic.Files;
using Magic.Media.Pipeline;

namespace Magic.Testing;

/// <summary>
/// The JSON format of a test with no run.
/// </summary>
public static class TestJson
{
    /// <summary>
    /// The format of Core's own types, as the app makes it for what outlasts a run.
    /// </summary>
    public static JsonFormat Create() => new([JsonTypes.Default], new HandleRecords());
}
