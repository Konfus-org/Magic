using System.Reflection;
using System.Runtime.Loader;

namespace Magic.Development;

/// <summary>
/// Where the NuGet and native dependencies of one assembly are, as the dependency file that its build writes says.
/// </summary>
/// <param name="FindAssembly">The path of an assembly, or null when the file does not name it.</param>
/// <param name="FindLibrary">The path of a native library by its name, or null when the file does not name it.</param>
internal sealed record CodeDependencies(Func<AssemblyName, string?> FindAssembly, Func<string, string?> FindLibrary)
{
    /// <summary>
    /// Reads the dependency file beside the assembly at <paramref name="path"/> on the disk, as .NET does.
    /// </summary>
    /// <exception cref="InvalidOperationException">The file does not read, or the assembly is gone.</exception>
    public static CodeDependencies Read(string path)
    {
        AssemblyDependencyResolver resolver = new(path);

        return new CodeDependencies(resolver.ResolveAssemblyToPath, resolver.ResolveUnmanagedDllToPath);
    }
}
