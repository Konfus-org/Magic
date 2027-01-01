using System.Diagnostics.CodeAnalysis;
using System.IO;
using System.IO.Pipes;
using Magic.CLI;
using Magic.Debugging;
using Magic.Gem;
using Magic.Graphics.Output;
using Magic.Graphics.Views;
using Magic.Utils;

namespace Magic.Bridge;

public static class Registration
{
    // How long an exit or a crash waits for an owner that does not read. The owner stops an engine after 3 s.
    private static readonly TimeSpan _exitLimit = TimeSpan.FromSeconds(2);

    [SuppressMessage(
        "ApiDesign",
        "RS0030:Do not use banned APIs",
        Justification = "The owner's protocol is the process's own standard output."
    )]
    public static void Register(GemRegistration gem) =>
        gem.Provides(static services => new Link(
                services.Get<App>(),
                services.Get<ITerminal>(),
                Console.OpenStandardOutput,
                Console.Error,
                RegisterProcessExit,
                _exitLimit,
                services.Get<Log>()
            ))
            .Provides(static services => new Frames(services.Get<App>(), ConnectAsync, services.Get<Log>()))
            .Render<Frames, FrameInput>(
                static part => part.SendFrame,
                static inputs => new(inputs.Get<RenderView>(), inputs.Get<Picture>())
            );

    // Connects to the pipe of the owner that has the name.
    private static async Task<Stream> ConnectAsync(string name, CancellationToken cancel)
    {
        NamedPipeClientStream pipe = new(".", name, PipeDirection.Out, PipeOptions.Asynchronous);
        try
        {
            await pipe.ConnectAsync(cancel).ConfigureAwait(false);

            return pipe;
        }
        catch
        {
            await pipe.DisposeAsync().ConfigureAwait(false);

            throw;
        }
    }

    // Has flush run as the process exits, until the subscription is disposed.
    private static Subscription RegisterProcessExit(Action flush)
    {
        AppDomain.CurrentDomain.ProcessExit += OnExit;

        return new Subscription(() => AppDomain.CurrentDomain.ProcessExit -= OnExit);

        void OnExit(object? sender, EventArgs e) => flush();
    }
}
