using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using Magic.Utils;

namespace Magic.SlangShaderCompiler;

/// <summary>
/// One compiler of the pool: its own global session, and a session for each optimization level that keeps the modules
/// it loaded for the next compile.
/// </summary>
/// <remarks>
/// Only one thread at a time uses a worker and all that it made: Slang lets distinct global sessions run at the same
/// time, but not two calls into one global session or what it made.
/// </remarks>
internal sealed class SlangWorker : Disposable
{
    private readonly nint _globalSession;

    private readonly Dictionary<ShaderOptimization, LoadedSession> _sessions = [];

    private SlangWorker(nint globalSession) => _globalSession = globalSession;

    /// <summary>
    /// Creates a worker with a global session of its own. It gives false when the compiler does not start.
    /// </summary>
    public static unsafe bool TryCreate([NotNullWhen(true)] out SlangWorker? worker)
    {
        void* globalSession = Slang.CreateGlobalSession();
        worker = globalSession == null ? null : new SlangWorker((nint)globalSession);

        return worker is not null;
    }

    /// <summary>
    /// Loads into the session at <paramref name="optimization"/> each of <paramref name="modules"/> that it has not
    /// loaded yet; or the first module that does not compile.
    /// </summary>
    /// <remarks>
    /// The session owns the modules, and frees them with itself. Modules that later compiles share, such as the heap,
    /// load one time for each worker. A session that loaded another text of a module, or that a module did not compile
    /// in, goes for a new one, because what imports that module can change with it.
    /// </remarks>
    public unsafe Result<LoadedSession> LoadModules(
        ShaderOptimization optimization,
        ImmutableArray<SlangModule> modules
    )
    {
        LoadedSession? session = _sessions.GetValueOrDefault(optimization);
        foreach (SlangModule source in modules)
        {
            if (
                session is not null
                && session.Modules.TryGetValue(source.Path, out (string Source, nint Module) loaded)
                && loaded.Source != source.Source
            )
            {
                Drop(optimization);
                session = null;

                break;
            }
        }

        if (session is null)
        {
            Result<nint> created = CreateSession((void*)_globalSession, optimization);
            if (!created.Ok)
                return Result.Failure(created.Error);

            session = new LoadedSession(created.Value, new(StringComparer.Ordinal));
            _sessions[optimization] = session;
        }

        void* diagnostics = null;
        foreach (SlangModule source in modules)
        {
            if (session.Modules.ContainsKey(source.Path))
                continue;

            void* module;
            fixed (
                byte* name = CString.ToBytes(source.Name),
                    path = CString.ToBytes(source.Path),
                    text = CString.ToBytes(source.Source)
            )
            {
                module = Slang.LoadModuleFromSourceString((void*)session.Handle, name, path, text, &diagnostics);
            }

            string messages = Slang.TakeDiagnostics(ref diagnostics);
            if (module == null)
            {
                Drop(optimization);

                return Result.Failure($"{source.Path} does not compile:\n{messages}");
            }

            session.Modules[source.Path] = (source.Source, (nint)module);
        }

        return Result.Success(session);
    }

    /// <summary>
    /// Releases each session, then the global session that made them.
    /// </summary>
    protected override unsafe void OnDispose()
    {
        foreach (LoadedSession session in _sessions.Values)
        {
            Slang.Release((void*)session.Handle);
        }

        Slang.Release((void*)_globalSession);
    }

    /// <summary>
    /// Creates a session over <paramref name="globalSession"/> at <paramref name="optimization"/>.
    /// </summary>
    /// <remarks>
    /// The session uses SPIR-V 1.6, row-major matrices, kept entry names, warnings as errors, and scalar buffer layout,
    /// because C# packs a struct and the heap reads one that way. A change here, other than to the level, must raise
    /// <see cref="ShaderCache.Version"/>.
    /// </remarks>
    private static unsafe Result<nint> CreateSession(void* globalSession, ShaderOptimization optimization)
    {
        int result;
        void* session;
        fixed (byte* profileName = "spirv_1_6\0"u8)
        fixed (byte* all = "all\0"u8)
        fixed (byte* profileUpgrade = "41012\0"u8)
        {
            int profile = Slang.FindProfile(globalSession, profileName);
            if (profile == 0)
                return Result.Failure("the compiler has no spirv_1_6 profile.");

            Slang.CompilerOptionEntry* options = stackalloc Slang.CompilerOptionEntry[7];
            options[0] = CreateOption(Slang.Option.EmitSpirvDirectly, 1);
            options[1] = CreateOption(Slang.Option.VulkanUseEntryPointName, 1);
            options[2] = CreateOption(Slang.Option.MatrixLayoutRow, 1);
            options[3] = CreateOption(Slang.Option.DefaultImageFormatUnknown, 1);
            options[4] = CreateOption(Slang.Option.Optimization, (int)optimization);
            options[5] = CreateOption(Slang.Option.WarningsAsErrors, all);
            // The heap's image queries need capabilities past the bare profile, which the compiler adds per entry:
            // a warning on every entry that every GPU Magic runs on has no need of.
            options[6] = CreateOption(Slang.Option.DisableWarning, profileUpgrade);
            Slang.TargetDesc target = new()
            {
                StructureSize = (nuint)sizeof(Slang.TargetDesc),
                Format = Slang.Target.Spirv,
                Profile = profile,
                ForceGlslScalarBufferLayout = 1,
            };
            Slang.SessionDesc desc = new()
            {
                StructureSize = (nuint)sizeof(Slang.SessionDesc),
                Targets = &target,
                TargetCount = 1,
                DefaultMatrixLayoutMode = Slang.Target.MatrixLayoutRowMajor,
                CompilerOptionEntries = options,
                CompilerOptionEntryCount = 7,
            };
            result = Slang.CreateSession(globalSession, &desc, &session);
            if (result < 0 || session == null)
                return Result.Failure($"the compiler gave no session: {result:X}.");
        }

        return Result.Success((nint)session);
    }

    private static Slang.CompilerOptionEntry CreateOption(int name, int value) =>
        new()
        {
            Name = name,
            Value = new Slang.CompilerOptionValue { Kind = Slang.Target.OptionKindInt, IntValue0 = value },
        };

    private static unsafe Slang.CompilerOptionEntry CreateOption(int name, byte* value) =>
        new()
        {
            Name = name,
            Value = new Slang.CompilerOptionValue { Kind = Slang.Target.OptionKindString, StringValue0 = value },
        };

    /// <summary>
    /// Releases the session at <paramref name="optimization"/>, so that the next compile at that level makes a new
    /// one.
    /// </summary>
    private unsafe void Drop(ShaderOptimization optimization)
    {
        if (_sessions.Remove(optimization, out LoadedSession? dropped))
            Slang.Release((void*)dropped.Handle);
    }
}
