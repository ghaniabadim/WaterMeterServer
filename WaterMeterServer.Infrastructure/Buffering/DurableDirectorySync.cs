using System.ComponentModel;
using System.Runtime.InteropServices;

namespace WaterMeterServer.Infrastructure.Buffering;

internal static class DurableDirectorySync
{
    private const int OpenReadOnly = 0;
    private const int OpenDirectory = 0x10000;
    private const int OpenCloseOnExec = 0x80000;

    public static void Flush(string directory)
    {
        if (!OperatingSystem.IsLinux()) return;

        var descriptor = Open(directory, OpenReadOnly | OpenDirectory | OpenCloseOnExec);
        if (descriptor < 0)
            throw CreateIOException("open", directory);

        try
        {
            if (Fsync(descriptor) != 0)
                throw CreateIOException("fsync", directory);
        }
        finally
        {
            _ = Close(descriptor);
        }
    }

    private static IOException CreateIOException(string operation, string directory) =>
        new($"Unable to {operation} telemetry spool directory '{directory}'.",
            new Win32Exception(Marshal.GetLastPInvokeError()));

    [DllImport("libc", EntryPoint = "open", SetLastError = true)]
    private static extern int Open([MarshalAs(UnmanagedType.LPUTF8Str)] string path, int flags);

    [DllImport("libc", EntryPoint = "fsync", SetLastError = true)]
    private static extern int Fsync(int descriptor);

    [DllImport("libc", EntryPoint = "close", SetLastError = true)]
    private static extern int Close(int descriptor);
}
