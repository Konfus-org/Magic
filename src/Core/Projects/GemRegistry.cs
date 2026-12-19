using System.Collections.Immutable;
using System.Globalization;
using System.Linq;
using System.Reflection;
using Magic.Debugging;
using Magic.Ecs;
using Magic.Files;
using Magic.Graphics.Steps;
using Magic.Media;
using Magic.Media.Pipeline;
using Magic.Utils;
using Magic.Worlds;
using Microsoft.Extensions.DependencyInjection;

namespace Magic.Projects;

/// <summary>
/// Finds the gems that a project lists and registers their classes, parts and interfaces with the services, without
/// making them.
/// </summary>
/// <remarks>
/// A gem that cannot be found or registered is logged, and the others go on without it.
/// </remarks>
internal static class GemRegistry
{
    // Any number of gems can implement these, so no gem provides them. A generic contract is held by its definition.
    private static readonly HashSet<Type> _hostContracts =
    [
        typeof(IGem),
        typeof(IDisposable),
        typeof(ILogSink),
        typeof(IHookIntoDomainLoading),
        typeof(IHookIntoWorldSave),
        typeof(IRender),
        typeof(IAssetImporter<>),
        typeof(IAssetExporter<>),
        typeof(ISettings),
        typeof(IRender<,>),
        typeof(IRenderFrom<>),
        typeof(IRenderInto<>),
    ];

