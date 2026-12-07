using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace TaskPlanner.App.Ui
{
    /// <summary>Dark title bar to match the Dark theme (Windows 11). Cosmetic only; failures are ignored.</summary>
    internal static class WindowChrome
    {
        private const int DwmwaUseImmersiveDarkMode = 20;

        public static void Apply(Window window, bool dark)
        {
            try
            {
                var handle = new WindowInteropHelper(window).Handle;
                if (handle == IntPtr.Zero)
                {
                    return;
                }

                var value = dark ? 1 : 0;
                DwmSetWindowAttribute(handle, DwmwaUseImmersiveDarkMode, ref value, sizeof(int));
            }
            catch (Exception)
            {
            }
        }

        [DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);
    }
}
