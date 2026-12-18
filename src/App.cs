using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

[assembly: AssemblyTitle("Conversor DAV para MP4")]
[assembly: AssemblyDescription("Conversor DAV para MP4")]
[assembly: AssemblyProduct("Conversor DAV para MP4")]
[assembly: AssemblyVersion("1.0.0.0")]
[assembly: AssemblyFileVersion("1.0.0.0")]

namespace DavToMp4
{
    static class Program
    {
        const string MutexName = @"Local\DavToMp4_Conversor_v1";
        public const string PipeName = "DavToMp4_Fila_v1";

        [STAThread]
        static int Main(string[] args)
        {
            try { NativeMethods.SetProcessDPIAware(); } catch { }
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);

            if (args.Length > 0 && args[0].Equals("--uninstall", StringComparison.OrdinalIgnoreCase))
                return Uninstaller.Run(args.Contains("--quiet")) ? 0 : 1;

            var files = new List<string>();
            foreach (var a in args)
            {
                if (a.StartsWith("--")) continue;
                try { files.Add(Path.GetFullPath(a)); } catch { }
            }

            if (files.Count == 0)
            {
                MessageBox.Show(
                    "Para converter, clique com o botão direito em um arquivo .dav no Explorador de Arquivos e escolha \"" + AppInfo.MenuText + "\".",
                    AppInfo.Name, MessageBoxButtons.OK, MessageBoxIcon.Information);
                return 0;
            }

            // Uma janela só: se já tem uma conversão aberta, manda os arquivos para a fila dela.
            for (int i = 0; i < 60; i++)
            {
                bool created;
                using (var mutex = new Mutex(true, MutexName, out created))
                {
                    if (created)
                    {
                        Application.Run(new ProgressForm(files));
                        mutex.ReleaseMutex();
                        return 0;
                    }
                }
                if (QueueServer.TrySend(files)) return 0;
                Thread.Sleep(150);
            }

