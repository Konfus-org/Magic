using System.Collections.Immutable;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using Magic.Graphics.Shaders;
using Magic.Media;
using Magic.Media.Pipeline;
using Magic.Utils;

namespace Magic.SlangShaderCompiler;

/// <summary>
/// Reads the modules that a compile is made from: <see cref="Shader"/> assets and all that they import.
/// </summary>
/// <remarks>
/// <c>import R.A.B;</c> names the shader that <see cref="ShaderModuleNames.GetModulePath"/> gives for <c>R/A/B</c>. A
/// shader is recorded as made from each shader that it imports, so a change to a module tells of a change to each
/// shader that imports it, however far up. A file that comes where a missing module can be does so too. Any thread.
/// </remarks>
internal sealed partial class ShaderModules(Assets assets)
{
    // The asset paths that each shader imports, kept while the asset lives (a cache).
    // Many entries import the same modules, so the text of a module is searched one time, not one time for each entry.
    private readonly ConditionalWeakTable<Shader, string[]> _imports = [];

    [GeneratedRegex(@"^\s*(?:__exported\s+)?import\s+([A-Za-z_][\w.]*)\s*;", RegexOptions.Multiline)]
    private static partial Regex ImportLine { get; }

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
            Result<Shader>[] shaders = await Task.WhenAll(
                    level.Select(module => LoadShaderAsync(module.Path, module.ImportedBy, cancel))
                )
                .ConfigureAwait(false);
            List<(string Path, string ImportedBy)> next = [];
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

                // The first read of a shader since it loaded records what it is made from: each import is asked for
                // it, also one that is read already.
                bool isRecorded = _imports.TryGetValue(shader.Value, out string[]? imports);
                imports ??= _imports.GetValue(shader.Value, FindImports);
                read[path] = (shader.Value.Text, imports);
                AddImports(next, path, imports, isRecorded, read);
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

            // Magic/Shaders/Core/Heap.slang as the compiler names it, Magic/Core/Heap, which is what
            // import Magic.Core.Heap; asks for.
            ordered.Add(new SlangModule(ShaderModuleNames.GetModuleName(path), path, read[path].Text));
        }
    }

    // Adds to next, the next level, each import of the module at path that no level has yet; or each import when the
    // module is not recorded.
    private static void AddImports(
        List<(string Path, string ImportedBy)> next,
        string path,
        string[] imports,
        bool isRecorded,
        Dictionary<string, (string Text, string[] Imports)> read
    )
    {
        foreach (string import in imports)
        {
            if (!isRecorded || (!read.ContainsKey(import) && !next.Exists(module => module.Path == import)))
                next.Add((import, path));
        }
    }

    // Finds the asset path of each module that the text of shader imports, in the order of the
    // text.
    private string[] FindImports(Shader shader)
    {
        MatchCollection lines = ImportLine.Matches(shader.Text);
        string[] imports = new string[lines.Count];
        for (int i = 0; i < imports.Length; i++)
        {
            imports[i] = ShaderModuleNames.GetModulePath(assets, lines[i].Groups[1].Value);
        }

        return imports;
    }

    // Records that the shader dependent lists each folder that the missing module at path can come to, so a file that
    // comes there makes the shader again. A module with no file has no id to record. The next read of the shader forgets
    // the folders.
    private void RecordMissing(string path, ulong dependent)
    {
        _ = assets.GetNeighbors(new AssetFile(dependent, path, default, null));

        // ShaderModuleNames.GetModulePath also looks in the Shaders folder after the root.
        int slash = path.IndexOf('/', StringComparison.Ordinal);
        if (slash > 0)
        {
            string inShaders = $"{path[..slash]}/{BuildInfo.ShadersFolder}{path[slash..]}";
            _ = assets.GetNeighbors(new AssetFile(dependent, inShaders, default, null));
        }
    }

    // Loads the Shader asset at path, or why not. The shader at
    // importedBy, when there is one, is recorded as made from it.
    private async Task<Result<Shader>> LoadShaderAsync(string path, string importedBy, CancellationToken cancel)
    {
        ulong dependent = importedBy.Length == 0 ? 0 : assets.Find<Shader>(importedBy).Id;
        AssetHandle<Shader> handle = assets.Find<Shader>(path);
        if (handle == AssetHandle<Shader>.None)
        {
            if (dependent != 0)
                RecordMissing(path, dependent);

            return Result.Failure($"there is no {path}.");
        }

        Result<Shader> loaded = await assets.LoadAsync(handle, dependent, null, cancel).ConfigureAwait(false);

        return loaded.Ok ? loaded : Result.Failure($"{path} was not read: {loaded.Error}");
    }
}
