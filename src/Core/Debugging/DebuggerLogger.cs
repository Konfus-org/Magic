using System.Diagnostics;

namespace Magic.Debugging;

// Writes each line of the log to the output of a debugger while one is attached, such as the Output window of Visual
// Studio.
internal sealed class DebuggerLogger : ILogSink
{
    public void Write(in Log.Entry line)
    {
        if (Debugger.IsAttached)
            Debugger.Log((int)line.Level, null, line + "\n");
    }
}
