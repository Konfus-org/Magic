using System.Collections.Immutable;
using System.IO;
using System.Xml.Linq;
using Magic.Files;
using Magic.Projects;
using Magic.Utils;

namespace Magic.Configuration;

/// <summary>
/// The doc comments of the properties of a type, from the doc file that its build wrote, as settings and runtime
/// state show them.
/// </summary>
internal static class DocComments
{
    /// <summary>
    /// The summary of each of <paramref name="type"/>'s properties, by name, on one line; none when the doc file is
    /// missing.
    /// </summary>
    /// <remarks>
    /// The doc file of a gem's type is beside the gem's assembly. The doc file of a type of Core's is beside Magic.
    /// </remarks>
    public static ImmutableDictionary<string, string> ReadSummaries(IFileSystem files, Type type)
    {
        string file =
            type.Assembly == typeof(App).Assembly
                ? files.Combine(AppContext.BaseDirectory, $"{type.Assembly.GetName().Name}.xml")
                : Path.ChangeExtension(GemRegistry.GetPath(files, GemRegistry.GetGemName(type)), ".xml");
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
