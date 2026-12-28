using Magic.Gem;

namespace Magic.DebuggerLog;

public static class Registration
{
    public static void Register(GemDescription gem) => gem.Provides(static _ => new DebuggerOutput());
}
