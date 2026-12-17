using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Park.App.Interop;

internal static partial class ReadingDisplayRequest
{
    [StructLayout(LayoutKind.Sequential)]
    private struct DetailedReason
    {
        internal nint Module;
        internal uint Id, Count;
        internal nint Arguments;
    }

    [StructLayout(LayoutKind.Explicit)]
    private struct Reason
    {
        [FieldOffset(0)] internal nint Text;
        [FieldOffset(0)] internal DetailedReason Details;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ReasonContext
    {
        internal uint Version, Flags;
        internal Reason Reason;
    }

    [LibraryImport("kernel32.dll", SetLastError = true)]
    private static partial SafeFileHandle PowerCreateRequest(ref ReasonContext context);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool PowerSetRequest(SafeFileHandle request, int type);

    internal static SafeFileHandle? Acquire(string reason)
    {
        nint text = Marshal.StringToCoTaskMemUni(reason);
        try
        {
            var context = new ReasonContext { Flags = 1, Reason = new Reason { Text = text } };
            var handle = PowerCreateRequest(ref context);
            if (!handle.IsInvalid && PowerSetRequest(handle, 0)) return handle;
            handle.Dispose();
            return null;
        }
        finally { Marshal.FreeCoTaskMem(text); }
    }
}
