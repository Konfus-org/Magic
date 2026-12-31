namespace Magic.Utils;

/// <summary>
/// What a <c>Register</c> returns: its <see cref="Dispose"/> takes back what was registered.
/// </summary>
public readonly record struct Subscription(Action Unregister) : IDisposable
{
    /// <summary>
    /// What a <c>Register</c> returns when it registered nothing: its <see cref="Dispose"/> does nothing.
    /// </summary>
    public static Subscription None { get; } = new(static () => { });

    public void Dispose() => Unregister();
}
