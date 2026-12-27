using System.Runtime.InteropServices;
using System.Text;

namespace Magic.SlangShaderCompiler;

/// <summary>
/// The compiler's API, bound by hand: its C entry points, and its C++ interfaces called through their function tables.
/// </summary>
/// <remarks>
/// Each method is at the index that slang.h declares (docs/GEMS.md, SlangShaderCompiler). The indices and layouts are
/// those of the tag that the project builds. Check a new tag against them.
/// </remarks>
internal static unsafe partial class Slang
{
    private const string Library = "slang-compiler";

    // SLANG_API_VERSION.
    private const long ApiVersion = 0;

    // The variable that tells the compiler's allocator, mimalloc, how many milliseconds it waits to give freed memory
    // back to the system.
    private const string PurgeDelayVariable = "MIMALLOC_PURGE_DELAY";

    /// <summary>
    /// Makes the compiler's allocator give freed memory back at once, unless the user set the delay.
    /// </summary>
    /// <remarks>
    /// The allocator gives back memory that waited its delay only at a later allocation. After the pool stops its idle
    /// workers, nothing allocates, and their global sessions, about 1 GB, would stay committed for the whole run. The
    /// allocator reads the variable as the library loads, so it is set before the first call. The
    /// compiler's API has no call for it, so the variable of the process is the only way in.
    /// </remarks>
    static Slang()
    {
        if (Environment.GetEnvironmentVariable(PurgeDelayVariable) is null)
            Environment.SetEnvironmentVariable(PurgeDelayVariable, "0");
    }

    /// <summary>
    /// Creates the global session, or null; free it with <see cref="Release"/>.
    /// </summary>
    public static void* CreateGlobalSession()
    {
        void* session;
        int result = slang_createGlobalSession(ApiVersion, &session);

        return result >= 0 ? session : null;
    }

    public static void Release(void* unknown) => ((delegate* unmanaged<void*, uint>)GetVTable(unknown)[2])(unknown);

    public static int CreateSession(void* globalSession, SessionDesc* desc, void** outSession) =>
        ((delegate* unmanaged<void*, SessionDesc*, void**, int>)GetVTable(globalSession)[3])(
            globalSession,
            desc,
            outSession
        );

    public static int FindProfile(void* globalSession, byte* name) =>
        ((delegate* unmanaged<void*, byte*, int>)GetVTable(globalSession)[4])(globalSession, name);

    /// <summary>
    /// Loads the module, or null with <paramref name="outDiagnostics"/> saying why.
    /// </summary>
    public static void* LoadModuleFromSourceString(
        void* session,
        byte* moduleName,
        byte* path,
        byte* source,
        void** outDiagnostics
    ) =>
        ((delegate* unmanaged<void*, byte*, byte*, byte*, void**, void*>)GetVTable(session)[20])(
            session,
            moduleName,
            path,
            source,
            outDiagnostics
        );

    public static int CreateCompositeComponentType(
        void* session,
        void** componentTypes,
        long count,
        void** outComposite,
        void** outDiagnostics
    ) =>
        ((delegate* unmanaged<void*, void**, long, void**, void**, int>)GetVTable(session)[6])(
            session,
            componentTypes,
            count,
            outComposite,
            outDiagnostics
        );

    public static int FindEntryPointByName(void* module, byte* name, void** outEntryPoint) =>
        ((delegate* unmanaged<void*, byte*, void**, int>)GetVTable(module)[17])(module, name, outEntryPoint);

    public static void* GetLayout(void* componentType, long targetIndex, void** outDiagnostics) =>
        ((delegate* unmanaged<void*, long, void**, void*>)GetVTable(componentType)[4])(
            componentType,
            targetIndex,
            outDiagnostics
        );

    public static int GetEntryPointCode(
        void* componentType,
        long entryPointIndex,
        long targetIndex,
        void** outCode,
        void** outDiagnostics
    ) =>
        ((delegate* unmanaged<void*, long, long, void**, void**, int>)GetVTable(componentType)[6])(
            componentType,
            entryPointIndex,
            targetIndex,
            outCode,
            outDiagnostics
        );

    public static int Specialize(
        void* componentType,
        SpecializationArg* args,
        long count,
        void** outSpecialized,
        void** outDiagnostics
    ) =>
        ((delegate* unmanaged<void*, SpecializationArg*, long, void**, void**, int>)GetVTable(componentType)[9])(
            componentType,
            args,
            count,
            outSpecialized,
            outDiagnostics
        );

    public static int Link(void* componentType, void** outLinked, void** outDiagnostics) =>
        ((delegate* unmanaged<void*, void**, void**, int>)GetVTable(componentType)[10])(
            componentType,
            outLinked,
            outDiagnostics
        );

    public static void* GetBlobPointer(void* blob) => ((delegate* unmanaged<void*, void*>)GetVTable(blob)[3])(blob);

    public static nuint GetBlobSize(void* blob) => ((delegate* unmanaged<void*, nuint>)GetVTable(blob)[4])(blob);

    /// <summary>
    /// Takes the diagnostics' text, releases the blob and clears the pointer for the next call; empty when there are
    /// none.
    /// </summary>
    public static string TakeDiagnostics(ref void* diagnostics)
    {
        if (diagnostics == null)
            return string.Empty;

        string text = Encoding.UTF8.GetString((byte*)GetBlobPointer(diagnostics), (int)GetBlobSize(diagnostics));
        Release(diagnostics);
        diagnostics = null;

        return text.Trim();
    }

