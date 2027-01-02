using System.Collections.Immutable;
using Magic.Graphics.Shaders;
using Magic.Utils;

namespace Magic.SlangShaderCompiler;

// What reflecting a struct found: its fields, or the integer constant asked of it, null when it declares none.
// It is cached like a compiled shader, so a run whose shaders are all cached never starts the compiler. The cache
// names its folder after this type, so a new name makes each cached reflection unused.
internal readonly record struct Reflection(ImmutableArray<ShaderField> Fields, long? Constant)
{
    // Reads with read the type typeName in the module at
    // typePath, loaded into the worker's session at optimization, or why not.
    // read gets the module's layout and the type, which both stay alive with the worker's session.
    public static unsafe Result<Reflection> Read(
        SlangWorker worker,
        ShaderOptimization optimization,
        ImmutableArray<SlangModule> modules,
        string typePath,
        string typeName,
        Func<nint, nint, Reflection> read
    )
    {
        Result<LoadedSession> loaded = worker.LoadModules(optimization, modules);
        if (!loaded.Ok)
            return Result.Failure(loaded.Error);

        void* diagnostics = null;
        void* layout = Slang.GetLayout((void*)loaded.Value.Modules[typePath].Module, 0, &diagnostics);
        string messages = Slang.TakeDiagnostics(ref diagnostics);
        if (layout == null)
            return Result.Failure($"{typePath} has no layout to reflect:\n{messages}");

        void* type;
        fixed (byte* named = CString.ToBytes(typeName))
        {
            type = Slang.spReflection_FindTypeByName(layout, named);
        }

        if (type == null)
            return Result.Failure($"{typePath} declares no type {typeName}.");

        return Result.Success(read((nint)layout, (nint)type));
    }

    // Reads the fields of the struct type in layout, as a buffer lays them out.
    // Each field has its name, offset and size, and a struct field also has the name of its type.
    public static unsafe Reflection ReadFields(nint layout, nint type)
    {
        // Slang's SlangTypeKind of a struct, and its SlangParameterCategory of a field's bytes.
        const int Struct = 1;
        const int Uniform = 8;
        void* typeLayout = Slang.spReflection_GetTypeLayout((void*)layout, (void*)type, 0);
        uint count = Slang.spReflectionTypeLayout_GetFieldCount(typeLayout);
        ImmutableArray<ShaderField>.Builder fields = ImmutableArray.CreateBuilder<ShaderField>((int)count);
        for (uint i = 0; i < count; i++)
        {
            void* field = Slang.spReflectionTypeLayout_GetFieldByIndex(typeLayout, i);
            void* fieldLayout = Slang.spReflectionVariableLayout_GetTypeLayout(field);
            void* fieldType = Slang.spReflectionTypeLayout_GetType(fieldLayout);
            void* variable = Slang.spReflectionVariableLayout_GetVariable(field);
            fields.Add(
                new ShaderField(
                    CString.Read(Slang.spReflectionVariable_GetName(variable)),
                    (uint)Slang.spReflectionVariableLayout_GetOffset(field, Uniform),
                    (uint)Slang.spReflectionTypeLayout_GetSize(fieldLayout, Uniform),
                    Slang.spReflectionType_GetKind(fieldType) == Struct
                        ? CString.Read(Slang.spReflectionType_GetName(fieldType))
                        : string.Empty
                )
            );
        }

        return new Reflection(fields.MoveToImmutable(), null);
    }

    // Reads the integer constant name that the struct type declares; null when
    // it declares none.
    // The constant is a static const whose initializer is a literal.
    public static unsafe Reflection ReadConstant(nint layout, nint type, string name)
    {
        void* variable;
        fixed (byte* named = CString.ToBytes(name))
        {
            variable = Slang.spReflection_FindVarByNameInType((void*)layout, (void*)type, named);
        }

        long value;

        return new Reflection(
            [],
            variable != null && Slang.spReflectionVariable_GetDefaultValueInt(variable, &value) >= 0 ? value : null
        );
    }

    // Reads whether the struct type implements the interface contract, as a
    // constant of 1 or 0.
    // It is 0 when the layout has no such interface.
    public static unsafe Reflection ReadConforms(nint layout, nint type, string contract)
    {
        void* super;
        fixed (byte* named = CString.ToBytes(contract))
        {
            super = Slang.spReflection_FindTypeByName((void*)layout, named);
        }

        return new Reflection(
            [],
            super != null && Slang.spReflection_isSubType((void*)layout, (void*)type, super) ? 1 : 0
        );
    }
}