    // Returns the gems in the order to make them: the listed gems, then the project's code, which is a gem too. The
    // services must already hold what the host provides.
    public static List<RegisteredGem> Register(
        Assemblies assemblies,
        IFileSystem files,
        ImmutableArray<string> listed,
        string? projectCode,
        ServiceCollection services
    )
    {
        if (listed.Any())
            Log.Info($"Loading {string.Join(", ", listed)}.");

        // Add each listed gem's code before any loads, so a gem's code finds a gem it references in any list order.
        List<(string Name, string Wanted, string Path)> named = [];
        HashSet<string> names = [with(StringComparer.OrdinalIgnoreCase)];
        foreach (string listing in listed)
        {
            // A listing is the gem's name, then optionally @ and the version it must have.
            int at = listing.IndexOf('@', StringComparison.Ordinal);
            string name = at < 0 ? listing : listing[..at];
            if (!names.Add(name))
            {
                Log.Error($"Gem {name} is listed twice; it is made once.");
                continue;
            }

            string path = GetPath(name);
            if (!files.FileExists(path))
            {
                Log.Error($"Gem {name} was not found: there is no {path}.");
                continue;
            }

            assemblies.Add(path);
            named.Add((name, at < 0 ? string.Empty : listing[(at + 1)..], path));
        }

        // The project's code comes after the listed gems, so a listed gem that it uses is made before it.
        if (projectCode is not null)
        {
            string name = System.IO.Path.GetFileNameWithoutExtension(projectCode);
            if (names.Add(name))
            {
                assemblies.Add(projectCode);
                named.Add((name, string.Empty, projectCode));
            }
            else
            {
                Log.Error($"The project's code is named {name}, as a gem that the project lists; it is not loaded.");
            }
        }

        // Register each gem with the services as its class, its parts and each interface they provide.
        List<RegisteredGem> registered = [];
        Dictionary<Type, RegisteredGem> providers = [];
        foreach ((string name, string wanted, string path) in named)
        {
            Result<RegisteredGem> found = Find(assemblies, files, name, path, path == projectCode);
            if (!found.Ok)
            {
                Log.Error(found.Error);
                continue;
            }

            RegisteredGem gem = found.Value;
            if (wanted.Length > 0 && !IsVersion(gem.Version, wanted))
            {
                Log.Error($"Gem {name} is {gem.Version.ToString(3)}, but the project asks for {wanted}.");
                continue;
            }

            if (FindClash(services, providers, gem) is { } clash)
            {
                Log.Error(clash);
                continue;
            }

            // The provider makes a factory's service again after it threw, which would make a failed gem twice.
            bool isTried = false;
            services.AddSingleton(
                gem.Type,
                provider =>
                {
                    if (isTried)
                        throw new InvalidOperationException($"it needs {gem.Name}, which was not made.");

                    isTried = true;
                    return ActivatorUtilities.CreateInstance(provider, gem.Type);
                }
            );

            // Each part is its property's value on the made gem. Settings are the exception: the gem is made with
            // them, as set before over their defaults. The gem's own class is a part that is already a service.
            providers[gem.Type] = gem;
            foreach (PropertyInfo part in gem.Parts)
            {
                Type type = part.PropertyType;
                providers[type] = gem;
                if (type.IsAssignableTo(typeof(ISettings)) && Settings.CanMake(type))
                {
                    services.AddTransient(type, provider => provider.GetRequiredService<Settings>().Get(type));
                    continue;
                }

                services.AddSingleton(
                    type,
                    provider =>
                        part.GetValue(provider.GetRequiredService(gem.Type))
                        ?? throw new InvalidOperationException($"{gem.Name}'s {part.Name} is null.")
                );
            }

            // Each interface is the part that implements it.
            foreach (Type contract in gem.Provides)
            {
                Type type = gem.PartTypes.First(part => part.IsAssignableTo(contract));
                services.AddSingleton(contract, provider => provider.GetRequiredService(type));
                providers[contract] = gem;
            }

            registered.Add(gem);
        }

        // A gem that takes the world needs what the world is made from.
        if (providers.TryGetValue(typeof(IEcs), out RegisteredGem? ecs))
            providers[typeof(World)] = ecs;

        // Sort each gem after the gems it needs: those its code references, and those whose part its constructor takes.
        // A gem in a cycle, or one that needs it, is logged and left out, as the provider hangs on a cycle.
        Dictionary<string, RegisteredGem> byName = registered.ToDictionary(
            gem => gem.Name,
            StringComparer.OrdinalIgnoreCase
        );
        List<RegisteredGem> sorted = [];
        HashSet<RegisteredGem> placed = [];
        HashSet<RegisteredGem> refused = [];
        HashSet<RegisteredGem> visiting = [];
        foreach (RegisteredGem gem in registered)
        {
            Place(gem);
        }

        return sorted;

        bool Place(RegisteredGem gem)
        {
            if (placed.Contains(gem))
                return true;

            // A gem visited again before it is placed is in a cycle; the gem that needs it says so.
            if (refused.Contains(gem) || !visiting.Add(gem))
                return false;

            List<string> needs = [.. gem.References];
            foreach (ParameterInfo parameter in gem.Type.GetConstructors()[0].GetParameters())
            {
                if (providers.TryGetValue(parameter.ParameterType, out RegisteredGem? provider))
                    needs.Add(provider.Name);
            }

            foreach (string name in needs)
            {
                RegisteredGem? need = byName.GetValueOrDefault(name);
                if (need == gem || (need is not null && Place(need)))
                    continue;

                string why =
                    need is not null && visiting.Contains(need) ? "which needs it: a cycle" : "which was not made";
                Log.Error($"Gem {gem.Name} was not made: it needs {name}, {why}.");
                visiting.Remove(gem);
                refused.Add(gem);
                return false;
            }

            visiting.Remove(gem);
            placed.Add(gem);
            sorted.Add(gem);
            return true;
        }
    }

    internal static string GetPath(string name) =>
        IFileSystem.Combine(AppContext.BaseDirectory, "Gems", name, name + ".dll");

    internal static string GetGemName(Type type) => type.Assembly.GetName().Name ?? type.Name;

