namespace Magic.SlangShaderCompiler;

// A module's text with the name it imports as, in the order it is loaded: what one compile is made from.
internal readonly record struct SlangModule(string Name, string Path, string Source);
