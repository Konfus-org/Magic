namespace Magic.Utils;

/// <summary>
/// What a <c>Register</c> returns: its <see cref="Dispose"/> takes back what was registered.
/// </summary>
public readonly record struct Subscription(Action Unregister) : IDisposable
{
    public void Dispose() => Unregister();
}
