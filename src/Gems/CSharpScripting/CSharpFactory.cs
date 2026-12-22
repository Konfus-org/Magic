using System.IO;
using Magic.Media;
using Magic.Scripting;

namespace Magic.CSharpScripting;

/// <summary>
/// Makes the copies of the C# scripts: each <c>.cs</c> file runs the script class of its name, which the code of a
/// gem declares with <c>gem.Script&lt;T&gt;()</c>.
/// </summary>
internal sealed class CSharpFactory(Scripts scripts) : IScriptFactory
{
    public IScript? Create(AssetHandle<Script> script, string file)
    {
        if (!file.EndsWith(".cs", StringComparison.OrdinalIgnoreCase))
            return null;

        string name = Path.GetFileNameWithoutExtension(file);

        return scripts.Make(name)
            ?? throw new InvalidOperationException(
                $"no gem that runs declares a script class named {name} with gem.Script<{name}>()."
            );
    }
}
