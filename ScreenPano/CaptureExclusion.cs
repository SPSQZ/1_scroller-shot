using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace ScreenPano;

internal static class CaptureExclusion
{
    private const uint ExcludeFromCapture = 0x00000011;

    public static void Apply(Window window)
    {
        var handle = new WindowInteropHelper(window).Handle;
        if (!SetWindowDisplayAffinity(handle, ExcludeFromCapture))
        {
            throw new Win32Exception(Marshal.GetLastWin32Error(),
                "Windows could not exclude the ScreenPano overlay from screen capture.");
        }
    }

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowDisplayAffinity(IntPtr window, uint affinity);
}
