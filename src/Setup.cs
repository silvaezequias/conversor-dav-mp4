using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

[assembly: AssemblyTitle("Instalador do Conversor DAV para MP4")]
[assembly: AssemblyDescription("Instalador do Conversor DAV para MP4")]
[assembly: AssemblyProduct("Conversor DAV para MP4")]
[assembly: AssemblyVersion("1.0.0.0")]
[assembly: AssemblyFileVersion("1.0.0.0")]

namespace DavToMp4
{
    static class Program
    {
        [STAThread]
        static int Main(string[] args)
        {
            try { NativeMethods.SetProcessDPIAware(); } catch { }

            // Instalação silenciosa: Instalador.exe /S
            if (args.Any(a => a.Equals("/S", StringComparison.OrdinalIgnoreCase) || a.Equals("/silencioso", StringComparison.OrdinalIgnoreCase)))
            {
                try { Installer.Install(null); return 0; }
                catch { return 1; }
            }

            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.Run(new SetupForm());
            return 0;
        }
    }

    static class Installer
    {
        public static bool IsInstalled()
        {
            using (var k = Registry.CurrentUser.OpenSubKey(AppInfo.UninstallKey))
                return k != null && File.Exists(Path.Combine(AppInfo.InstallDir, AppInfo.ExeName));
        }

        public static void Install(Action<double, string> report)
        {
            if (report == null) report = (f, s) => { };
            if (!Environment.Is64BitOperatingSystem)
                throw new Exception("Este programa precisa do Windows 64 bits.");

            string dir = AppInfo.InstallDir;
            Directory.CreateDirectory(dir);
            string exe = Path.Combine(dir, AppInfo.ExeName);
            var asm = Assembly.GetExecutingAssembly();

            report(0.02, "Copiando o programa...");
            try
            {
                using (var res = asm.GetManifestResourceStream("DavToMp4.exe"))
                using (var outp = File.Create(exe))
                    res.CopyTo(outp);
            }
            catch (IOException)
            {
                throw new Exception("O conversor está aberto agora. Feche a janela de conversão e tente de novo.");
            }

            report(0.05, "Extraindo o motor de conversão (ffmpeg)...");
            string ff = Path.Combine(dir, "ffmpeg.exe");
            string tmp = ff + ".novo";
            using (var res = asm.GetManifestResourceStream("ffmpeg.exe.gz"))
            using (var gz = new GZipStream(res, CompressionMode.Decompress))
            using (var outp = File.Create(tmp))
            {
                var buf = new byte[1 << 20];
                int n, tick = 0;
                while ((n = gz.Read(buf, 0, buf.Length)) > 0)
                {
                    outp.Write(buf, 0, n);
                    if (++tick % 4 == 0) report(0.05 + 0.9 * res.Position / res.Length, "Extraindo o motor de conversão (ffmpeg)...");
                }
            }
            try
            {
                if (File.Exists(ff)) File.Delete(ff);
                File.Move(tmp, ff);
            }
            catch (IOException)
            {
                try { File.Delete(tmp); } catch { }
                throw new Exception("Uma conversão está em andamento. Espere terminar ou feche a janela de conversão e tente de novo.");
            }

            report(0.96, "Adicionando ao menu do botão direito...");
            using (var k = Registry.CurrentUser.CreateSubKey(AppInfo.MenuKey))
            {
                k.SetValue("MUIVerb", AppInfo.MenuText);
                k.SetValue("Icon", exe + ",0");
            }
            using (var k = Registry.CurrentUser.CreateSubKey(AppInfo.MenuKey + @"\command"))
                k.SetValue("", "\"" + exe + "\" \"%1\"");

            long sizeKb = (new FileInfo(exe).Length + new FileInfo(ff).Length) / 1024;
            using (var k = Registry.CurrentUser.CreateSubKey(AppInfo.UninstallKey))
            {
                k.SetValue("DisplayName", AppInfo.Name);
                k.SetValue("DisplayVersion", AppInfo.Version);
                k.SetValue("DisplayIcon", exe + ",0");
                k.SetValue("InstallLocation", dir);
                k.SetValue("UninstallString", "\"" + exe + "\" --uninstall");
                k.SetValue("QuietUninstallString", "\"" + exe + "\" --uninstall --quiet");
                k.SetValue("EstimatedSize", (int)sizeKb, RegistryValueKind.DWord);
                k.SetValue("InstallDate", DateTime.Now.ToString("yyyyMMdd"));
                k.SetValue("NoModify", 1, RegistryValueKind.DWord);
                k.SetValue("NoRepair", 1, RegistryValueKind.DWord);
            }

            NativeMethods.RefreshShell();
            report(1, "Concluído");
        }
    }

    class SetupForm : Form
    {
        readonly float scale;
        Label lblBody, lblStatus;
        FlatProgress bar;
        Panel footer;
        FlatButton btnInstall, btnCancel, btnDone;
        Image logo;
        bool busy;

        int S(double v) { return (int)Math.Round(v * scale); }

        public SetupForm()
        {
            scale = Theme.DpiScale();
            AutoScaleMode = AutoScaleMode.None;
            Font = Theme.UiFont(9f, FontStyle.Regular);
            Text = "Instalar - " + AppInfo.Name;
            FormBorderStyle = FormBorderStyle.FixedSingle;
            MaximizeBox = false;
            StartPosition = FormStartPosition.CenterScreen;
            BackColor = Color.White;
            ClientSize = new Size(S(500), S(318));
            try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }
            try { logo = Image.FromStream(Assembly.GetExecutingAssembly().GetManifestResourceStream("icon.png")); } catch { }

