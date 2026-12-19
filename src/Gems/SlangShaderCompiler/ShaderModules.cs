using System.Collections.Immutable;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using Magic.Media;
using Magic.Utils;

namespace Magic.SlangShaderCompiler;

/// <summary>
/// Reads the modules that a compile is made from: <see cref="Shader"/> assets and all that they import.
/// </summary>
/// <remarks>
/// <c>import A.B;</c> names the shader at <c>Shaders/A/B.slang</c>. Any thread.
/// </remarks>
internal sealed partial class ShaderModules(Assets assets)
{
    private const string ShadersFolder = "Shaders";

    private const string Extension = ".slang";

    /// <summary>
    /// The asset paths that each shader imports, kept while the asset lives (a cache).
    /// </summary>
    /// <remarks>
    /// Many entries import the same modules, so the text of a module is searched one time, not one time for each entry.
    /// </remarks>
    private readonly ConditionalWeakTable<Shader, string[]> _imports = [];

    /// <summary>
    /// Loads the modules at <paramref name="roots"/> and everything they import, each once, with imports before what
    /// imports them.
    /// </summary>
    /// <remarks>
    /// It reads one level of imports at a time, all of the level at once, then puts the modules in order.
    /// </remarks>
    public async Task<Result<ImmutableArray<SlangModule>>> LoadAsync(List<string> roots, CancellationToken cancel)
    {
        // Each module's text and the paths that it imports, by its path.
        Dictionary<string, (string Text, string[] Imports)> read = [with(StringComparer.Ordinal)];

        // The paths to read next, each with the module that imports it, or empty for a root.
        List<(string Path, string ImportedBy)> level = [.. roots.Distinct().Select(root => (root, string.Empty))];
        while (level.Count > 0)
        {
            Result<Shader>[] shaders = await Task.WhenAll(level.Select(module => LoadShaderAsync(module.Path, cancel)))
                .ConfigureAwait(false);
            for (int i = 0; i < level.Count; i++)
            {
                (string path, string importedBy) = level[i];
                Result<Shader> shader = shaders[i];
                if (!shader.Ok)
                {
                    return Result.Failure(
                        importedBy.Length == 0 ? shader.Error : $"{importedBy} imports {path}: {shader.Error}"
                    );
                }

                read[path] = (shader.Value.Text, _imports.GetValue(shader.Value, FindImports));
            }

            List<(string Path, string ImportedBy)> next = [];
            foreach ((string path, _) in level)
            {
                foreach (string import in read[path].Imports)
                {
                    if (!read.ContainsKey(import) && !next.Exists(module => module.Path == import))
                        next.Add((import, path));
                }
            }

            level = next;
        }

        ImmutableArray<SlangModule>.Builder ordered = ImmutableArray.CreateBuilder<SlangModule>(read.Count);
        HashSet<string> visited = [with(StringComparer.Ordinal)];
        foreach (string root in roots)
        {
            Visit(root);
        }

        return Result.Success(ordered.DrainToImmutable());

        void Visit(string path)
        {
            if (!visited.Add(path))
                return;

            foreach (string import in read[path].Imports)
            {
                Visit(import);
            }

            // Shaders/Core/Heap.slang as the compiler names it, Core/Heap, which is what import Core.Heap; asks for.
            int start = path.StartsWith(ShadersFolder + "/", StringComparison.Ordinal) ? ShadersFolder.Length + 1 : 0;
            int end = path.EndsWith(Extension, StringComparison.OrdinalIgnoreCase)
                ? path.Length - Extension.Length
                : path.Length;
            ordered.Add(new SlangModule(path[start..end], path, read[path].Text));
        }
    }

    [GeneratedRegex(@"^\s*(?:__exported\s+)?import\s+([A-Za-z_][\w.]*)\s*;", RegexOptions.Multiline)]
    private static partial Regex ImportLine();

    /// <summary>
    /// Finds the asset path of each module that the text of <paramref name="shader"/> imports, in the order of the
    /// text.
    /// </summary>
    private static string[] FindImports(Shader shader)
    {
        MatchCollection lines = ImportLine().Matches(shader.Text);
        string[] imports = new string[lines.Count];
        for (int i = 0; i < imports.Length; i++)
        {
            imports[i] = $"{ShadersFolder}/{lines[i].Groups[1].Value.Replace('.', '/')}{Extension}";
        }

        return imports;
    }

    /// <summary>
    /// Loads the <see cref="Shader"/> asset at <paramref name="path"/>, or why not.
    /// </summary>
    private async Task<Result<Shader>> LoadShaderAsync(string path, CancellationToken cancel)
    {
        Handle<Shader> handle = assets.Find<Shader>(path);
        if (handle == Handle<Shader>.None)
            return Result.Failure($"there is no {path}.");

        Result<Shader> loaded = await assets.LoadAsync(handle, null, cancel).ConfigureAwait(false);

        return loaded.Ok ? loaded : Result.Failure($"{path} could not be read: {loaded.Error}");
    }
}
