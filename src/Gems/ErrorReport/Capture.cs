using System.Text.Json.Nodes;

namespace Magic.ErrorReport;

/// <summary>
/// What a report holds, taken when it was asked for: its name, its screenshots and the state of the run.
/// </summary>
/// <param name="Name">The zip's name without its extension, as <c>Error_Cabin_1.0_2.0_3.0_20261128-101500</c>.</param>
/// <param name="Folder">The folder that the zip goes in.</param>
/// <param name="Screenshots">Each screenshot that was written, as a path on disk.</param>
/// <param name="Details">The state of the run, which <c>report.json</c> holds.</param>
public sealed record Capture(string Name, string Folder, IReadOnlyList<string> Screenshots, JsonObject Details);