            var title = new Label();
            title.Text = AppInfo.Name;
            title.Font = Theme.UiFont(16f, FontStyle.Bold);
            title.ForeColor = Theme.Accent;
            title.Location = new Point(S(92), S(22));
            title.Size = new Size(S(390), S(32));
            Controls.Add(title);

            var ver = new Label();
            ver.Text = "Versão " + AppInfo.Version;
            ver.ForeColor = Theme.SubText;
            ver.Location = new Point(S(94), S(54));
            ver.Size = new Size(S(380), S(20));
            Controls.Add(ver);

            lblBody = new Label();
            lblBody.Location = new Point(S(24), S(100));
            lblBody.Size = new Size(S(452), S(100));
            lblBody.ForeColor = Theme.Text;
            lblBody.Text =
                "Este programa adiciona a opção \"" + AppInfo.MenuText + "\" ao clicar com o botão direito " +
                "em arquivos .dav (gravações de DVR e câmeras de segurança).\r\n\r\n" +
                "O vídeo convertido é salvo na mesma pasta do arquivo original. " +
                "Não precisa de permissão de administrador: instala só para este usuário do Windows." +
                (Installer.IsInstalled() ? "\r\n\r\nJá existe uma versão instalada, ela será atualizada." : "");
            Controls.Add(lblBody);

            lblStatus = new Label();
            lblStatus.Location = new Point(S(24), S(208));
            lblStatus.Size = new Size(S(452), S(20));
            lblStatus.ForeColor = Theme.SubText;
            Controls.Add(lblStatus);

            bar = new FlatProgress();
            bar.Location = new Point(S(24), S(232));
            bar.Size = new Size(S(452), S(6));
            bar.Maximum = 1000;
            bar.Visible = false;
            Controls.Add(bar);

            footer = new Panel();
            footer.Dock = DockStyle.Bottom;
            footer.Height = S(54);
            footer.Width = ClientSize.Width;
            footer.BackColor = Theme.Footer;
            footer.Paint += (s, e) =>
            {
                using (var pen = new Pen(Theme.FooterLine)) e.Graphics.DrawLine(pen, 0, 0, footer.Width, 0);
            };
            Controls.Add(footer);

            btnInstall = MakeButton(Installer.IsInstalled() ? "Atualizar" : "Instalar", 1);
            btnCancel = MakeButton("Cancelar", 0);
            btnDone = MakeButton("Concluir", 0);
            btnDone.Visible = false;
            btnInstall.Primary = btnDone.Primary = true;
            btnInstall.Click += (s, e) => StartInstall();
            btnCancel.Click += (s, e) => Close();
            btnDone.Click += (s, e) => Close();
            AcceptButton = btnInstall;
        }

        FlatButton MakeButton(string text, int slot)
        {
            var b = new FlatButton();
            b.Text = text;
            b.Size = new Size(S(96), S(28));
            b.Location = new Point(footer.Width - S(14) - (slot + 1) * b.Width - slot * S(8), (footer.Height - b.Height) / 2);
            footer.Controls.Add(b);
            return b;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            if (logo != null)
            {
                e.Graphics.InterpolationMode = InterpolationMode.HighQualityBicubic;
                e.Graphics.DrawImage(logo, new Rectangle(S(24), S(20), S(56), S(56)));
            }
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (busy) { e.Cancel = true; return; }
            base.OnFormClosing(e);
        }

        void StartInstall()
        {
            busy = true;
            btnInstall.Enabled = btnCancel.Enabled = false;
            bar.Visible = true;
            var t = new Thread(() =>
            {
                Exception error = null;
                try
                {
                    Installer.Install((f, msg) => BeginInvoke((Action)(() =>
                    {
                        bar.Value = Math.Max(0, Math.Min(1000, (int)(f * 1000)));
                        lblStatus.Text = msg;
                    })));
                }
                catch (Exception ex) { error = ex; }
                BeginInvoke((Action)(() => Finished(error)));
            });
            t.IsBackground = true;
            t.Start();
        }

        void Finished(Exception error)
        {
            busy = false;
            if (error != null)
            {
                bar.Visible = false;
                lblStatus.Text = "";
                btnInstall.Enabled = btnCancel.Enabled = true;
                btnInstall.Text = "Tentar de novo";
                MessageBox.Show(this, error.Message, "Não foi possível instalar", MessageBoxButtons.OK, MessageBoxIcon.Error);
                return;
            }

            bool win11 = Environment.OSVersion.Version.Build >= 22000;
            lblBody.Text =
                "Pronto! Para converter, clique com o botão direito em um arquivo .dav " +
                "e escolha \"" + AppInfo.MenuText + "\"." +
                (win11 ? "\r\n\r\nNo Windows 11, a opção fica em \"Mostrar mais opções\"." : "") +
                "\r\n\r\nPara remover, vá em Configurações > Aplicativos > " + AppInfo.Name + ".";
            lblStatus.Text = "Instalação concluída.";
            bar.Value = 1000;
            btnInstall.Visible = btnCancel.Visible = false;
            btnDone.Visible = true;
            AcceptButton = btnDone;
            btnDone.Focus();
        }
    }
}