            MessageBox.Show("Não foi possível iniciar a conversão. Tente novamente.", AppInfo.Name,
                MessageBoxButtons.OK, MessageBoxIcon.Error);
            return 1;
        }
    }

    // ---------------------------------------------------------------- fila entre processos

    static class QueueServer
    {
        public static void Start(ProgressForm form)
        {
            var t = new Thread(() => Loop(form));
            t.IsBackground = true;
            t.Start();
        }

        static void Loop(ProgressForm form)
        {
            while (true)
            {
                try
                {
                    using (var server = new NamedPipeServerStream(Program.PipeName, PipeDirection.InOut, 1, PipeTransmissionMode.Byte))
                    {
                        server.WaitForConnection();
                        var reader = new BinaryReader(server, Encoding.UTF8);
                        int n = reader.ReadInt32();
                        var list = new List<string>();
                        for (int i = 0; i < n && i < 10000; i++) list.Add(reader.ReadString());
                        bool ok = form.TryEnqueueFromOtherProcess(list);
                        server.WriteByte(ok ? (byte)1 : (byte)0);
                        server.Flush();
                        server.WaitForPipeDrain();
                    }
                }
                catch
                {
                    Thread.Sleep(100);
                }
            }
        }

        public static bool TrySend(List<string> files)
        {
            try
            {
                using (var client = new NamedPipeClientStream(".", Program.PipeName, PipeDirection.InOut))
                {
                    client.Connect(1500);
                    var w = new BinaryWriter(client, Encoding.UTF8);
                    w.Write(files.Count);
                    foreach (var f in files) w.Write(f);
                    w.Flush();
                    return client.ReadByte() == 1;
                }
            }
            catch
            {
                return false;
            }
        }
    }

    // ---------------------------------------------------------------- conversão (ffmpeg)

    enum JobState { Pending, Running, Done, Failed, Cancelled }

    class Job
    {
        public string Input;
        public long Size;
        public string Output;
        public string Error;
        public double Duration;
        public double Fraction;
        public JobState State;
    }

    class Converter
    {
        public static string FfmpegPath
        {
            get { return Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "ffmpeg.exe"); }
        }

        public Action<double, double> OnProgress;   // fração (0..1, ou -1 se desconhecida), velocidade (x)
        public Action<string> OnMode;
        public string Output;
        public string Error;
        public double Duration;

        readonly object sync = new object();
        Process proc;
        volatile bool cancelled;
        bool paused;

        public bool Cancelled { get { return cancelled; } }

        public void Pause()
        {
            lock (sync)
            {
                if (paused) return;
                paused = true;
                if (proc != null) try { NativeMethods.NtSuspendProcess(proc.Handle); } catch { }
            }
        }

        public void Resume()
        {
            lock (sync)
            {
                if (!paused) return;
                paused = false;
                if (proc != null) try { NativeMethods.NtResumeProcess(proc.Handle); } catch { }
            }
        }

        public void Cancel()
        {
            lock (sync)
            {
                cancelled = true;
                if (proc != null)
                {
                    try { if (paused) NativeMethods.NtResumeProcess(proc.Handle); } catch { }
                    try { proc.Kill(); } catch { }
                }
                paused = false;
            }
        }

        public bool Run(string input)
        {
            if (!File.Exists(FfmpegPath)) { Error = "O ffmpeg.exe não foi encontrado. Reinstale o programa."; return false; }
            if (!File.Exists(input)) { Error = "Arquivo não encontrado."; return false; }

            string info = Probe(input);
            if (!Regex.IsMatch(info, @"Stream #.*Video:"))
            {
                Error = "Este arquivo não tem um vídeo que o conversor consiga ler.\n\n" + LastLines(info, 6);
                return false;
            }
            double duration = ParseDuration(info);
            Duration = duration;
            bool isH264 = Regex.IsMatch(info, @"Video:\s*h264");

            Output = UniqueOutput(input);
            string part = Output + ".parcial";
            bool ok = false;

            if (isH264 && !cancelled)
            {
                if (OnMode != null) OnMode("Cópia rápida (sem perda de qualidade)");
                ok = Exec(input, part, "-c:v copy", duration);
            }
            if (!ok && !cancelled)
            {
                if (OnMode != null) OnMode("Recodificando para H.264");
                ok = Exec(input, part, "-c:v libx264 -preset veryfast -crf 23 -pix_fmt yuv420p", duration);
            }

            if (ok && !cancelled)
            {
                try
                {
                    if (File.Exists(Output)) Output = UniqueOutput(input);
                    File.Move(part, Output);
                    return true;
                }
                catch (Exception ex)
                {
                    Error = "Não foi possível salvar o arquivo: " + ex.Message;
                }
            }
            TryDelete(part);
            if (cancelled) Error = "Cancelado.";
            return false;
        }

        bool Exec(string input, string output, string videoArgs, double duration)
        {
            TryDelete(output);
            string args = "-hide_banner -nostdin -loglevel error -y -fflags +genpts -i " + Q(input) +
                          " -map 0:v:0 -map 0:a? " + videoArgs +
                          " -c:a aac -b:a 128k -movflags +faststart -progress pipe:1 -nostats -f mp4 " + Q(output);

            var psi = new ProcessStartInfo(FfmpegPath, args);
            psi.UseShellExecute = false;
            psi.CreateNoWindow = true;
            psi.RedirectStandardOutput = true;
            psi.RedirectStandardError = true;
            psi.StandardOutputEncoding = Encoding.UTF8;
            psi.StandardErrorEncoding = Encoding.UTF8;

            var errLines = new Queue<string>();
            Process p = Process.Start(psi);
            lock (sync)
            {
                proc = p;
                if (cancelled) { try { p.Kill(); } catch { } }
                else if (paused) { try { NativeMethods.NtSuspendProcess(p.Handle); } catch { } }
            }
            try { p.PriorityClass = ProcessPriorityClass.BelowNormal; } catch { }

            p.ErrorDataReceived += (s, e) =>
            {
                if (e.Data == null) return;
                lock (errLines)
                {
                    errLines.Enqueue(e.Data);
                    while (errLines.Count > 12) errLines.Dequeue();
                }
            };
            p.BeginErrorReadLine();

            double t = 0, speed = 0;
            string line;
            while ((line = p.StandardOutput.ReadLine()) != null)
            {
                int eq = line.IndexOf('=');
                if (eq < 0) continue;
                string k = line.Substring(0, eq), v = line.Substring(eq + 1).Trim();
                if (k == "out_time_us")
                {
                    long us;
                    if (long.TryParse(v, out us)) t = us / 1e6;
                }
                else if (k == "speed")
                {
                    double sp;
                    if (double.TryParse(v.TrimEnd('x'), NumberStyles.Float, CultureInfo.InvariantCulture, out sp)) speed = sp;
                }
                else if (k == "progress")
                {
                    double f = duration > 0 ? Math.Max(0, Math.Min(1, t / duration)) : -1;
                    if (OnProgress != null) OnProgress(f, speed);
                }
            }
            p.WaitForExit();

            bool ok = p.ExitCode == 0 && File.Exists(output) && new FileInfo(output).Length > 1024;
            if (!ok && !cancelled)
            {
                lock (errLines) Error = string.Join("\n", errLines.ToArray());
                if (string.IsNullOrEmpty(Error)) Error = "O ffmpeg terminou com o código " + p.ExitCode + ".";
            }
            lock (sync) { proc = null; }
            p.Dispose();
            return ok;
        }

        static string Probe(string input)
        {
            var psi = new ProcessStartInfo(FfmpegPath, "-hide_banner -nostdin -i " + Q(input));
            psi.UseShellExecute = false;
            psi.CreateNoWindow = true;
            psi.RedirectStandardError = true;
            psi.StandardErrorEncoding = Encoding.UTF8;
            using (var p = Process.Start(psi))
            {
                string s = p.StandardError.ReadToEnd();
                p.WaitForExit(30000);
                return s;
            }
        }

        // Pega um quadro do vídeo para usar de miniatura.
        public static Image GrabFrame(string video, double at)
        {
            try
            {
                var psi = new ProcessStartInfo(FfmpegPath,
                    "-hide_banner -nostdin -loglevel error -ss " + at.ToString(CultureInfo.InvariantCulture) +
                    " -i " + Q(video) + " -frames:v 1 -vf scale=320:-2 -f image2pipe -c:v png pipe:1");
                psi.UseShellExecute = false;
                psi.CreateNoWindow = true;
                psi.RedirectStandardOutput = true;
                using (var p = Process.Start(psi))
                using (var ms = new MemoryStream())
                {
                    p.StandardOutput.BaseStream.CopyTo(ms);
                    p.WaitForExit(15000);
                    if (ms.Length == 0) return null;
                    ms.Position = 0;
                    using (var img = Image.FromStream(ms)) return new Bitmap(img);
                }
            }
            catch { return null; }
        }

        static double ParseDuration(string info)
        {
            var m = Regex.Match(info, @"Duration:\s*(\d+):(\d+):(\d+(?:\.\d+)?)");
            if (!m.Success) return 0;
            return int.Parse(m.Groups[1].Value) * 3600 + int.Parse(m.Groups[2].Value) * 60 +
                   double.Parse(m.Groups[3].Value, CultureInfo.InvariantCulture);
        }

        static string UniqueOutput(string input)
        {
            string dir = Path.GetDirectoryName(input);
            if (!CanWrite(dir))
                dir = Environment.GetFolderPath(Environment.SpecialFolder.MyVideos);
            string name = Path.GetFileNameWithoutExtension(input);
            string path = Path.Combine(dir, name + ".mp4");
            int n = 1;
            while (File.Exists(path) || File.Exists(path + ".parcial"))
            {
                path = Path.Combine(dir, name + " (" + n + ").mp4");
                n++;
            }
            return path;
        }

        static bool CanWrite(string dir)
        {
            try
            {
                string test = Path.Combine(dir, "~dav2mp4_" + Guid.NewGuid().ToString("N") + ".tmp");
                File.WriteAllText(test, "");
                File.Delete(test);
                return true;
            }
            catch { return false; }
        }

        static string LastLines(string s, int n)
        {
            var lines = s.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
            return string.Join("\n", lines.Skip(Math.Max(0, lines.Length - n)).ToArray());
        }

        static void TryDelete(string path)
        {
            for (int i = 0; i < 10; i++)
            {
                try { if (File.Exists(path)) File.Delete(path); return; }
                catch { Thread.Sleep(200); }
            }
        }

        static string Q(string s) { return "\"" + s + "\""; }
    }

    // ---------------------------------------------------------------- janela de progresso

    class ProgressForm : Form
    {
        readonly List<Job> jobs = new List<Job>();
        Job current;
        Converter conv;
        readonly Stopwatch clock = new Stopwatch();
        double lastSpeed, eta = -1;
        bool paused, closing, cancelAll;
        string lastOutput;
        string mode = "";

        readonly float scale;
        LinkLabel lblHeader;
        Label lblPercent;
        GraphPanel graph;
        readonly Label[] keys = new Label[4];
        readonly Label[] vals = new Label[4];
        Panel footer;
        Button btnPause, btnCancel, btnOpen, btnFolder, btnErrors, btnClose, btnWhats, btnCopy, btnRename;
        Panel donePanel;
        Label lblHint;
        LinkLabel lnkErrors;
        ListView list;
        ImageList thumbs;
        ContextMenuStrip itemMenu;
        System.Windows.Forms.Timer timer;
        TaskbarProgress taskbar;

        int S(double v) { return (int)Math.Round(v * scale); }

        public ProgressForm(List<string> files)
        {
            scale = Theme.DpiScale();
            AutoScaleMode = AutoScaleMode.None;
            Font = Theme.UiFont(9f, FontStyle.Regular);
            Text = AppInfo.Name;
            FormBorderStyle = FormBorderStyle.FixedSingle;
            MaximizeBox = false;
            StartPosition = FormStartPosition.CenterScreen;
            BackColor = Color.White;
            ClientSize = new Size(S(540), S(318));
            try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }

            BuildUi();
            AddFiles(files);

            timer = new System.Windows.Forms.Timer();
            timer.Interval = 500;
            timer.Tick += (s, e) => UpdateEta();
        }

        void BuildUi()
        {
            lblHeader = new LinkLabel();
            lblHeader.Location = new Point(S(20), S(14));
            lblHeader.Size = new Size(S(500), S(20));
            lblHeader.AutoEllipsis = true;
            lblHeader.ForeColor = Theme.Text;
            lblHeader.LinkColor = Theme.Link;
            lblHeader.ActiveLinkColor = Theme.Link;
            lblHeader.LinkBehavior = LinkBehavior.HoverUnderline;
            lblHeader.LinkClicked += (s, e) => OpenFolder(e.Link.LinkData as string);
            Controls.Add(lblHeader);

            lblPercent = new Label();
            lblPercent.Location = new Point(S(18), S(36));
            lblPercent.Size = new Size(S(502), S(34));
            lblPercent.Font = Theme.UiFont(15f, FontStyle.Regular);
            lblPercent.ForeColor = Theme.Accent;
            lblPercent.Text = "Preparando...";
            Controls.Add(lblPercent);

            graph = new GraphPanel();
            graph.Location = new Point(S(20), S(78));
            graph.Size = new Size(S(500), S(70));
            graph.Font = Font;
            Controls.Add(graph);

            string[] names = { "Nome:", "Tempo restante:", "Itens restantes:", "Modo:" };
            for (int i = 0; i < 4; i++)
            {
                keys[i] = new Label();
                keys[i].Location = new Point(S(20), S(162 + i * 24));
                keys[i].Size = new Size(S(112), S(20));
                keys[i].ForeColor = Theme.SubText;
                keys[i].Text = names[i];
                Controls.Add(keys[i]);

                vals[i] = new Label();
                vals[i].Location = new Point(S(134), S(162 + i * 24));
                vals[i].Size = new Size(S(386), S(20));
                vals[i].ForeColor = Theme.Text;
                vals[i].AutoEllipsis = true;
                Controls.Add(vals[i]);
            }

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

            btnPause = MakeButton("Pausar", 96);
            btnPause.Click += (s, e) => TogglePause();
            btnCancel = MakeButton("Cancelar", 96);
            btnCancel.Click += (s, e) => CancelAll();
            btnOpen = MakeButton("Abrir vídeo", 104);
            btnOpen.Click += (s, e) => OpenFile(lastOutput);
            btnFolder = MakeButton("Mostrar na pasta", 120);
            btnFolder.Click += (s, e) => ShowInFolder(lastOutput);
            btnErrors = MakeButton("Ver erros", 96);
            btnErrors.Click += (s, e) => ShowErrors();
            btnClose = MakeButton("Fechar", 96);
            btnClose.Click += (s, e) => Close();

            btnWhats = MakeButton("Enviar no WhatsApp", 140);
            btnWhats.Click += (s, e) => SendToWhatsApp();
            btnCopy = MakeButton("Copiar", 76);
            btnCopy.Click += (s, e) => CopyFiles();
            btnRename = MakeButton("Renomear", 84);
            btnRename.Click += (s, e) => StartRename();
            btnFolder.Size = new Size(S(112), S(28));
            btnClose.Size = new Size(S(72), S(28));

            LayoutFooter(btnPause, btnCancel);
            BuildDoneView();
        }

        Button MakeButton(string text, int width)
        {
            var b = new Button();
            b.Text = text;
            b.Size = new Size(S(width), S(28));
            b.FlatStyle = FlatStyle.System;
            b.UseVisualStyleBackColor = true;
            b.Visible = false;
            footer.Controls.Add(b);
            return b;
        }

        void LayoutFooter(params Button[] visible)
        {
            foreach (Control c in footer.Controls) c.Visible = false;
            int x = footer.Width - S(14);
            for (int i = visible.Length - 1; i >= 0; i--)
            {
                var b = visible[i];
                x -= b.Width;
                b.Location = new Point(x, (footer.Height - b.Height) / 2);
                b.Visible = true;
                x -= S(6);
            }
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            taskbar = new TaskbarProgress(Handle);
            QueueServer.Start(this);
            timer.Start();
            StartNext();
        }

        public bool TryEnqueueFromOtherProcess(List<string> files)
        {
            if (closing || IsDisposed || !IsHandleCreated) return false;
            try
            {
                return (bool)Invoke((Func<bool>)(() =>
                {
                    if (closing || IsDisposed) return false;
                    AddFiles(files);
                    if (current == null) StartNext();
                    else RefreshTexts();
                    return true;
                }));
            }
            catch { return false; }
        }

        void AddFiles(IEnumerable<string> files)
        {
            foreach (var f in files)
            {
                if (jobs.Any(j => (j.State == JobState.Pending || j.State == JobState.Running) &&
                                  string.Equals(j.Input, f, StringComparison.OrdinalIgnoreCase)))
                    continue;
                var job = new Job();
                job.Input = f;
                try { job.Size = new FileInfo(f).Length; } catch { job.Size = 1; }
                jobs.Add(job);
            }
        }

        void StartNext()
        {
            current = jobs.FirstOrDefault(j => j.State == JobState.Pending);
            if (current == null) { ShowFinished(); return; }

            current.State = JobState.Running;
            current.Fraction = 0;
            mode = "Analisando o arquivo...";
            if (!paused) clock.Start();
            timer.Start();
            ShowRunningView();
            LayoutFooter(btnPause, btnCancel);
            AcceptButton = btnPause;
            keys[0].Text = "Nome:";
            keys[1].Text = "Tempo restante:";
            keys[2].Text = "Itens restantes:";
            keys[3].Text = "Modo:";
            graph.State = paused ? GraphPanel.GState.Paused : GraphPanel.GState.Normal;
            RefreshTexts();

            var job = current;
            var c = new Converter();
            conv = c;
            if (paused) c.Pause();
            c.OnProgress = (f, sp) => Post(() =>
            {
                if (job != current) return;
                job.Fraction = f;
                lastSpeed = sp;
                RefreshTexts();
                double o = Overall();
                if (f >= 0) graph.AddSample(o, sp);
            });
            c.OnMode = m => Post(() =>
            {
                if (job != current) return;
                mode = m;
                job.Fraction = 0;
                RefreshTexts();
            });

            var t = new Thread(() =>
            {
                bool ok = false;
                try { ok = c.Run(job.Input); }
                catch (Exception ex) { c.Error = ex.Message; }
                Post(() => OnJobFinished(job, c, ok));
            });
            t.IsBackground = true;
            t.Start();
        }

        void OnJobFinished(Job job, Converter c, bool ok)
        {
            if (c.Cancelled) job.State = JobState.Cancelled;
            else if (ok) { job.State = JobState.Done; job.Output = c.Output; job.Duration = c.Duration; lastOutput = c.Output; job.Fraction = 1; }
            else { job.State = JobState.Failed; job.Error = c.Error; }
            conv = null;
            current = null;

            if (cancelAll)
                foreach (var j in jobs.Where(j => j.State == JobState.Pending)) j.State = JobState.Cancelled;
            if (closing) { Close(); return; }
            StartNext();
        }

        double Overall()
        {
            double total = 0, done = 0;
            foreach (var j in jobs)
            {
                if (j.State == JobState.Cancelled) continue;
                double w = Math.Max(1, j.Size);
                total += w;
                if (j.State == JobState.Done || j.State == JobState.Failed) done += w;
                else if (j.State == JobState.Running && j.Fraction > 0) done += j.Fraction * w;
            }
            return total <= 0 ? 0 : done / total;
        }

        void RefreshTexts()
        {
            if (current == null) return;
            int count = jobs.Count(j => j.State != JobState.Cancelled);
            string folder = Path.GetDirectoryName(current.Input);
            bool sameFolder = jobs.All(j => string.Equals(Path.GetDirectoryName(j.Input), folder, StringComparison.OrdinalIgnoreCase));
            string prefix = "Convertendo " + count + (count == 1 ? " item" : " itens");
            if (sameFolder) SetHeader(prefix + " em ", FolderName(folder), folder);
            else SetHeader(prefix, null, null);

            double o = Overall();
            bool unknown = current.Fraction < 0;
            int pct = (int)Math.Floor(o * 100);
            string pctText = unknown ? "Convertendo..." : pct + "% concluído";
            lblPercent.Text = paused ? "Pausado - " + pctText : pctText;
            Text = lblPercent.Text;
            graph.Fraction = unknown ? 0 : o;
            graph.SpeedText = lastSpeed > 0 ? "Velocidade: " + lastSpeed.ToString("0.0", CultureInfo.GetCultureInfo("pt-BR")) + "x" : "";

            vals[0].Text = Path.GetFileName(current.Input);
            var left = jobs.Where(j => j.State == JobState.Pending || j.State == JobState.Running).ToList();
            vals[2].Text = left.Count + " (" + FormatSize(left.Sum(j => j.Size)) + ")";
            vals[3].Text = mode;

            if (taskbar != null)
            {
                if (unknown) taskbar.SetState(TaskbarProgress.Indeterminate);
                else
                {
                    taskbar.SetValue(o);
                    taskbar.SetState(paused ? TaskbarProgress.Paused : TaskbarProgress.Normal);
                }
            }
        }

        void UpdateEta()
        {
            if (current == null) return;
            if (paused) { vals[1].Text = "Pausado"; return; }
            double f = Overall();
            double e = clock.Elapsed.TotalSeconds;
            if (f > 0.005 && e > 3)
            {
                double raw = e * (1 - f) / f;
                eta = eta < 0 ? raw : eta * 0.8 + raw * 0.2;
                vals[1].Text = FormatRemaining(eta);
            }
            else vals[1].Text = "Calculando...";
        }

        void TogglePause()
        {
            if (conv == null) return;
            paused = !paused;
            if (paused)
            {
                conv.Pause();
                clock.Stop();
                btnPause.Text = "Retomar";
                graph.State = GraphPanel.GState.Paused;
            }
            else
            {
                conv.Resume();
                clock.Start();
                btnPause.Text = "Pausar";
                graph.State = GraphPanel.GState.Normal;
            }
            RefreshTexts();
            UpdateEta();
        }

        void CancelAll()
        {
            cancelAll = true;
            foreach (var j in jobs.Where(j => j.State == JobState.Pending)) j.State = JobState.Cancelled;
            btnPause.Enabled = btnCancel.Enabled = false;
            lblPercent.Text = "Cancelando...";
            if (conv != null) conv.Cancel();
            else ShowFinished();
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (conv != null)
            {
                // Fecha só depois que o ffmpeg parar e o arquivo parcial for apagado.
                e.Cancel = true;
                if (!closing)
                {
                    closing = true;
                    CancelAll();
                }
                return;
            }
            closing = true;
            base.OnFormClosing(e);
        }

        void ShowFinished()
        {
            current = null;
            clock.Stop();
            timer.Stop();
            int ok = jobs.Count(j => j.State == JobState.Done);
            int fail = jobs.Count(j => j.State == JobState.Failed);
            int canc = jobs.Count(j => j.State == JobState.Cancelled);

            if (ok == 0 && fail == 0) { closing = true; Close(); return; } // tudo cancelado

            string title = fail == 0 ? "Concluído" : ok == 0 ? "Não foi possível converter" : "Concluído com erros";
            lblPercent.Text = title;
            Text = title + " - " + AppInfo.Name;
            graph.State = fail > 0 ? GraphPanel.GState.Error : GraphPanel.GState.Normal;
            graph.Fraction = 1;
            graph.SpeedText = "";
            graph.Invalidate();

            if (lastOutput != null)
            {
                string folder = Path.GetDirectoryName(lastOutput);
                SetHeader(ok + (ok == 1 ? " item convertido em " : " itens convertidos em "), FolderName(folder), folder);
            }
            else SetHeader("Nenhum item convertido", null, null);

            ShowDoneView(ok, fail);

            if (taskbar != null)
            {
                if (fail > 0) { taskbar.SetValue(1); taskbar.SetState(TaskbarProgress.Error); }
                else taskbar.SetState(TaskbarProgress.None);
            }
            if (!ContainsFocus) NativeMethods.Flash(Handle);
        }

        // ------------------------------------------------ tela de concluído: lista de vídeos para arrastar/compartilhar

        void BuildDoneView()
        {
            donePanel = new Panel();
            donePanel.Location = new Point(0, S(74));
            donePanel.Size = new Size(ClientSize.Width, S(190));
            donePanel.Visible = false;
            Controls.Add(donePanel);

            lblHint = new Label();
            lblHint.Location = new Point(S(20), S(2));
            lblHint.Size = new Size(S(390), S(20));
            lblHint.ForeColor = Theme.SubText;
            lblHint.AutoEllipsis = true;
            donePanel.Controls.Add(lblHint);

            lnkErrors = new LinkLabel();
            lnkErrors.Location = new Point(S(410), S(2));
            lnkErrors.Size = new Size(S(110), S(20));
            lnkErrors.TextAlign = ContentAlignment.TopRight;
            lnkErrors.LinkColor = Color.FromArgb(196, 43, 28);
            lnkErrors.ActiveLinkColor = lnkErrors.LinkColor;
            lnkErrors.LinkClicked += (s, e) => ShowErrors();
            donePanel.Controls.Add(lnkErrors);

            thumbs = new ImageList();
            thumbs.ColorDepth = ColorDepth.Depth32Bit;
            thumbs.ImageSize = new Size(S(112), S(63));

            list = new ListView();
            list.Location = new Point(S(20), S(26));
            list.Size = new Size(S(500), S(160));
            list.View = View.Tile;
            list.TileSize = new Size(S(244), S(74));
            list.LargeImageList = thumbs;
            list.MultiSelect = true;
            list.LabelEdit = true;
            list.HideSelection = false;
            list.BorderStyle = BorderStyle.FixedSingle;
            list.Columns.Add("Nome");
            list.Columns.Add("Info");
            list.HandleCreated += (s, e) => { try { SetWindowTheme(list.Handle, "Explorer", null); } catch { } };
            list.ItemDrag += (s, e) => DragFiles();
            list.DoubleClick += (s, e) => { foreach (var p in SelectedPaths(false)) OpenFile(p); };
            list.BeforeLabelEdit += (s, e) => BeginInvoke((Action)SelectNameWithoutExtension);
            list.AfterLabelEdit += OnAfterRename;
            list.KeyDown += (s, e) =>
            {
                if (e.KeyCode == Keys.F2) { StartRename(); e.Handled = true; }
                else if (e.Control && e.KeyCode == Keys.C) { CopyFiles(); e.Handled = true; }
                else if (e.Control && e.KeyCode == Keys.A) { foreach (ListViewItem it in list.Items) it.Selected = true; e.Handled = true; }
                else if (e.KeyCode == Keys.Enter) { foreach (var p in SelectedPaths(false)) OpenFile(p); e.Handled = true; }
            };
            donePanel.Controls.Add(list);

            itemMenu = new ContextMenuStrip();
            var miOpen = itemMenu.Items.Add("Abrir");
            miOpen.Font = new Font(itemMenu.Font, FontStyle.Bold);
            miOpen.Click += (s, e) => { foreach (var p in SelectedPaths(false)) OpenFile(p); };
            itemMenu.Items.Add("Enviar no WhatsApp").Click += (s, e) => SendToWhatsApp();
            itemMenu.Items.Add("Copiar").Click += (s, e) => CopyFiles();
            itemMenu.Items.Add("Renomear").Click += (s, e) => StartRename();
            itemMenu.Items.Add(new ToolStripSeparator());
            itemMenu.Items.Add("Mostrar na pasta").Click += (s, e) => ShowInFolder(SelectedPaths(true).FirstOrDefault());
            list.ContextMenuStrip = itemMenu;
            itemMenu.Opening += (s, e) => { if (list.SelectedItems.Count == 0) e.Cancel = true; };
        }

        void ShowRunningView()
        {
            donePanel.Visible = false;
            graph.Visible = true;
            for (int i = 0; i < 4; i++) { keys[i].Visible = true; vals[i].Visible = true; }
        }

        void ShowDoneView(int ok, int fail)
        {
            graph.Visible = false;
            for (int i = 0; i < 4; i++) { keys[i].Visible = false; vals[i].Visible = false; }
            donePanel.Visible = true;

            list.BeginUpdate();
            list.Items.Clear();
            thumbs.Images.Clear();
            var placeholder = MakeThumb(null);
            var done = jobs.Where(j => j.State == JobState.Done && j.Output != null && File.Exists(j.Output)).ToList();
            for (int i = 0; i < done.Count; i++)
            {
                var j = done[i];
                thumbs.Images.Add(placeholder);
                var it = new ListViewItem(Path.GetFileName(j.Output), i);
                it.SubItems.Add(ItemInfo(j));
                it.Tag = j;
                it.Selected = true;
                list.Items.Add(it);
            }
            list.EndUpdate();
            LoadThumbnails(done);

            lblHint.Text = ok > 0
                ? (ok == 1 ? "Arraste o vídeo para o WhatsApp ou use os botões abaixo." : "Arraste os vídeos para o WhatsApp ou use os botões abaixo.")
                : "Nenhum vídeo foi convertido.";
            lblHint.ForeColor = Theme.SubText;
            lnkErrors.Text = fail > 0 ? "Ver erros (" + fail + ")" : "";
            lnkErrors.Visible = fail > 0;

            if (ok > 0)
            {
                LayoutFooter(btnWhats, btnCopy, btnRename, btnFolder, btnClose);
                AcceptButton = btnClose;
                list.Focus();
            }
            else
            {
                LayoutFooter(btnErrors, btnClose);
                AcceptButton = btnClose;
            }
        }

        static string ItemInfo(Job j)
        {
            string info = "";
            if (j.Duration > 0) info = FormatClock(j.Duration) + "  ·  ";
            try { info += FormatSize(new FileInfo(j.Output).Length); } catch { }
            return info;
        }

        static string FormatClock(double s)
        {
            var t = TimeSpan.FromSeconds(Math.Round(s));
            return t.TotalHours >= 1 ? string.Format("{0}:{1:00}:{2:00}", (int)t.TotalHours, t.Minutes, t.Seconds)
                                     : string.Format("{0}:{1:00}", t.Minutes, t.Seconds);
        }

        Bitmap MakeThumb(Image frame)
        {
            int w = thumbs.ImageSize.Width, h = thumbs.ImageSize.Height;
            var bmp = new Bitmap(w, h);
            using (var g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.Clear(Color.FromArgb(32, 32, 36));
                if (frame != null)
                {
                    float k = Math.Min(w / (float)frame.Width, h / (float)frame.Height);
                    float fw = frame.Width * k, fh = frame.Height * k;
                    g.DrawImage(frame, (w - fw) / 2, (h - fh) / 2, fw, fh);
                }
                float r = h * 0.20f, cx = w / 2f, cy = h / 2f;
                using (var b = new SolidBrush(Color.FromArgb(150, 0, 0, 0))) g.FillEllipse(b, cx - r, cy - r, 2 * r, 2 * r);
                var tri = new[] { new PointF(cx - r * 0.35f, cy - r * 0.5f), new PointF(cx - r * 0.35f, cy + r * 0.5f), new PointF(cx + r * 0.55f, cy) };
                g.FillPolygon(Brushes.White, tri);
            }
            return bmp;
        }

        void LoadThumbnails(List<Job> done)
        {
            var t = new Thread(() =>
            {
                for (int i = 0; i < done.Count; i++)
                {
                    var j = done[i];
                    int index = i;
                    Image frame = Converter.GrabFrame(j.Output, j.Duration > 6 ? 3 : 0);
                    if (frame == null) continue;
                    Post(() =>
                    {
                        if (index < thumbs.Images.Count && index < list.Items.Count && list.Items[index].Tag == j)
                        {
                            thumbs.Images[index] = MakeThumb(frame);
                            list.Invalidate();
                        }
                        frame.Dispose();
                    });
                }
            });
            t.IsBackground = true;
            t.Start();
        }

        List<string> SelectedPaths(bool allIfNone)
        {
            var items = list.SelectedItems.Cast<ListViewItem>().ToList();
            if (items.Count == 0 && allIfNone) items = list.Items.Cast<ListViewItem>().ToList();
            return items.Select(i => ((Job)i.Tag).Output).Where(File.Exists).ToList();
        }

        void DragFiles()
        {
            var paths = SelectedPaths(false);
            if (paths.Count == 0) return;
            var data = new DataObject(DataFormats.FileDrop, paths.ToArray());
            list.DoDragDrop(data, DragDropEffects.Copy);
        }

        bool CopyFiles()
        {
            var paths = SelectedPaths(true);
            if (paths.Count == 0) return false;
            var files = new System.Collections.Specialized.StringCollection();
            files.AddRange(paths.ToArray());
            var data = new DataObject();
            data.SetFileDropList(files);
            data.SetData("Preferred DropEffect", new MemoryStream(BitConverter.GetBytes(1))); // 1 = copiar
            try { Clipboard.SetDataObject(data, true, 5, 100); }
            catch { return false; }
            ShowHint((paths.Count == 1 ? "Vídeo copiado!" : paths.Count + " vídeos copiados!") + " Cole com Ctrl+V na conversa do WhatsApp.", true);
            return true;
        }

        void SendToWhatsApp()
        {
            if (!CopyFiles()) return;
            bool app = false;
            try { using (var k = Registry.ClassesRoot.OpenSubKey("whatsapp")) app = k != null; } catch { }
            try { Process.Start(app ? "whatsapp:" : "https://web.whatsapp.com/"); }
            catch { try { Process.Start("https://web.whatsapp.com/"); } catch { } }
            ShowHint("Copiado! No WhatsApp, abra a conversa e aperte Ctrl+V para enviar.", true);
        }

        void ShowHint(string text, bool success)
        {
            lblHint.Text = text;
            lblHint.ForeColor = success ? Color.FromArgb(16, 124, 16) : Theme.SubText;
        }

        void StartRename()
        {
            if (list.Items.Count == 0) return;
            var item = list.FocusedItem != null && list.FocusedItem.Selected ? list.FocusedItem
                     : list.SelectedItems.Count > 0 ? list.SelectedItems[0] : list.Items[0];
            foreach (ListViewItem it in list.Items) it.Selected = it == item;
            list.Focus();
            item.BeginEdit();
        }

        void SelectNameWithoutExtension()
        {
            IntPtr edit = SendMessage(list.Handle, 0x1018 /* LVM_GETEDITCONTROL */, IntPtr.Zero, IntPtr.Zero);
            if (edit == IntPtr.Zero) return;
            var item = list.SelectedItems.Count > 0 ? list.SelectedItems[0] : null;
            if (item == null) return;
            int len = Path.GetFileNameWithoutExtension(item.Text).Length;
            SendMessage(edit, 0x00B1 /* EM_SETSEL */, IntPtr.Zero, (IntPtr)len);
        }

        [DllImport("user32.dll")]
        static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);

        [DllImport("uxtheme.dll", CharSet = CharSet.Unicode)]
        static extern int SetWindowTheme(IntPtr hWnd, string appName, string idList);

        void OnAfterRename(object sender, LabelEditEventArgs e)
        {
            e.CancelEdit = true; // o texto do item é atualizado por nós depois de renomear o arquivo
            if (e.Label == null) return;
            var item = list.Items[e.Item];
            var job = (Job)item.Tag;
            string name = e.Label.Trim();
            if (name.Length == 0) return;
            if (!name.EndsWith(".mp4", StringComparison.OrdinalIgnoreCase)) name += ".mp4";
            if (name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
            {
                MessageBox.Show(this, "O nome não pode ter nenhum destes caracteres:\n\\ / : * ? \" < > |", "Renomear",
                    MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            string target = Path.Combine(Path.GetDirectoryName(job.Output), name);
            if (string.Equals(target, job.Output, StringComparison.Ordinal)) return;
            try
            {
                if (File.Exists(target) && !string.Equals(target, job.Output, StringComparison.OrdinalIgnoreCase))
                    throw new IOException("Já existe um arquivo com o nome \"" + name + "\" nesta pasta.");
                File.Move(job.Output, target);
                job.Output = target;
                if (lastOutput != null) lastOutput = target;
                BeginInvoke((Action)(() => { item.Text = name; ShowHint("Renomeado para \"" + name + "\".", true); }));
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, ex.Message, "Não foi possível renomear", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }

        void SetHeader(string text, string linkText, string linkData)
        {
            lblHeader.Links.Clear();
            lblHeader.Text = text + (linkText ?? "");
            if (linkText != null) lblHeader.Links.Add(text.Length, linkText.Length, linkData);
        }

        void ShowErrors()
        {
            var sb = new StringBuilder();
            foreach (var j in jobs.Where(j => j.State == JobState.Failed))
            {
                sb.AppendLine(Path.GetFileName(j.Input));
                sb.AppendLine((j.Error ?? "Erro desconhecido.").Trim());
                sb.AppendLine();
            }
            MessageBox.Show(this, sb.ToString().Trim(), "Erros na conversão", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }

        void Post(Action a)
        {
            try { if (!IsDisposed) BeginInvoke(a); } catch { }
        }

        static void OpenFile(string path)
        {
            if (path == null) return;
            try { Process.Start(path); } catch (Exception ex) { MessageBox.Show(ex.Message, AppInfo.Name); }
        }

        static void ShowInFolder(string path)
        {
            if (path == null) return;
            try { Process.Start("explorer.exe", "/select,\"" + path + "\""); } catch { }
        }

        static void OpenFolder(string folder)
        {
            if (folder == null) return;
            try { Process.Start("explorer.exe", "\"" + folder + "\""); } catch { }
        }

        static string FolderName(string folder)
        {
            string n = Path.GetFileName(folder.TrimEnd('\\'));
            return string.IsNullOrEmpty(n) ? folder : n;
        }

        public static string FormatRemaining(double s)
        {
            if (s < 10) return "Alguns segundos";
            if (s < 55) return "Cerca de " + (int)(Math.Ceiling(s / 5) * 5) + " segundos";
            if (s < 90) return "Cerca de 1 minuto";
            if (s < 3570) return "Cerca de " + (int)Math.Round(s / 60) + " minutos";
            int h = (int)(s / 3600);
            int m = (int)Math.Round((s - h * 3600) / 60);
            if (m == 60) { h++; m = 0; }
            string r = "Cerca de " + h + (h == 1 ? " hora" : " horas");
            if (m > 0) r += " e " + m + (m == 1 ? " minuto" : " minutos");
            return r;
        }

        static string FormatDuration(double s)
        {
            int total = (int)Math.Round(s);
            if (total < 60) return total + " s";
            if (total < 3600) return (total / 60) + " min " + (total % 60).ToString("00") + " s";
            return (total / 3600) + " h " + ((total % 3600) / 60).ToString("00") + " min";
        }

        static string FormatSize(long bytes)
        {
            var pt = CultureInfo.GetCultureInfo("pt-BR");
            if (bytes >= 1L << 30) return (bytes / (double)(1L << 30)).ToString("0.0", pt) + " GB";
            return Math.Max(1, (long)Math.Round(bytes / (double)(1L << 20))) + " MB";
        }
    }

    // ---------------------------------------------------------------- gráfico estilo "copiar arquivos"

    class GraphPanel : Control
    {
        public enum GState { Normal, Paused, Error }

        readonly List<PointF> samples = new List<PointF>();
        double fraction;
        GState state;
        float currentSpeed;
        public string SpeedText = "";

        public GraphPanel()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer |
                     ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
        }

        public double Fraction
        {
            get { return fraction; }
            set { fraction = value; Invalidate(); }
        }

        public GState State
        {
            get { return state; }
            set { state = value; Invalidate(); }
        }

        public void AddSample(double f, double speed)
        {
            if (speed <= 0) return;
            if (samples.Count > 0 && f < samples[samples.Count - 1].X - 0.001) samples.Clear();
            if (samples.Count == 0 || f - samples[samples.Count - 1].X >= 0.002)
                samples.Add(new PointF((float)f, (float)speed));
            currentSpeed = (float)speed;
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(Color.White);
            int w = Width - 1, h = Height - 1;

            Color light, area, line;
            switch (state)
            {
                case GState.Paused:
                    light = Color.FromArgb(255, 248, 214); area = Color.FromArgb(246, 216, 110); line = Color.FromArgb(214, 160, 0); break;
                case GState.Error:
                    light = Color.FromArgb(253, 228, 230); area = Color.FromArgb(240, 150, 156); line = Color.FromArgb(200, 30, 40); break;
                default:
                    light = Color.FromArgb(218, 243, 218); area = Color.FromArgb(150, 216, 150); line = Color.FromArgb(6, 176, 37); break;
            }

            float fw = (float)(Math.Max(0, Math.Min(1, fraction)) * w);
            using (var b = new SolidBrush(light)) g.FillRectangle(b, 1, 1, fw, h - 1);

            if (samples.Count > 0)
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                float max = 1;
                foreach (var p in samples) max = Math.Max(max, p.Y);
                max *= 1.35f;

                var top = new List<PointF>();
                top.Add(new PointF(1, Y(samples[0].Y, max, h)));
                foreach (var p in samples) top.Add(new PointF(Math.Max(1, p.X * w), Y(p.Y, max, h)));

                var poly = new List<PointF>();
                poly.Add(new PointF(1, h));
                poly.AddRange(top);
                poly.Add(new PointF(top[top.Count - 1].X, h));
                using (var b = new SolidBrush(area)) g.FillPolygon(b, poly.ToArray());
                if (top.Count > 1)
                    using (var pen = new Pen(line, 1.5f)) g.DrawLines(pen, top.ToArray());

                if (!string.IsNullOrEmpty(SpeedText))
                {
                    g.SmoothingMode = SmoothingMode.None;
                    float ys = Y(currentSpeed, max, h);
                    using (var pen = new Pen(Color.FromArgb(70, 70, 70))) g.DrawLine(pen, 1, ys, w - 1, ys);
                    var size = TextRenderer.MeasureText(SpeedText, Font);
                    int ty = (int)ys - size.Height - 1;
                    if (ty < 2) ty = (int)ys + 2;
                    TextRenderer.DrawText(g, SpeedText, Font, new Point(w - size.Width - 4, ty), Color.FromArgb(40, 40, 40));
                }
            }

            g.SmoothingMode = SmoothingMode.None;
            using (var pen = new Pen(Color.FromArgb(188, 188, 188))) g.DrawRectangle(pen, 0, 0, w, h);
        }

        static float Y(float speed, float max, int h)
        {
            return h - 1 - speed / max * (h - 3);
        }
    }

    // ---------------------------------------------------------------- progresso no ícone da barra de tarefas

    [ComImport, Guid("ea1afb91-9e28-4b86-90e9-9e9f8a5eefaf"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface ITaskbarList3
    {
        void HrInit();
        void AddTab(IntPtr hwnd);
        void DeleteTab(IntPtr hwnd);
        void ActivateTab(IntPtr hwnd);
        void SetActiveAlt(IntPtr hwnd);
        void MarkFullscreenWindow(IntPtr hwnd, [MarshalAs(UnmanagedType.Bool)] bool fullscreen);
        void SetProgressValue(IntPtr hwnd, ulong completed, ulong total);
        void SetProgressState(IntPtr hwnd, int state);
    }

    [ComImport, Guid("56FDF344-FD6D-11d0-958A-006097C9A090"), ClassInterface(ClassInterfaceType.None)]
    class TaskbarInstance { }

    class TaskbarProgress
    {
        public const int None = 0, Indeterminate = 1, Normal = 2, Error = 4, Paused = 8;
        readonly ITaskbarList3 tb;
        readonly IntPtr hwnd;

        public TaskbarProgress(IntPtr hwnd)
        {
            this.hwnd = hwnd;
            try { tb = (ITaskbarList3)new TaskbarInstance(); tb.HrInit(); } catch { tb = null; }
        }

        public void SetValue(double f)
        {
            if (tb == null) return;
            try { tb.SetProgressValue(hwnd, (ulong)(Math.Max(0, Math.Min(1, f)) * 1000), 1000); } catch { }
        }

        public void SetState(int state)
        {
            if (tb == null) return;
            try { tb.SetProgressState(hwnd, state); } catch { }
        }
    }

    // ---------------------------------------------------------------- desinstalação

    static class Uninstaller
    {
        public static bool Run(bool quiet)
        {
            if (!quiet && MessageBox.Show("Remover o " + AppInfo.Name + " deste computador?", AppInfo.Name,
                    MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes)
                return false;

            try { Registry.CurrentUser.DeleteSubKeyTree(AppInfo.MenuKey, false); } catch { }
            try { Registry.CurrentUser.DeleteSubKeyTree(AppInfo.UninstallKey, false); } catch { }
            NativeMethods.RefreshShell();

            // Apaga a pasta do programa depois que este processo fechar.
            string dir = AppDomain.CurrentDomain.BaseDirectory.TrimEnd('\\');
            if (string.Equals(Path.GetFileName(dir), AppInfo.Name, StringComparison.OrdinalIgnoreCase))
            {
                var psi = new ProcessStartInfo("cmd.exe",
                    "/c ping 127.0.0.1 -n 3 >nul & rmdir /s /q \"" + dir + "\"");
                psi.CreateNoWindow = true;
                psi.UseShellExecute = false;
                psi.WorkingDirectory = Path.GetTempPath();
                try { Process.Start(psi); } catch { }
            }

            if (!quiet)
                MessageBox.Show("O " + AppInfo.Name + " foi removido.", AppInfo.Name,
                    MessageBoxButtons.OK, MessageBoxIcon.Information);
            return true;
        }
    }
}
