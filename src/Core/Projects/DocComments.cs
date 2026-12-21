using System.Collections.Immutable;
using System.IO;
using System.Text;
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

            string[] words = GetText(summary).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            summaries[id[prefix.Length..]] = string.Join(' ', words);
        }

        return summaries.ToImmutable();
    }

    // The text of a doc element. A reference with no text of its own, such as a see, gives the name that it refers
    // to: the doc file holds it as an id, such as F:Magic.Debugging.Log.Level.Info.
    private static string GetText(XElement element)
    {
        StringBuilder text = new();
        foreach (XNode node in element.Nodes())
        {
            if (node is XText words)
                text.Append(words.Value);
            else if (node is XElement { IsEmpty: true } reference)
                text.Append(GetName(reference));
            else if (node is XElement child)
                text.Append(GetText(child));
        }

        return text.ToString();
    }

    // The name that a reference with no text shows: the keyword, or the last name of the id, without its parameters.
    private static string GetName(XElement reference)
    {
        if ((string?)reference.Attribute("langword") is { } keyword)
            return keyword;

        string id = (string?)reference.Attribute("cref") ?? (string?)reference.Attribute("name") ?? "";
        int parameters = id.IndexOf('(', StringComparison.Ordinal);
        if (parameters >= 0)
            id = id[..parameters];

        return id[(id.LastIndexOfAny(['.', ':']) + 1)..];
    }
}