    // A gem holds one IGem class with one public constructor. Its public instance properties are its parts. The
    // project's code is a gem whose assets are the project's folder, which the run already reads first, so it has no
    // folder of its own assets.
    private static Result<RegisteredGem> Find(
        Assemblies assemblies,
        IFileSystem files,
        string name,
        string path,
        bool isProject
    )
    {
        string what = isProject ? "The project's code" : $"Gem {name}";
        Result<Assembly> loaded = assemblies.Load(name);
        if (!loaded.Ok)
            return Result.Failure($"{what} could not be loaded from {path}: {loaded.Error}");

        // A referenced assembly named like a listed gem is that gem. One named like a gem beside Magic, and not in this
        // gem's folder, is a gem the project must list.
        Assembly assembly = loaded.Value;
        string folder = IFileSystem.GetParent(path);
        List<string> references = [];
        foreach (AssemblyName reference in assembly.GetReferencedAssemblies())
        {
            if (reference.Name is not { } referenced)
                continue;

            bool isCarried = files.FileExists(IFileSystem.Combine(folder, referenced + ".dll"));
            if (assemblies.Has(referenced))
                references.Add(referenced);
            else if (!isCarried && files.FileExists(GetPath(referenced)))
                return Result.Failure($"{what} was not made: it needs {referenced}, which the project doesn't list.");
        }

        List<Type> gems = [];
        foreach (Type type in assembly.GetLoadableTypes())
        {
            if (type.IsClass && !type.IsAbstract && type.IsAssignableTo(typeof(IGem)))
                gems.Add(type);
        }

        if (gems.Count != 1)
            return Result.Failure($"{what} must hold one class that implements IGem; it holds {gems.Count}.");

        Type gem = gems[0];
        int constructors = gem.GetConstructors().Length;
        if (constructors != 1)
            return Result.Failure($"{what}: {gem.Name} must have one public constructor; it has {constructors}.");

        List<PropertyInfo> parts = [.. gem.GetProperties(BindingFlags.Public | BindingFlags.Instance)];
        List<Type> provides = [];
        IEnumerable<Type> types = parts.Select(part => part.PropertyType).Prepend(gem);
        foreach (Type contract in types.SelectMany(type => type.GetInterfaces()))
        {
            if (!_hostContracts.Contains(contract.IsGenericType ? contract.GetGenericTypeDefinition() : contract))
                provides.Add(contract);
        }

        string author = assembly.GetCustomAttribute<AssemblyCompanyAttribute>()?.Company ?? name;
        string description = assembly.GetCustomAttribute<AssemblyDescriptionAttribute>()?.Description ?? string.Empty;
        Version version = assembly.GetName().Version ?? new Version(1, 0, 0);

        string resources = Assets.GetResources(assembly, folder);
        bool hasResources = !isProject && files.DirectoryExists(resources);

        return Result.Success(
            new RegisteredGem(
                name,
                author,
                description,
                version,
                gem,
                parts,
                provides,
                references,
                hasResources ? resources : null,
                folder
            )
        );
    }

    // The version must match each part that the wanted text gives, as 1, 1.2 or 1.2.3.
    private static bool IsVersion(Version version, string wanted)
    {
        ReadOnlySpan<int> parts = [version.Major, version.Minor, version.Build, version.Revision];
        string[] asked = wanted.Split('.');
        if (asked.Length > parts.Length)
            return false;

        for (int i = 0; i < asked.Length; i++)
        {
            bool isNumber = int.TryParse(asked[i], NumberStyles.None, CultureInfo.InvariantCulture, out int part);
            if (!isNumber || part != parts[i])
                return false;
        }

        return true;
    }

    // Why the gem is refused when a service already provides one of its interfaces, or null.
    private static string? FindClash(
        ServiceCollection services,
        Dictionary<Type, RegisteredGem> providers,
        RegisteredGem gem
    )
    {
        foreach (Type contract in gem.Provides)
        {
            foreach (ServiceDescriptor service in services)
            {
                // The world proxies what a gem provides, so it provides nothing itself.
                if (service.ImplementationInstance is World)
                    continue;

                // A part is registered as its class before its interfaces, so the class is what is found.
                Type provider = service.ImplementationInstance?.GetType() ?? service.ServiceType;
                if (!provider.IsAssignableTo(contract))
                    continue;

                string owner = providers.TryGetValue(provider, out RegisteredGem? other)
                    ? $"gem {other.Name}"
                    : provider.Name;
                return $"Gem {gem.Name} provides {GetName(contract)}, which {owner} already provides.";
            }
        }

        return null;
    }

    // As C# writes it: IAssetImporter<Texture>, not IAssetImporter`1.
    private static string GetName(Type type)
    {
        if (!type.IsGenericType)
            return type.Name;

        string name = type.Name[..type.Name.IndexOf('`', StringComparison.Ordinal)];

        return $"{name}<{string.Join(", ", Array.ConvertAll(type.GetGenericArguments(), GetName))}>";
    }
}
