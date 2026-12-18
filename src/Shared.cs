using System;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;

namespace DavToMp4
{
    static class AppInfo
    {
        public const string Name = "Conversor DAV para MP4";
        public const string Version = "1.0.0";
        public const string ExeName = "DavToMp4.exe";
        public const string MenuText = "Converter para MP4";
        public const string MenuKey = @"Software\Classes\SystemFileAssociations\.dav\shell\DavToMp4";
        public const string UninstallKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\DavToMp4";

        public static string InstallDir
        {
            get
            {
                return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", Name);
            }
        }
    }

    static class Theme
    {
        public static readonly Color Accent = Color.FromArgb(0, 51, 153);
        public static readonly Color Text = Color.FromArgb(30, 30, 30);
        public static readonly Color SubText = Color.FromArgb(96, 96, 96);
        public static readonly Color Footer = Color.FromArgb(240, 240, 240);
        public static readonly Color FooterLine = Color.FromArgb(223, 223, 223);
        public static readonly Color Link = Color.FromArgb(0, 102, 204);

        public static Font UiFont(float size, FontStyle style)
        {
            return new Font("Segoe UI", size, style, GraphicsUnit.Point);
        }

        public static float DpiScale()
        {
            using (var g = Graphics.FromHwnd(IntPtr.Zero)) return g.DpiX / 96f;
        }
    }

    static class NativeMethods
    {
        [DllImport("user32.dll")]
        public static extern bool SetProcessDPIAware();

        [DllImport("shell32.dll")]
        public static extern void SHChangeNotify(int wEventId, uint uFlags, IntPtr dwItem1, IntPtr dwItem2);

        [DllImport("ntdll.dll")]
        public static extern int NtSuspendProcess(IntPtr processHandle);

        [DllImport("ntdll.dll")]
        public static extern int NtResumeProcess(IntPtr processHandle);

        [StructLayout(LayoutKind.Sequential)]
        public struct FLASHWINFO
        {
            public uint cbSize;
            public IntPtr hwnd;
            public uint dwFlags;
            public uint uCount;
            public uint dwTimeout;
        }

        [DllImport("user32.dll")]
        public static extern bool FlashWindowEx(ref FLASHWINFO pwfi);

        public static void Flash(IntPtr hwnd)
        {
            var fi = new FLASHWINFO();
            fi.cbSize = (uint)Marshal.SizeOf(fi);
            fi.hwnd = hwnd;
            fi.dwFlags = 3 | 12; // FLASHW_ALL | FLASHW_TIMERNOFG
            try { FlashWindowEx(ref fi); } catch { }
        }

        public static void RefreshShell()
        {
            try { SHChangeNotify(0x08000000, 0, IntPtr.Zero, IntPtr.Zero); } catch { }
        }
    }
}
