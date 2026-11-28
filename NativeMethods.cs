using System;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace Veloce
{
    public static class NativeMethods
    {
        private const int DWMWA_USE_IMMERSIVE_DARK_MODE_BEFORE_20H1 = 19;
        private const int DWMWA_USE_IMMERSIVE_DARK_MODE = 20;
        private const int DWMWA_SYSTEMBACKDROP_TYPE = 38;
        private const int DWMSBT_MAINWINDOW_MICA = 2;

        [DllImport("dwmapi.dll", PreserveSig = true)]
        private static extern int DwmSetWindowAttribute(
            IntPtr hwnd,
            int attr,
            ref int attrValue,
            int attrSize);

        // Applies a dark or light title bar and enables the Windows 11 Mica backdrop safely
        public static void ApplyWindowTheme(IntPtr handle, bool useDarkTitleBar)
        {
            if (handle == IntPtr.Zero)
            {
                return;
            }

            try
            {
                int darkValue = useDarkTitleBar ? 1 : 0;
                int hr = DwmSetWindowAttribute(
                    handle,
                    DWMWA_USE_IMMERSIVE_DARK_MODE,
                    ref darkValue,
                    sizeof(int));

                if (hr != 0)
                {
                    DwmSetWindowAttribute(
                        handle,
                        DWMWA_USE_IMMERSIVE_DARK_MODE_BEFORE_20H1,
                        ref darkValue,
                        sizeof(int));
                }
            }
            catch
            {
                // Ignore silently on older Windows builds
            }

            try
            {
                int backdropValue = DWMSBT_MAINWINDOW_MICA;
                DwmSetWindowAttribute(
                    handle,
                    DWMWA_SYSTEMBACKDROP_TYPE,
                    ref backdropValue,
                    sizeof(int));
            }
            catch
            {
                // Ignore silently on Windows 10 where Mica is not supported
            }
        }

        // Detects whether Windows itself is currently set to Dark mode (used when Theme = "system")
        public static bool IsSystemInDarkMode()
        {
            try
            {
                using (RegistryKey key = Registry.CurrentUser.OpenSubKey(
                    @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize"))
                {
                    if (key != null)
                    {
                        object val = key.GetValue("AppsUseLightTheme");
                        if (val != null)
                        {
                            int light = Convert.ToInt32(val);
                            return light == 0;
                        }
                    }
                }
            }
            catch
            {
            }
            return true;
        }
    }
}
