using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace LuminosaGraphNodeInspector.Theme;

internal static class WindowTheme
{
    private const int DwmUseImmersiveDarkMode = 20;
    private const int DwmUseImmersiveDarkModeBefore20H1 = 19;

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(
        IntPtr hwnd, int attribute, ref int value, int size);

    internal static void Apply(Window window, ThemeMode mode)
    {
        try
        {
            var handle = new WindowInteropHelper(window).Handle;
            if (handle == IntPtr.Zero) return;

            var dark = mode == ThemeMode.Dark ? 1 : 0;
            var hr = DwmSetWindowAttribute(handle, DwmUseImmersiveDarkMode, ref dark, sizeof(int));
            if (hr != 0)
            {
                DwmSetWindowAttribute(handle, DwmUseImmersiveDarkModeBefore20H1, ref dark, sizeof(int));
            }
        }
        catch
        {
            // DWM is best-effort: unsupported Windows builds keep the system frame.
        }
    }
}