    [LibraryImport(Library)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    public static partial void* spReflection_FindTypeByName(void* programLayout, byte* name);

    // A struct's static const, read by name: what a shader declares for a renderer beyond its params.
    [LibraryImport(Library)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    public static partial void* spReflection_FindVarByNameInType(void* programLayout, void* type, byte* name);

    [LibraryImport(Library)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    public static partial int spReflectionVariable_GetDefaultValueInt(void* variable, long* value);

    // Whether a struct implements an interface: what a shader is for.
    [LibraryImport(Library)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    [return: MarshalAs(UnmanagedType.U1)]
    public static partial bool spReflection_isSubType(void* programLayout, void* subType, void* superType);

    [LibraryImport(Library)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    public static partial void* spReflection_getEntryPointByIndex(void* programLayout, ulong index);

    // The type layout reflection that a buffer's fields are read from.
    [LibraryImport(Library)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    public static partial void* spReflection_GetTypeLayout(void* programLayout, void* type, int rules);

    [LibraryImport(Library)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    public static partial uint spReflectionTypeLayout_GetFieldCount(void* typeLayout);

    [LibraryImport(Library)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    public static partial void* spReflectionTypeLayout_GetFieldByIndex(void* typeLayout, uint index);

    [LibraryImport(Library)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    public static partial nuint spReflectionTypeLayout_GetSize(void* typeLayout, int category);

    [LibraryImport(Library)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    public static partial void* spReflectionTypeLayout_GetType(void* typeLayout);

    [LibraryImport(Library)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    public static partial int spReflectionType_GetKind(void* type);

    [LibraryImport(Library)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    public static partial byte* spReflectionType_GetName(void* type);

    [LibraryImport(Library)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    public static partial nuint spReflectionVariableLayout_GetOffset(void* variableLayout, int category);

    [LibraryImport(Library)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    public static partial void* spReflectionVariableLayout_GetVariable(void* variableLayout);

    [LibraryImport(Library)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    public static partial void* spReflectionVariableLayout_GetTypeLayout(void* variableLayout);

    [LibraryImport(Library)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    public static partial byte* spReflectionVariable_GetName(void* variable);

    [LibraryImport(Library)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    public static partial void spReflectionEntryPoint_getComputeThreadGroupSize(
        void* entryPoint,
        ulong axisCount,
        ulong* outSizeAlongAxis
    );

    [LibraryImport(Library)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static partial int slang_createGlobalSession(long apiVersion, void** outGlobalSession);

    private static void** GetVTable(void* unknown) => *(void***)unknown;

    /// <summary>
    /// slang::SessionDesc, laid out as the C++ compiler lays it out on a 64-bit platform.
    /// </summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct SessionDesc
    {
        public nuint StructureSize;
        public TargetDesc* Targets;
        public long TargetCount;
        public uint Flags;
        public int DefaultMatrixLayoutMode;
        public byte** SearchPaths;
        public long SearchPathCount;
        public void* PreprocessorMacros;
        public long PreprocessorMacroCount;
        public void* FileSystem;
        public byte EnableEffectAnnotations;
        public byte AllowGlslSyntax;
        public CompilerOptionEntry* CompilerOptionEntries;
        public uint CompilerOptionEntryCount;
        public byte SkipSpirvValidation;
    }

    /// <summary>
    /// slang::TargetDesc.
    /// </summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct TargetDesc
    {
        public nuint StructureSize;
        public int Format;
        public int Profile;
        public uint Flags;
        public int FloatingPointMode;
        public int LineDirectiveMode;
        public byte ForceGlslScalarBufferLayout;
        public CompilerOptionEntry* CompilerOptionEntries;
        public uint CompilerOptionEntryCount;
    }

    /// <summary>
    /// slang::CompilerOptionEntry: an option by its number, with its value, which the value's pointers align to 8.
    /// </summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct CompilerOptionEntry
    {
        public int Name;
        public CompilerOptionValue Value;
    }

    /// <summary>
    /// slang::CompilerOptionValue: an integer or a string, as its kind says.
    /// </summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct CompilerOptionValue
    {
        public int Kind;
        public int IntValue0;
        public int IntValue1;
        public byte* StringValue0;
        public byte* StringValue1;
    }

    /// <summary>
    /// slang::SpecializationArg of kind Type.
    /// </summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct SpecializationArg
    {
        public int Kind;
        public void* Type;
    }

    /// <summary>
    /// The compiler options the gem sets, by slang::CompilerOptionName's numbers.
    /// </summary>
    public static class Option
    {
        public const int MatrixLayoutRow = 9;
        public const int WarningsAsErrors = 19;
        public const int DisableWarning = 22;
        public const int DefaultImageFormatUnknown = 40;
        public const int Optimization = 46;
        public const int VulkanUseEntryPointName = 52;
        public const int EmitSpirvDirectly = 58;
    }

    /// <summary>
    /// SlangCompileTarget and the other numbers the session is told.
    /// </summary>
    public static class Target
    {
        public const int Spirv = 6;
        public const int MatrixLayoutRowMajor = 1;
        public const int OptionKindInt = 0;
        public const int OptionKindString = 1;
        public const int SpecializationKindType = 1;
    }
}
