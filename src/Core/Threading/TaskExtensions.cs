using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using Magic.Debugging;

namespace Magic.Threading;

public static class TaskExtensions
{
    extension(Task task)
    {
        /// <summary>
        /// Lets <paramref name="task"/> run on without waiting for it.
        /// </summary>
        /// <remarks>
        /// If it faults, <paramref name="log"/> gets the exception as an error at the call site. If it is cancelled, the
        /// log gets nothing.
        /// </remarks>
        [SuppressMessage(
            "Design",
            "CA1030:Use events where appropriate",
            Justification = "Fire as in fire and forget, not raising an event."
        )]
        public void FireAndForget(
            Log log,
            [CallerMemberName] string member = "",
            [CallerFilePath] string file = "",
            [CallerLineNumber] int line = 0
        ) =>
            task.ConfigureAwait(false)
                .GetAwaiter()
                .OnCompleted(() =>
                {
                    if (task.Exception is { } fault)
                    {
                        log.Error(
                            $"A fire-and-forget task failed: {fault.InnerException ?? fault}",
                            member: member,
                            file: file,
                            line: line
                        );
                    }
                });
    }
}
