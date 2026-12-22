using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace DavToMp4
{
    static class AppInfo
    {
        public const string Name = "Conversor DAV para MP4";
        public const string Version = "1.0.1";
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
        // Identidade da Magistral Prime: so preto, branco e cinzas neutros.
        public static readonly Color Accent = Color.Black;
        public static readonly Color AccentHover = Color.FromArgb(51, 51, 51);
        public static readonly Color Text = Color.Black;
        public static readonly Color SubText = Color.FromArgb(94, 94, 94);
        public static readonly Color Fill = Color.FromArgb(243, 243, 243);
        public static readonly Color FillHover = Color.FromArgb(230, 230, 230);
        public static readonly Color Footer = Color.White;
        public static readonly Color FooterLine = Color.FromArgb(226, 226, 226);
        public static readonly Color Link = Color.Black;

        public static Font UiFont(float size, FontStyle style)
        {
            return new Font("Segoe UI", size, style, GraphicsUnit.Point);
        }

        public static float DpiScale()
        {
            using (var g = Graphics.FromHwnd(IntPtr.Zero)) return g.DpiX / 96f;
        }
    }

    // Botao do padrao visual: preto (principal) ou cinza, cantos arredondados, sem borda.
    class FlatButton : Button
    {
        public bool Primary;
        bool hover;

        public FlatButton()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        }

        protected override void OnMouseEnter(EventArgs e) { hover = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { hover = false; Invalidate(); base.OnMouseLeave(e); }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(Parent != null ? Parent.BackColor : Color.White);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            bool strong = Primary && Enabled;
            float d = Height * 0.5f;
            using (var p = new GraphicsPath())
            {
                p.AddArc(0, 0, d, d, 180, 90); p.AddArc(Width - 1 - d, 0, d, d, 270, 90);
                p.AddArc(Width - 1 - d, Height - 1 - d, d, d, 0, 90); p.AddArc(0, Height - 1 - d, d, d, 90, 90);
                p.CloseFigure();
                using (var b = new SolidBrush(strong ? (hover ? Theme.AccentHover : Theme.Accent) : (hover && Enabled ? Theme.FillHover : Theme.Fill))) g.FillPath(b, p);
                if (Focused && ShowFocusCues) using (var pen = new Pen(strong ? Color.FromArgb(140, 140, 140) : Color.Black, 2f)) g.DrawPath(pen, p);
            }
            TextRenderer.DrawText(g, Text, Font, ClientRectangle, !Enabled ? Color.FromArgb(140, 140, 140) : strong ? Color.White : Theme.Text,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | (ShowKeyboardCues ? 0 : TextFormatFlags.HidePrefix));
        }
    }

    // Barra de progresso preta sobre cinza.
    class FlatProgress : Control
    {
        int current;
        public int Maximum = 100;
        public int Value { get { return current; } set { current = value; Invalidate(); } }

        public FlatProgress()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            e.Graphics.Clear(Theme.FillHover);
            using (var b = new SolidBrush(Theme.Accent)) e.Graphics.FillRectangle(b, 0, 0, (float)Width * current / Math.Max(1, Maximum), Height);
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
