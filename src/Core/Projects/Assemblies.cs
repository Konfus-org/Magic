using System.Diagnostics.CodeAnalysis;
using System.IO;
using System.Reflection;
using Magic.Files;
using Magic.Utils;

namespace Magic.Projects;

/// <summary>
/// The code of a run: it loads the code of the gems and the project.
/// </summary>
/// <remarks>
/// Each run makes one, and disposing it unloads the code of the run. A build of the code changes nothing in a run:
/// the next run, after a restart that the user or the owner asks for, loads the new build.
/// </remarks>
[SuppressMessage(
    "ApiDesign",
    "RS0030:Do not use banned APIs",
    Justification = "The development loader is the one place that loads code and reads an attribute."
)]
public sealed class Assemblies : Disposable
{
    private readonly IFileSystem _files;

    private readonly Dictionary<string, CodeLoadContext> _contexts = [with(StringComparer.OrdinalIgnoreCase)];

    internal Assemblies(IFileSystem files)
    {
        _files = files;
        Track(Unload);
    }

    // Nothing loads until Load or a reference. Add all the code before any loads, so each finds what it references.
    internal void Add(string path)
    {
        string name = Path.GetFileNameWithoutExtension(path);
        _contexts[name] = new CodeLoadContext(path, _files, _contexts);
    }

    internal bool Has(string name) => _contexts.ContainsKey(name);

    internal Result<Assembly> Load(string name) => _contexts[name].LoadCode();

    // Dispose this object after the gems, which use the code.
    private void Unload()
    {
        foreach (CodeLoadContext context in _contexts.Values)
        {
            context.Unload();
        }

        _contexts.Clear();
    }
}

[SuppressMessage(
    "ApiDesign",
    "RS0030:Do not use banned APIs",
    Justification = "The development loader is the one place that loads code and reads an attribute."
)]
internal static class AssemblyExtensions
{
    extension(Assembly assembly)
    {
        // The value of <AssemblyMetadata Include="key">, or null when it is missing or empty.
        public string? GetMetadata(string key)
        {
            foreach (AssemblyMetadataAttribute metadata in assembly.GetCustomAttributes<AssemblyMetadataAttribute>())
            {
                if (
                    string.Equals(metadata.Key, key, StringComparison.Ordinal)
                    && metadata.Value is { Length: > 0 } value
                )
                    return value;
            }

            return null;
        }
    }
}
