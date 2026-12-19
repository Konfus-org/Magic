using System.Collections.Immutable;
using Magic.Graphics.Shaders;
using Magic.Utils;

namespace Magic.SlangShaderCompiler;

/// <summary>
/// The program of one entry: the entry point with its module and the modules of its type arguments, which compiles to
/// SPIR-V.
/// </summary>
internal static class SlangProgram
{
    /// <summary>
    /// The most objects that one compile makes and releases: the entry point, the program, the specialised program,
    /// the linked program and the code.
    /// </summary>
    private const int MaxOwned = 5;

    /// <summary>
    /// Compiles one entry to SPIR-V in the worker's session at <paramref name="optimization"/>, and releases all but the
    /// session and its modules after.
    /// </summary>
    /// <remarks>
    /// It loads the modules into the session in dependency order, then finds, specialises and links the entry. It is
    /// pure over its inputs, apart from the worker it drives, which only this compile uses while it runs.
    /// </remarks>
    public static unsafe Result<CompiledShader> Compile(
        SlangWorker worker,
        ImmutableArray<SlangModule> modules,
        string entryPath,
        in ShaderEntry entry,
        List<(string Path, string Type)> typeArguments,
        ShaderOptimization optimization
    )
    {
        void** owned = stackalloc void*[MaxOwned];
        int ownedCount = 0;
        void* diagnostics = null;
        string messages;
        int result;
        try
        {
            Result<LoadedSession> loaded = worker.LoadModules(optimization, modules);
            if (!loaded.Ok)
                return Result.Failure(loaded.Error);

            void* session = (void*)loaded.Value.Handle;
            Dictionary<string, (string Source, nint Module)> loadedModules = loaded.Value.Modules;

            // The entry point, composed with its module and the type arguments' modules into one program, so a type
            // argument is found in the program's own layout. The type arguments' modules go in the order they loaded.
            void* module = (void*)loadedModules[entryPath].Module;
            void* entryPoint;
            fixed (byte* entryName = CString.ToBytes(entry.Name))
            {
                result = Slang.FindEntryPointByName(module, entryName, &entryPoint);
            }

            if (result < 0 || entryPoint == null)
                return Result.Failure($"the module has no entry point {entry.Name}; one has [shader(...)] on it.");

            owned[ownedCount++] = entryPoint;
            void** parts = stackalloc void*[2 + typeArguments.Count];
            int partCount = 2;
            parts[0] = module;
            parts[1] = entryPoint;
            foreach (SlangModule source in modules)
            {
                if (source.Path != entryPath && IsTypeArgumentOf(typeArguments, source.Path))
                    parts[partCount++] = (void*)loadedModules[source.Path].Module;
            }

            void* program;
            result = Slang.CreateCompositeComponentType(session, parts, partCount, &program, &diagnostics);
            messages = Slang.TakeDiagnostics(ref diagnostics);
            if (result < 0 || program == null)
                return Result.Failure($"the entry and its module do not compose:\n{messages}");

            owned[ownedCount++] = program;

            // The program's generic parameters bound to the named types, found through its own reflection, so a type
            // comes from any module loaded.
            if (typeArguments.Count > 0)
            {
                void* layout = Slang.GetLayout(program, 0, &diagnostics);
                messages = Slang.TakeDiagnostics(ref diagnostics);
                if (layout == null)
                    return Result.Failure($"the program has no layout to specialise from:\n{messages}");

                Slang.SpecializationArg* args = stackalloc Slang.SpecializationArg[typeArguments.Count];
                for (int i = 0; i < typeArguments.Count; i++)
                {
                    void* type;
                    fixed (byte* typeName = CString.ToBytes(typeArguments[i].Type))
                    {
                        type = Slang.spReflection_FindTypeByName(layout, typeName);
                    }

                    if (type == null)
                        return Result.Failure($"{typeArguments[i].Path} declares no type {typeArguments[i].Type}.");

                    args[i] = new Slang.SpecializationArg { Kind = Slang.Target.SpecializationKindType, Type = type };
                }

                void* specialized;
                result = Slang.Specialize(program, args, typeArguments.Count, &specialized, &diagnostics);
                messages = Slang.TakeDiagnostics(ref diagnostics);
                if (result < 0 || specialized == null)
                    return Result.Failure($"the entry does not specialise to those types:\n{messages}");

                owned[ownedCount++] = specialized;
                program = specialized;
            }

            // Linked, then turned into SPIR-V.
            void* linked;
            result = Slang.Link(program, &linked, &diagnostics);
            messages = Slang.TakeDiagnostics(ref diagnostics);
            if (result < 0 || linked == null)
                return Result.Failure($"the program does not link:\n{messages}");

            owned[ownedCount++] = linked;
            void* code;
            result = Slang.GetEntryPointCode(linked, 0, 0, &code, &diagnostics);
            messages = Slang.TakeDiagnostics(ref diagnostics);
            if (result < 0 || code == null)
                return Result.Failure($"the entry does not compile to SPIR-V:\n{messages}");

            owned[ownedCount++] = code;
            byte[] spirv = new ReadOnlySpan<byte>(Slang.GetBlobPointer(code), (int)Slang.GetBlobSize(code)).ToArray();

            // A compute entry's threads per group, from the layout of the linked program; zeros for another stage.
            ulong* sizes = stackalloc ulong[3] { 0, 0, 0 };
            if (entry.Stage == ShaderStage.Compute)
            {
                void* layout = Slang.GetLayout(linked, 0, &diagnostics);
                messages = Slang.TakeDiagnostics(ref diagnostics);
                void* layoutEntry = layout == null ? null : Slang.spReflection_getEntryPointByIndex(layout, 0);
                if (layoutEntry == null)
                    return Result.Failure(
                        $"the compute entry has no layout to read its threads per group from:\n{messages}"
                    );

                Slang.spReflectionEntryPoint_getComputeThreadGroupSize(layoutEntry, 3, sizes);
            }

            return Result.Success(
                new CompiledShader
                {
                    Spirv = spirv,
                    EntryPoint = entry.Name,
                    GroupSizeX = (uint)sizes[0],
                    GroupSizeY = (uint)sizes[1],
                    GroupSizeZ = (uint)sizes[2],
                }
            );
        }
        finally
        {
            for (int i = ownedCount - 1; i >= 0; i--)
            {
                Slang.Release(owned[i]);
            }
        }
    }

    /// <summary>
    /// Whether the module at <paramref name="path"/> declares one of <paramref name="typeArguments"/>.
    /// </summary>
    private static bool IsTypeArgumentOf(List<(string Path, string Type)> typeArguments, string path)
    {
        foreach ((string argumentPath, _) in typeArguments)
        {
            if (argumentPath == path)
                return true;
        }

        return false;
    }
}
