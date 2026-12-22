using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using Magic.Ecs;
using Magic.Media;
using Magic.Scripting;

namespace Magic.Projects;

/// <summary>
/// Takes, in a gem's <c>Gem.Register</c>, what the gem gives to Core and to the other gems.
/// </summary>
/// <remarks>
/// <para>
/// A gem has <c>public static class Gem</c> with <c>public static void Register(GemBuilder gem)</c> in its root namespace.
/// The build finds it there, so a gem that has none does not build.
/// </para>
/// <para>
/// The calls here need no object of the gem. A gem that has an object, such as one with parts or hooks that run each
/// frame, makes it with <see cref="EntryPoint{T}"/>, and names the parts of that object on what it returns.
/// </para>
/// </remarks>
public sealed class GemBuilder
{
    private readonly GemDefinition _gem;

    internal GemBuilder(GemDefinition gem) => _gem = gem;

    /// <summary>
    /// Makes the gem's object from what Core and the other gems provide, one time, and gives the calls that name its
    /// parts.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Call it one time. The object's hooks run each frame when it is an <see cref="IGem"/>, and it is disposed when
    /// the gem ends when it is an <see cref="IDisposable"/>.
    /// </para>
    /// <para>
    /// A gem that takes a part in <paramref name="make"/> is made after the gem that provides the part. A gem that
    /// takes a part of its own, directly or through other gems, is a cycle, and is not made.
    /// </para>
    /// </remarks>
    public EntryPointBuilder<T> EntryPoint<T>(Func<Services, T> make)
        where T : class
    {
        _gem.Create = make;

        return new EntryPointBuilder<T>(_gem);
    }

    /// <summary>
    /// Reads and writes the gem's own types through <paramref name="context"/>, the one JSON context that .NET
    /// generates for the gem's assembly: its settings, components and assets, and what its files hold.
    /// </summary>
    public void Json(JsonSerializerContext context) => _gem.Json = context;

    /// <summary>
    /// Provides the gem's settings of type <typeparamref name="TSettings"/>, which the store makes with their defaults
    /// and the overrides, and which the console and <c>--configure</c> reach by the keys of the type.
    /// </summary>
    /// <param name="contract">The type's property of the gem's JSON context, as <c>GemJson.Default.GemSettings</c>.</param>
    public void Settings<TSettings>(JsonTypeInfo<TSettings> contract)
        where TSettings : class, ISettings<TSettings>, new() =>
        _gem.Settings.Add(
            new StoredSettings(
                typeof(TSettings),
                store => store.Get(contract),
                (store, made) => store.Register((TSettings)made, contract)
            )
        );

    /// <summary>
    /// Declares the asset type <typeparamref name="TAsset"/>, which a <c>.meta</c> names by the name of the class. The
    /// gem gives an importer for it.
    /// </summary>
    public void Asset<TAsset>()
        where TAsset : class, IAsset<TAsset> => _gem.AssetTypes.Add(static assets => assets.AddType<TAsset>(null));

    /// <summary>
    /// Declares the component struct <typeparamref name="T"/>, which files name by the name of the struct.
    /// </summary>
    /// <param name="contract">The type's property of the gem's JSON context, as <c>GemJson.Default.Spin</c>.</param>
    public void Component<T>(JsonTypeInfo<T> contract)
        where T : unmanaged, IComponent => _gem.Components.Add(ComponentDefinition.Create(contract));

    /// <summary>
    /// Declares the script class <typeparamref name="T"/>, which runs the script file of the same name, as
    /// <c>Spin.cs</c> runs <c>Spin</c>.
    /// </summary>
    /// <remarks>
    /// A published game cannot find a class by its name, so the code of a compiled language declares each class. The
    /// gem of the language makes the copies, and the gem that runs scripts runs them.
    /// </remarks>
    public void Script<T>()
        where T : class, IScript, new() => _gem.Scripts.Add(new ScriptClass(typeof(T).Name, static () => new T()));
}
