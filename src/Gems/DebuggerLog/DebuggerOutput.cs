using System.Diagnostics;
using Magic.Debugging;

namespace Magic.DebuggerLog;

/// <summary>
/// Writes each line of the log to the output of a debugger while one is attached, such as the Output window of Visual
/// Studio.
/// </summary>
internal sealed class DebuggerOutput : ILogSink
{
    public void Write(in Log.Entry line)
    {
        if (Debugger.IsAttached)
            Debugger.Log((int)line.Level, null, line + "\n");
    }
}
