using System.Collections.Immutable;
using System.IO;
using System.Xml.Linq;
using Magic.Files;
using Magic.Utils;

namespace Magic.Projects;

/// <summary>
/// Reads the doc comments of the properties of a type from the doc file that its build wrote, for
/// <see cref="Settings"/>.
/// </summary>
internal static class DocComments
{
    // The summary of each property by name, on one line, or none when the doc file is missing.
    public static ImmutableDictionary<string, string> ReadSummaries(IFileSystem files, Type type)
    {
        string file =
            type.Assembly == typeof(App).Assembly
                ? IFileSystem.Combine(AppContext.BaseDirectory, $"{type.Assembly.GetName().Name}.xml")
                : Path.ChangeExtension(GemRegistry.GetPath(GemRegistry.GetGemName(type)), ".xml");
        Result<string> docs = files.ReadText(file);
        if (!docs.Ok)
            return [];

        // A property's doc is the member P:Namespace.Type.Property, its summary's text on one line.
        string prefix = $"P:{type.FullName?.Replace('+', '.')}.";
        ImmutableDictionary<string, string>.Builder summaries = ImmutableDictionary.CreateBuilder<string, string>();
        foreach (XElement member in XDocument.Parse(docs.Value).Descendants("member"))
        {
            if ((string?)member.Attribute("name") is not { } id || !id.StartsWith(prefix, StringComparison.Ordinal))
                continue;

            if (member.Element("summary") is not { } summary)
                continue;

            string[] words = summary.Value.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            summaries[id[prefix.Length..]] = string.Join(' ', words);
        }

        return summaries.ToImmutable();
    }
}
