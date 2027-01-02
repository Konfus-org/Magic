namespace Magic.SlangShaderCompiler;

// A session, and each module loaded into it by its path, with the text that it was loaded from.
internal sealed record LoadedSession(nint Handle, Dictionary<string, (string Source, nint Module)> Modules);
