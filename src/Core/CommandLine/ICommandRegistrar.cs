namespace Magic.CommandLine;

internal interface ICommandRegistrar
{
    void Register<T>(T target)
        where T : class;

    void Register(Type targetType);
}
