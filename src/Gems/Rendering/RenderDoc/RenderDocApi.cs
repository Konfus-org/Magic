using System.Runtime.InteropServices;
using Magic.Utils;

namespace Magic.RenderDoc;

/// <summary>
/// The RenderDoc in-application API of a RenderDoc that started Magic: it captures the next frames that the
/// application presents, and gives the path of each capture file that it wrote.
/// </summary>
/// <remarks>
/// It finds a RenderDoc that is loaded already and never loads one. The binding follows <c>renderdoc_app.h</c>
/// (https://github.com/baldurk/renderdoc/blob/v1.x/renderdoc/api/app/renderdoc_app.h), written by hand because no
/// generator makes it: each call is a slot of the struct <c>RENDERDOC_API_1_1_2</c>, an array of function pointers.
/// </remarks>
internal sealed unsafe partial class RenderDocApi
{
    /// <summary>
    /// <c>eRENDERDOC_API_Version_1_1_2</c>, the oldest version that has every call used here.
    /// </summary>
    private const int ApiVersion = 10102;

    private const int SetCaptureFilePathTemplateSlot = 11;

    private const int GetNumCapturesSlot = 13;

    private const int GetCaptureSlot = 14;

    private const int TriggerMultiFrameCaptureSlot = 22;

    private readonly void** _api;

    private RenderDocApi(void** api) => _api = api;

    /// <summary>
    /// How many capture files RenderDoc has written in this run.
    /// </summary>
    public int CaptureCount => (int)((delegate* unmanaged[Cdecl]<uint>)_api[GetNumCapturesSlot])();

    /// <summary>
    /// The API of the RenderDoc that started Magic, or null when none did.
    /// </summary>
    /// <remarks>
    /// Only Windows is searched: <c>GetModuleHandle</c> finds <c>renderdoc.dll</c> only when RenderDoc loaded it.
    /// </remarks>
    public static RenderDocApi? Find()
    {
        if (!OperatingSystem.IsWindows())
            return null;

        nint library = GetModuleHandleW("renderdoc");
        if (library == 0 || !NativeLibrary.TryGetExport(library, "RENDERDOC_GetAPI", out nint getApi))
            return null;

        void** api = null;
        int found = ((delegate* unmanaged[Cdecl]<int, void***, int>)getApi)(ApiVersion, &api);

        return found == 1 ? new RenderDocApi(api) : null;
    }

    /// <summary>
    /// Captures the next <paramref name="frames"/> frames that the application presents, into a file whose name starts
    /// with <paramref name="pathTemplate"/>. RenderDoc adds the frame number and <c>.rdc</c>.
    /// </summary>
    /// <remarks>
    /// RenderDoc starts and ends the capture at the presents itself, so it holds whole frames from any thread.
    /// </remarks>
    public void Capture(string pathTemplate, int frames)
    {
        // RenderDoc copies the template, so the bytes need to last only for the call.
        fixed (byte* template = CString.ToBytes(pathTemplate))
            ((delegate* unmanaged[Cdecl]<byte*, void>)_api[SetCaptureFilePathTemplateSlot])(template);
        ((delegate* unmanaged[Cdecl]<uint, void>)_api[TriggerMultiFrameCaptureSlot])((uint)frames);
    }

    /// <summary>
    /// The path of the capture file at <paramref name="index"/>, from 0 for the first that RenderDoc wrote in this run.
    /// </summary>
    public Result<string> GetCapture(int index)
    {
        // A first call gets the length of the path, a second the path itself.
        var getCapture = (delegate* unmanaged[Cdecl]<uint, byte*, uint*, ulong*, uint>)_api[GetCaptureSlot];
        uint length = 0;
        if (getCapture((uint)index, null, &length, null) == 0)
            return Result.Failure($"RenderDoc reports no capture file {index}.");

        byte[] path = new byte[length + 1];
        fixed (byte* bytes = path)
        {
            getCapture((uint)index, bytes, null, null);

            return Result.Success(CString.Read(bytes));
        }
    }

    [LibraryImport("kernel32", StringMarshalling = StringMarshalling.Utf16)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial nint GetModuleHandleW(string moduleName);
}
