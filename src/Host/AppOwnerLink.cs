using System.Net.WebSockets;
using System.Text;
using Magic.Debugging;

namespace Magic;

/// <summary>
/// Keeps Magic running only while its owner sends. Magic connects a WebSocket to <c>/magic/owner</c> on the owner's
/// port. The owner sends a message at least once a second.
/// </summary>
/// <remarks>
/// A text message <c>restart</c> restarts the run, as the <c>restart</c> command does, so the owner starts a new build.
/// Each other message says only that the owner runs.
/// </remarks>
internal static class AppOwnerLink
{
    private const string RestartMessage = "restart";

    /// <summary>
    /// How long the owner can send nothing before Magic exits.
    /// </summary>
    private static readonly TimeSpan _silence = TimeSpan.FromSeconds(5);

    /// <summary>
    /// Connects to <paramref name="owner"/>, and exits Magic when the owner closes the connection or sends nothing for
    /// 5 seconds. Call it one time, after the command line set the owner.
    /// </summary>
    public static async Task WatchAsync(App app, AppOwner owner)
    {
        Log.Info($"Owned by {owner.Name} on port {owner.Port}. Magic exits when {owner.Name} stops sending.");
        using ClientWebSocket link = new();
        try
        {
            await link.ConnectAsync(new Uri($"ws://127.0.0.1:{owner.Port}/magic/owner"), CancellationToken.None)
                .ConfigureAwait(false);
        }
        catch (WebSocketException ex)
        {
            Log.Error($"{owner.Name} can't be reached on port {owner.Port}, so Magic exits: {ex.Message}");
            app.Exit();

            return;
        }

        byte[] message = new byte[256];
        try
        {
            while (true)
            {
                using CancellationTokenSource silence = new(_silence);
                WebSocketReceiveResult received = await link.ReceiveAsync(message, silence.Token).ConfigureAwait(false);
                if (received.MessageType == WebSocketMessageType.Close)
                    break;

                if (
                    received is { MessageType: WebSocketMessageType.Text, EndOfMessage: true }
                    && Encoding.UTF8.GetString(message, 0, received.Count) == RestartMessage
                )
                {
                    Log.Info($"{owner.Name} asked for a restart.");
                    app.Restart();
                }
            }
        }
        catch (OperationCanceledException) { }
        catch (WebSocketException) { }

        Log.Info($"{owner.Name} stopped sending, so Magic exits.");
        app.Exit();
    }
}
