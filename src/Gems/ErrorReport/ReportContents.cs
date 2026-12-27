using System.Text.Json.Nodes;
using Magic.Files;

namespace Magic.ErrorReport;

/// <summary>
/// What a report holds, taken when it was asked for: its name, its screenshots and the state of the run.
/// </summary>
/// <param name="Name">The zip's name without its extension, as <c>Error_Cabin_1.0_2.0_3.0_20261128-101500</c>.</param>
/// <param name="Folder">The folder that the zip goes in.</param>
/// <param name="Screenshots">Each screenshot that was written, in <see cref="WorkFolder"/>.</param>
/// <param name="Details">The state of the run, which <c>report.json</c> holds.</param>
internal sealed record ReportContents(
    string Name,
    string Folder,
    IReadOnlyList<Screenshot> Screenshots,
    JsonObject Details
)
{
    /// <summary>
    /// The report's own folder, <c>&lt;Folder&gt;/&lt;Name&gt;</c>, which holds its screenshots until the zip holds
    /// them.
    /// </summary>
    public string WorkFolder => IFileSystem.Combine(Folder, Name);
}

/// <summary>
/// One screenshot of a report, which is a file on disk until the zip holds it.
/// </summary>
/// <param name="Path">The file on disk.</param>
/// <param name="Entry">Its name in the zip, as <c>screenshot.png</c> or
/// <c>views/CascadedShadows.Cascades.png</c>.</param>
internal readonly record struct Screenshot(string Path, string Entry);

/// <summary>
/// What a report says of the machine that Magic runs on.
/// </summary>
/// <param name="Os">The OS and its version.</param>
/// <param name="Architecture">The architecture of the process, as <c>X64</c>.</param>
/// <param name="Runtime">The version of .NET.</param>
/// <param name="Processors">How many processors the process can use.</param>
internal sealed record SystemDescription(string Os, string Architecture, string Runtime, int Processors);
