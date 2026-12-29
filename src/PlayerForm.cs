using System;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

[assembly: System.Reflection.AssemblyTitle("Vistazo")]
[assembly: System.Reflection.AssemblyProduct("Vistazo")]
[assembly: System.Reflection.AssemblyVersion("1.7.1.0")]

namespace Vistazo
{
    static class PlayerProgram
    {
        [STAThread]
        static void Main(string[] args)
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            L.Use(Settings.Load().Language); // antes de crear nada que tenga textos
            Application.Run(new PlayerForm(args.Length > 0 ? args[0] : null));
        }
    }

    /// <summary>Barra de progreso. Solo se redibuja cuando avanza al menos un pixel.</summary>
    class SeekBar : Widget
    {
        double value; // de 0 a 1
        public bool Dragging { get; private set; }
        public event Action Released;

        public SeekBar() { Cursor = Cursors.Hand; TabStop = false; AccessibleRole = AccessibleRole.Slider; AccessibleName = L.T("Posición", "Position"); }

        int Pad { get { return Theme.S(8); } }
        int Pixel(double v) { return (int)(v * (Width - 2 * Pad)); }
        public double Value
        {
            get { return value; }
            set { bool moved = Pixel(value) != Pixel(this.value); this.value = value; if (moved) Invalidate(); }
        }

        void FromMouse(int x)
        {
            value = Math.Max(0, Math.Min(1, (x - Pad) / (double)Math.Max(1, Width - 2 * Pad)));
            RaiseChanged();
        }
        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button == MouseButtons.Left) { Dragging = true; FromMouse(e.X); }
        }
        protected override void OnMouseMove(MouseEventArgs e) { if (Dragging) FromMouse(e.X); base.OnMouseMove(e); }
        protected override void OnMouseUp(MouseEventArgs e) { Stop(); base.OnMouseUp(e); }
        protected override void OnMouseCaptureChanged(EventArgs e) { Stop(); base.OnMouseCaptureChanged(e); }
        void Stop()
        {
            if (!Dragging) return;
            Dragging = false;
            if (Released != null) Released();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            float y = Height / 2f, w = Width - 2 * Pad, x = Pad + Pixel(value), t = Theme.S(5), r = Theme.S(Hot || Dragging ? 8 : 6);
            Theme.Fill(e.Graphics, new RectangleF(Pad, y - t / 2, w, t), t / 2, Theme.FieldHot);
            if (!Enabled) return;
            if (x > Pad + t) Theme.Fill(e.Graphics, new RectangleF(Pad, y - t / 2, x - Pad, t), t / 2, Theme.Accent);
            using (var b = new SolidBrush(Hot || Dragging ? Theme.AccentHot : Theme.Accent)) e.Graphics.FillEllipse(b, x - r, y - r, 2 * r, 2 * r);
        }
    }

    class DarkRenderer : ToolStripProfessionalRenderer
    {
        protected override void OnRenderToolStripBackground(ToolStripRenderEventArgs e) { e.Graphics.Clear(Theme.Field); }
        protected override void OnRenderToolStripBorder(ToolStripRenderEventArgs e) { }
        protected override void OnRenderMenuItemBackground(ToolStripItemRenderEventArgs e)
        {
            using (var b = new SolidBrush(e.Item.Selected && e.Item.Enabled ? Theme.FieldHot : Theme.Field))
                e.Graphics.FillRectangle(b, new Rectangle(Point.Empty, e.Item.Size));
        }
        protected override void OnRenderSeparator(ToolStripSeparatorRenderEventArgs e)
        {
            using (var p = new Pen(Theme.FieldHot)) e.Graphics.DrawLine(p, 8, e.Item.Height / 2, e.Item.Width - 8, e.Item.Height / 2);
        }
        protected override void OnRenderImageMargin(ToolStripRenderEventArgs e) { }
        protected override void OnRenderItemCheck(ToolStripItemImageRenderEventArgs e)
        {
            var r = e.ImageRectangle;
            float d = r.Height / 2f;
            e.Graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            using (var b = new SolidBrush(Theme.Accent)) e.Graphics.FillEllipse(b, r.X + (r.Width - d) / 2, r.Y + (r.Height - d) / 2, d, d);
        }
    }

    class PlayerForm : Form
    {
        static readonly double[] Rates = { 0.25, 0.5, 0.75, 1, 1.25, 1.5, 2, 4 };
        const string PlayIcon = "\uE768", PauseIcon = "\uE769", SoundIcon = "\uE767", MuteIcon = "\uE74F", FullIcon = "\uE740", WindowIcon = "\uE73F",
            BackIcon = "\uE76B", NextIcon = "\uE76C";
        const int BarHeight = 88, PhotoBarHeight = 54, HideAfter = 2000; // ms sin mover el raton en pantalla completa

        readonly Panel video = new Panel { BackColor = Color.Black }, bar = new Panel { BackColor = Theme.Card };
        readonly PhotoView view = new PhotoView { Visible = false };
        readonly Label hint = new Label
        {
            ForeColor = Theme.Dim, BackColor = Color.Black, Font = Theme.Big, TextAlign = ContentAlignment.MiddleCenter, UseMnemonic = false,
            Cursor = Cursors.Hand
        };
        readonly SongView song = new SongView { Visible = false };
        /// <summary>Los botones de la ventana, que a pantalla completa salen al llevar el raton a su esquina.</summary>
        readonly Panel caption = new Panel { BackColor = Theme.Card, Visible = false };
        readonly CaptionBtn minimize = new CaptionBtn("\uE921", Theme.FieldHot),
            restore = new CaptionBtn("\uE923", Theme.FieldHot),
            close = new CaptionBtn("\uE8BB", Color.FromArgb(196, 43, 28));
        readonly SeekBar seek = new SeekBar { Enabled = false };
        readonly Label time = new Label { ForeColor = Theme.Dim, TextAlign = ContentAlignment.MiddleRight, Text = "0:00 / 0:00" };
        readonly Btn play = new Btn(PlayIcon, true) { Enabled = false },
            mute = new Btn(SoundIcon, true),
            back = new Btn(BackIcon) { Enabled = false },
            next = new Btn(NextIcon) { Enabled = false },
            full = new Btn(FullIcon), open = new Btn("");
        readonly Btn[] speeds = new Btn[Rates.Length];
        readonly Slider volume = new Slider(Enumerable.Range(1, 100).ToArray());
        readonly Label level = new Label { ForeColor = Theme.Dim, TextAlign = ContentAlignment.MiddleLeft }; // el volumen en numero
        readonly Settings settings = Settings.Load();
        Settings before;         // como estaba todo al abrir
        readonly ToolTip tips = new ToolTip();
        readonly ContextMenuStrip menu = new ContextMenuStrip { Renderer = new DarkRenderer(), Font = Theme.Normal };
        readonly System.Windows.Forms.Timer timer = new System.Windows.Forms.Timer { Interval = 100 };
        readonly System.Windows.Forms.Timer unfinished = new System.Windows.Forms.Timer { Interval = 300 }; // esperando a que terminen de guardar el archivo

        Engine engine;
        readonly Zoom zoom = new Zoom();
        bool panning, panned;    // boton apretado con zoom; ya se ha movido
        Point panFrom;
        readonly SynchronizationContext ui = SynchronizationContext.Current;
        Folder folder;
        string current;          // archivo abierto
        string unheard;          // codec del sonido de este video, si no se puede oir
        string wanted;           // foto que se quiere ver; null si es un video
        bool decoding;           // hay una foto leyendose
        bool compact;            // barra baja, sin controles de video
        bool loaded, muted, fullscreen, cursorHidden; // loaded: hay un video o un audio listo
        uint awake;              // lo que se le ha pedido a Windows que no apague
        int speed = 3; // x1
        Rectangle normalBounds;
        FormWindowState normalState;
        Point lastMouse;
        int lastMove;

        static int S(int v) { return Theme.S(v); }

        public PlayerForm(string file)
        {
            Text = "Vistazo";
            Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
            BackColor = Color.Black; ForeColor = Theme.Text; Font = Theme.Normal;
            AutoScaleMode = AutoScaleMode.None;
            KeyPreview = true; AllowDrop = true;
            MinimumSize = SizeFromClientSize(new Size(S(920), S(BarHeight + 240)));
            PlaceWindow();

            var icons = new Font("Segoe MDL2 Assets", 11f);
            play.Font = mute.Font = full.Font = back.Font = next.Font = icons;
            minimize.Font = restore.Font = close.Font = new Font("Segoe MDL2 Assets", 7.5f);
            caption.Controls.AddRange(new Control[] { minimize, restore, close });
            Controls.Add(caption); Controls.Add(bar); Controls.Add(hint); Controls.Add(song); Controls.Add(view); Controls.Add(video); // los botones y la barra, por encima de todo
            bar.Controls.AddRange(new Control[] { seek, time, back, next, play, mute, volume, level, open, full });
            for (int i = 0; i < Rates.Length; i++)
            {
                int k = i;
                speeds[i] = new Btn("x" + Rates[i].ToString(CultureInfo.InvariantCulture), true) { Selected = i == speed };
                speeds[i].Click += delegate { SetSpeed(k); };
                bar.Controls.Add(speeds[i]);
            }
            foreach (var c in new Control[] { hint, song, view, video, bar }) c.ContextMenuStrip = menu;
            SetTexts();

            play.Click += delegate { TogglePlay(); };
            mute.Click += delegate { ToggleMute(); };
            volume.Changed += delegate { muted = false; ApplyVolume(); };
            back.Click += delegate { Go(-1); };
            next.Click += delegate { Go(1); };
            open.Click += delegate { Browse(); };
            full.Click += delegate { ToggleFullscreen(); };
            minimize.Click += delegate { WindowState = FormWindowState.Minimized; };
            restore.Click += delegate { ToggleFullscreen(); };
            close.Click += delegate { Close(); };
            hint.Click += delegate { Browse(); };
            // Con zoom el boton sirve para arrastrar: entonces se espera a ver si se mueve antes de seguir con el video.
            video.MouseDown += (s, e) => { if (e.Button == MouseButtons.Left && e.Clicks == 1 && !StartPan(e)) TogglePlay(); };
            video.MouseUp += (s, e) => { if (panning && !panned) { panning = false; TogglePlay(); } };
            view.MouseDown += (s, e) => { if (e.Button == MouseButtons.Left) StartPan(e); };
            foreach (var c in new Control[] { video, view }) { c.MouseMove += (s, e) => { Pan(e); MouseMoved(); }; c.MouseCaptureChanged += delegate { panning = false; }; }
            song.MouseDown += (s, e) => { if (e.Button == MouseButtons.Left && e.Clicks == 1) TogglePlay(); };
            song.MouseMove += delegate { MouseMoved(); };
            // El primer clic del doble ya ha pausado: se deshace.
            foreach (var c in new Control[] { video, song }) c.MouseDoubleClick += (s, e) => { if (e.Button == MouseButtons.Left) { TogglePlay(); ToggleFullscreen(); } };
            view.MouseDoubleClick += (s, e) => { if (e.Button == MouseButtons.Left) ToggleFullscreen(); };
            // Al arrastrar no se piden saltos mas rapido de lo que la grafica los resuelve.
            seek.Changed += delegate { if (loaded) { if (!engine.Seeking) engine.Position = seek.Value * engine.Duration; ShowTime(); } };
            seek.Released += delegate { if (loaded) engine.Position = seek.Value * engine.Duration; };
            DragEnter += (s, e) => { if (e.Data.GetDataPresent(DataFormats.FileDrop)) e.Effect = DragDropEffects.Copy; };
            DragDrop += (s, e) =>
            {
                var files = e.Data.GetData(DataFormats.FileDrop) as string[];
                if (files != null && files.Length > 0) { Activate(); OpenFile(files[0]); }
            };
            timer.Tick += delegate { Tick(); };
            unfinished.Tick += delegate { if (!Folder.BeingWritten(current)) OpenFile(current); };
            // Pudo aparecer un clip nuevo. Los botones apagados no reciben el raton: le llega a la barra.
            Activated += delegate { LookAround(); };
            bar.MouseEnter += delegate { LookAround(); };
            volume.Value = settings.Volume;
            muted = settings.Muted;
            ApplyVolume();
            if (file != null) Shown += delegate { OpenFile(file); };
        }

        // ---- Idioma ----
        void SetTexts()
        {
            if (current == null) hint.Text = L.T("Arrastrá un video, una foto o un audio aquí, o hacé clic para abrir", "Drop a video, a photo or an audio file here, or click to open one");
            open.Text = L.T("Abrir", "Open");
            Describe(play, L.T("Reproducir o pausar", "Play or pause"), L.T(" (Espacio). Fotograma a fotograma: coma y punto", " (Space). Frame by frame: comma and period"));
            Describe(mute, L.T("Silenciar", "Mute"), " (M)");
            Describe(volume, L.T("Volumen", "Volume"), L.T(" (flechas arriba y abajo)", " (up and down arrows)"));
            Describe(full, L.T("Pantalla completa", "Full screen"), L.T(" (F o doble clic)", " (F or double-click)"));
            Describe(minimize, L.T("Minimizar", "Minimize"), "");
            Describe(restore, L.T("Salir de pantalla completa", "Exit full screen"), " (Esc)");
            Describe(close, L.T("Cerrar", "Close"), "");
            Describe(back, L.T("Archivo anterior", "Previous file"), L.T(" de la carpeta (Re Pág)", " in the folder (Page Up)"));
            Describe(next, L.T("Archivo siguiente", "Next file"), L.T(" de la carpeta (Av Pág)", " in the folder (Page Down)"));
            tips.SetToolTip(open, L.T("Abrir un video, una foto o un audio (Ctrl + O)", "Open a video, a photo or an audio file (Ctrl + O)"));
            for (int i = 0; i < speeds.Length; i++)
            {
                speeds[i].AccessibleName = L.T("Velocidad x", "Speed x") + Rates[i];
                tips.SetToolTip(speeds[i], L.T("Velocidad (teclas - y +)", "Speed (- and + keys)"));
            }
            menu.Items.Clear();
            menu.Items.Add(L.T("Abrir…", "Open…"), null, delegate { Browse(); });
            menu.Items.Add(L.T("Pantalla completa", "Full screen"), null, delegate { ToggleFullscreen(); });
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add(new ToolStripMenuItem("Español", null, delegate { Speak("es"); }) { Checked = L.Code == "es" });
            menu.Items.Add(new ToolStripMenuItem("English", null, delegate { Speak("en"); }) { Checked = L.Code == "en" });
            foreach (ToolStripItem i in menu.Items) i.ForeColor = Theme.Text;
        }

        void Describe(Control c, string name, string more)
        {
            c.AccessibleName = name;
            tips.SetToolTip(c, name + more);
        }

        void Speak(string language)
        {
            if (language == L.Code) return;
            L.Use(language);
            Settings.SaveLanguage(language);
            BeginInvoke((Action)delegate // el menu todavia se esta cerrando
            {
                SetTexts();
                if (current == null) return;
                if (hint.Visible) OpenFile(current); else ShowName(); // el aviso de por que no se abrio esta en el otro idioma
            });
        }

        // ---- Tamaño y lugar de la ventana ----
        /// <summary>Como se dejo la ultima vez o, si no se sabe o esa pantalla ya no esta, en el centro.</summary>
        void PlaceWindow()
        {
            StartPosition = FormStartPosition.Manual;
            var r = settings.Window;
            var title = new Rectangle(r.X + S(60), r.Y, Math.Max(1, r.Width - S(120)), S(30)); // de ahi se agarra: tiene que verse
            var area = Rectangle.Empty;
            foreach (var s in Screen.AllScreens) if (s.WorkingArea.IntersectsWith(title)) { area = s.WorkingArea; break; }
            if (r.IsEmpty || area.IsEmpty)
            {
                area = Screen.FromPoint(Cursor.Position).WorkingArea;
                int w = Math.Max(S(920), area.Width * 6 / 10);
                var size = SizeFromClientSize(new Size(w, w * 9 / 16 + S(BarHeight)));
                // Con la letra de Windows muy grande no entraria: el titulo quedaba por arriba de la pantalla, sin de donde agarrarla.
                size = new Size(Math.Min(size.Width, area.Width), Math.Min(size.Height, area.Height));
                r = new Rectangle(area.X + (area.Width - size.Width) / 2, area.Y + (area.Height - size.Height) / 2, size.Width, size.Height);
            }
            Bounds = r;
            if (settings.Maximized && !settings.Fullscreen) WindowState = FormWindowState.Maximized;
            normalState = settings.Maximized ? FormWindowState.Maximized : FormWindowState.Normal;
            normalBounds = Bounds;
        }

        protected override void OnLoad(EventArgs e)
        {
            if (settings.Fullscreen) { var state = normalState; ToggleFullscreen(); normalState = state; }
            before = Now();
            base.OnLoad(e);
        }

        /// <summary>Lo que habria que recordar si se cerrara ahora.</summary>
        Settings Now()
        {
            bool normal = !fullscreen && WindowState == FormWindowState.Normal;
            return new Settings
            {
                Volume = volume.Value, Muted = muted, Fullscreen = fullscreen, Maximized = normalState == FormWindowState.Maximized,
                Window = fullscreen ? normalBounds : normal ? Bounds : RestoreBounds
            };
        }

        [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);
        protected override void OnHandleCreated(EventArgs e)
        {
            int on = 1;
            DwmSetWindowAttribute(Handle, 20, ref on, 4); // barra de titulo oscura
            base.OnHandleCreated(e);
        }

        protected override void WndProc(ref Message m)
        {
            // La PC se va a dormir. El reloj sigue contando mientras duerme: al despertar, el video saltaba todo ese tiempo.
            if (m.Msg == 0x0218 && m.WParam.ToInt64() == 4 && loaded && !engine.Paused) { engine.Pause(); RefreshState(); }
            base.WndProc(ref m);
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            wanted = null;
            if (before != null) Now().Save(before);
            timer.Dispose(); unfinished.Dispose();
            KeepAwake(0);
            HideCursor(false);
            CloseEngine();
            base.OnFormClosed(e);
        }

        protected override void OnResize(EventArgs e)
        {
            if (engine != null) engine.Hidden = WindowState == FormWindowState.Minimized;
            if (!fullscreen && WindowState != FormWindowState.Minimized) normalState = WindowState;
            base.OnResize(e);
        }

        protected override void OnLayout(LayoutEventArgs e)
        {
            base.OnLayout(e);
            if (speeds[speeds.Length - 1] == null || WindowState == FormWindowState.Minimized) return;
            int w = ClientSize.Width, h = ClientSize.Height, b = S(compact ? PhotoBarHeight : BarHeight);
            bar.SetBounds(0, h - b, w, b);
            var area = new Rectangle(0, 0, w, fullscreen ? h : h - b); // a pantalla completa la barra tapa el video, no lo encoge
            hint.Bounds = song.Bounds = view.Bounds = area;
            int cw = S(46);
            caption.SetBounds(w - 3 * cw, 0, 3 * cw, S(32)); // hasta el borde: basta con tirar el raton a la esquina
            minimize.SetBounds(0, 0, cw, S(32)); restore.SetBounds(cw, 0, cw, S(32)); close.SetBounds(2 * cw, 0, cw, S(32));
            bool resized = video.Bounds != area;
            video.Bounds = area;
            if (resized) PlaceImage(false);

            int m = S(12), row = b - S(46), rh = S(34), gap = S(4);
            back.SetBounds(m, row, S(40), rh);
            next.SetBounds(back.Right + gap, row, S(40), rh);
            time.TextAlign = compact ? ContentAlignment.MiddleLeft : ContentAlignment.MiddleRight;
            if (compact) time.SetBounds(next.Right + S(12), row, S(200), rh); else time.SetBounds(w - m - S(130), S(8), S(130), S(26));
            seek.SetBounds(m - S(4), S(8), w - 2 * m - S(134), S(26));
            play.SetBounds(next.Right + S(12), row, S(48), rh);
            mute.SetBounds(play.Right + gap, row, S(40), rh);
            volume.SetBounds(mute.Right + gap, row, S(122), rh); // al menos un pixel por valor
            level.SetBounds(volume.Right, row, S(32), rh);
            full.SetBounds(w - m - S(40), row, S(40), rh);
            open.SetBounds(full.Left - gap - S(64), row, S(64), rh);
            int sw = S(48), x = open.Left - S(20) - speeds.Length * (sw + gap) + gap;
            foreach (var s in speeds) { s.SetBounds(x, row, sw, rh); x += sw + gap; }
        }

        // ---- Abrir ----
        void Browse()
        {
            string videos = "*" + string.Join(";*", Folder.Videos), photos = "*" + string.Join(";*", Folder.Photos), audios = "*" + string.Join(";*", Folder.Audios);
            using (var d = new OpenFileDialog // Windows recuerda la ultima carpeta usada
            {
                Title = L.T("Abrir video, foto o audio", "Open a video, photo or audio file"),
                Filter = L.T("Videos, fotos y audio|", "Videos, photos and audio|") + videos + ";" + photos + ";" + audios + "|Videos|" + videos + L.T("|Fotos|", "|Photos|") + photos + "|Audio|" + audios + L.T("|Todos los archivos|*.*", "|All files|*.*")
            })
            {
                if (d.ShowDialog(this) == DialogResult.OK) OpenFile(d.FileName);
            }
        }

        void OpenFile(string path)
        {
            loaded = false;
            unfinished.Stop();
            wanted = unheard = null;
            panning = false;
            if (engine != null) engine.Pause(); // que no siga sonando mientras carga lo siguiente
            try
            {
                current = path = Path.GetFullPath(path);
                ShowName();
                if (Folder.IsPhoto(path)) LoadPhoto(path); else OpenVideo(path);
                ReadFolder(Path.GetDirectoryName(path));
            }
            catch (Exception e) { OnFailed(Marshal.GetHRForException(e)); }
        }

        void OpenVideo(string path)
        {
            if (engine == null)
            {
                engine = new Engine(video.Handle, video.ClientSize, ui);
                engine.Ready += OnReady;
                engine.Failed += (hr, codec) => { if (wanted == null) OnFailed(hr, codec); };
                engine.Unheard += codec => { if (wanted == null) { unheard = codec; ShowName(); } };
                engine.Resized += delegate { if (loaded) PlaceImage(false); };
                engine.Moved += delegate { if (loaded) ShowPosition(); };
                engine.Ended += delegate { if (loaded) { seek.Value = 1; RefreshState(); } };
                engine.Hidden = WindowState == FormWindowState.Minimized;
                ApplyVolume();
            }
            engine.Rate = Rates[speed];
            engine.Open(path);
        }

        void OnReady()
        {
            if (wanted != null) return; // mientras cargaba se ha pasado a una foto
            loaded = true;
            song.Text = Path.GetFileNameWithoutExtension(current);
            seek.Enabled = play.Enabled = true;
            seek.Value = 0;
            zoom.Reset();
            Switch(engine.HasVideo ? (Control)video : song, false);
            PlaceImage(false);
            RefreshState();
            GC.Collect(); // soltar ya el decodificador del video anterior, que ocupa memoria de la grafica
        }

        void OnFailed(int hr, string codec = null)
        {
            bool photo = current != null && Folder.IsPhoto(current);
            CloseEngine(); // si ha fallado la grafica hay que empezar de cero
            seek.Enabled = play.Enabled = false;
            unheard = null;
            unfinished.Enabled = current != null && Folder.BeingWritten(current);
            string why = unfinished.Enabled ? L.T("Este archivo todavía se está guardando.\nSe abrirá solo cuando termine.", "This file is still being saved.\nIt will open by itself when it is done.") : Why(hr, codec, photo);
            hint.Text = why + L.T("\n\nHacé clic para abrir otro", "\n\nClick to open another one");
            time.Text = "0:00 / 0:00";
            Switch(hint, photo);
            ShowName();
            RefreshState();
        }

        string Why(int hr, string codec, bool photo)
        {
            if (hr == unchecked((int)0x80070002) || hr == unchecked((int)0x80070003)) return L.T("No encuentro ese archivo", "File not found");
            if (hr == unchecked((int)0x800700CE)) return L.T("La ruta de ese archivo es demasiado larga.\nMovelo a una carpeta con menos niveles.", "That file's path is too long.\nMove it to a folder with fewer levels.");
            try
            {
                if (Directory.Exists(Folder.Reach(current))) return L.T("Eso es una carpeta.\nAbrí uno de los archivos que tiene dentro.", "That is a folder.\nOpen one of the files inside it.");
                if (new FileInfo(Folder.Reach(current)).Length == 0) return L.T("Ese archivo está vacío: ocupa 0 bytes.", "That file is empty: it is 0 bytes.");
            }
            catch (Exception) { } // si no se puede ni mirar, ya lo dice el error
            if (hr == unchecked((int)0x80070005) || hr == unchecked((int)0x80070020)) return L.T("Otro programa está usando ese archivo o no tenés permiso para leerlo", "Another program is using that file, or you are not allowed to read it");
            if (photo) return L.T("Windows no puede abrir esta foto.\nPara WebP, AVIF y HEIC hace falta ffmpeg o una extensión de Microsoft Store.", "Windows cannot open this photo.\nWebP, AVIF and HEIC need ffmpeg or an extension from the Microsoft Store.");
            if (current != null && Folder.IsAudio(current)) return Ffmpeg.Find() != null ? L.T("No se puede reproducir este audio. Puede que el archivo esté dañado.", "This audio cannot be played. The file may be damaged.")
                : L.T("Windows no puede reproducir este audio.\nPara OGG, Opus, AIFF y otros formatos hace falta ffmpeg.", "Windows cannot play this audio.\nOGG, Opus, AIFF and other formats need ffmpeg.");
            if ((hr & 0x7FFF0000) == 0x087A0000) return L.T("Falló la tarjeta gráfica o su controlador.\nVolvé a abrir el archivo; si se repite, actualizá el controlador.", "The graphics card or its driver failed.\nOpen the file again; if it keeps happening, update the driver.");
            if (codec == null) return L.T("Windows no conoce este tipo de video, o el archivo está dañado o incompleto.", "Windows does not know this type of video, or the file is damaged or incomplete.");
            if (NoDecoder.Missing(hr) && Ffmpeg.Find() != null) return L.T("Este video está en " + codec + ", y ni Windows ni ffmpeg pueden con él.\nPuede estar dañado, o el ffmpeg instalado ser anterior a la versión 6.1.",
                "This video is in " + codec + ", and neither Windows nor ffmpeg can handle it.\nIt may be damaged, or the installed ffmpeg may be older than version 6.1.");
            return NoDecoder.Missing(hr) ? L.T("Este video está en " + codec + " y a Windows le falta ese decodificador.\nSe resuelve instalando ffmpeg o la extensión de video de Microsoft Store.",
                "This video is in " + codec + " and Windows does not have that decoder.\nInstalling ffmpeg or the video extension from the Microsoft Store fixes it.")
                : L.T("Windows no puede decodificar este video (" + codec + ").\nPuede estar dañado o ser de una variante poco común, como la de 10 bits.",
                "Windows cannot decode this video (" + codec + ").\nIt may be damaged or a less common variant, such as 10-bit.");
        }

        /// <summary>Deja a la vista solo el video, la foto, el audio o el aviso, con la barra que le toca.</summary>
        void Switch(Control what, bool photo)
        {
            SuspendLayout();
            if (compact != photo)
            {
                compact = photo;
                foreach (var c in new Control[] { seek, play, mute, volume, level }) c.Visible = !photo;
                foreach (var c in speeds) c.Visible = !photo;
            }
            video.Visible = what == video; view.Visible = what == view; song.Visible = what == song; hint.Visible = what == hint;
            ResumeLayout(false);
            PerformLayout();
            if (what != view) view.Clear();
            if (photo) CloseEngine(); // viendo fotos no hace falta: son mas de 100 MB
        }

        void CloseEngine()
        {
            loaded = false;
            if (engine == null) return;
            engine.Dispose();
            engine = null;
            GC.Collect();
        }

        // ---- Fotos ----
        /// <summary>Se leen en otro hilo y de una en una: si se pasa rapido, las intermedias que no den tiempo se saltan.</summary>
        void LoadPhoto(string path)
        {
            wanted = path;
            if (decoding) return;
            decoding = true;
            var box = Size.Empty;
            foreach (var s in Screen.AllScreens) box = new Size(Math.Max(box.Width, s.Bounds.Width), Math.Max(box.Height, s.Bounds.Height));
            ThreadPool.QueueUserWorkItem(delegate
            {
                Image image = null;
                Size full = Size.Empty;
                bool more = false;
                int hr = 0;
                try { image = Photo.Load(path, box, out full, out more); }
                catch (Exception e) { hr = Marshal.GetHRForException(e); }
                ui.Post(delegate
                {
                    decoding = false;
                    if (wanted == null) { if (image != null) image.Dispose(); return; } // ya se ha pasado a un video, o cerrado
                    if (image != null)
                    {
                        zoom.Reset();
                        view.Open(image, path, full, more);
                        Switch(view, true); PlaceImage(false); ShowName(); RefreshState();
                    }
                    else if (wanted == path) OnFailed(hr);
                    if (wanted != path) LoadPhoto(wanted);
                }, null);
            });
        }

        // ---- Archivos de al lado ----
        void ReadFolder(string dir)
        {
            if (folder != null && folder.Dir.Equals(dir, StringComparison.OrdinalIgnoreCase)) return;
            folder = null;
            ThreadPool.QueueUserWorkItem(delegate // el Explorador puede tardar en contestar
            {
                Folder f;
                try { f = new Folder(dir); } catch (Exception) { return; } // sin permiso para ver la carpeta: solo este archivo
                ui.Post(delegate { if (dir == Path.GetDirectoryName(current)) { folder = f; ShowName(); } }, null);
            });
        }

        /// <summary>Mira si hay archivos nuevos al lado, para que los botones y el titulo digan la verdad.</summary>
        void LookAround()
        {
            if (folder == null) return;
            try { folder.Refresh(current); } catch (Exception) { return; } // carpeta borrada o disco desconectado
            ShowName();
        }

        void Go(int step)
        {
            if (folder == null) return;
            string path = null;
            try { path = folder.Beside(current, step); } catch (Exception) { } // carpeta borrada o disco desconectado
            if (path != null) OpenFile(path); else ShowName();
        }

        /// <summary>Manda el archivo a la papelera y abre el siguiente; si era el ultimo, el anterior.</summary>
        void Recycle()
        {
            if (current == null || !File.Exists(current)) return;
            string path = current, beside = null;
            try { if (folder != null) beside = folder.Beside(path, 1) ?? folder.Beside(path, -1); } catch (Exception) { }
            if (loaded) { engine.Pause(); RefreshState(); }
            bool closed = engine != null && engine.HoldsFile;
            if (closed)
            {
                CloseEngine();
                for (int i = 0; i < 50 && !Free(path); i++) Thread.Sleep(20); // ffmpeg tarda un instante en terminar
            }
            if (!Trash.Send(Handle, path)) // Windows ya ha dicho por que, o se ha cancelado
            {
                if (closed) OpenFile(path);
                return;
            }
            try { if (folder != null) folder.Read(); } catch (Exception) { folder = null; }
            if (beside != null) { OpenFile(beside); return; }
            CloseEngine();
            wanted = current = null;
            folder = null;
            seek.Enabled = play.Enabled = back.Enabled = next.Enabled = false;
            hint.Text = L.T("No quedan más archivos en esta carpeta.\n\nHacé clic para abrir otro", "No more files in this folder.\n\nClick to open another one");
            time.Text = "0:00 / 0:00";
            Switch(hint, false);
            Text = "Vistazo";
            RefreshState();
        }

        static bool Free(string path)
        {
            try { using (new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None)) return true; }
            catch (Exception) { return false; }
        }

        /// <summary>Nombre y lugar en la carpeta, y si quedan archivos a cada lado.</summary>
        void ShowName()
        {
            int i = folder == null ? -1 : folder.IndexOf(current);
            string place = i < 0 ? "" : i + 1 + L.T(" de ", " of ") + folder.Count;
            Text = Path.GetFileName(current) + (i < 0 ? "" : " (" + place + ")")
                + (unheard == null ? "" : L.T(" - sin sonido: el audio ", " - no sound: the ") + unheard + (Ffmpeg.Find() == null ? L.T(" necesita ffmpeg", " audio needs ffmpeg") : L.T(" no se puede leer", " audio cannot be read"))) + " - Vistazo";
            back.Enabled = i > 0;
            next.Enabled = i >= 0 && i < folder.Count - 1;
            if (compact) time.Text = place;
        }

        // ---- Video ----
        void TogglePlay()
        {
            if (!loaded) return;
            if (engine.Paused)
            {
                if (zoom.On) { zoom.Reset(); PlaceImage(false); } // el zoom es para mirar en pausa
                engine.Play(); // tras el final vuelve a empezar
            }
            else engine.Pause();
            RefreshState();
        }

        /// <summary>Pausa y pasa al fotograma siguiente (1) o al anterior (-1).</summary>
        void StepFrame(int direction)
        {
            if (!loaded || !engine.HasVideo) return;
            engine.Step(direction);
            RefreshState();
            ShowPosition();
        }

        void SetSpeed(int i)
        {
            speed = Theme.Clamp(i, 0, Rates.Length - 1);
            for (int k = 0; k < speeds.Length; k++) if (speeds[k].Selected != (k == speed)) speeds[k].Selected = k == speed;
            if (engine != null) engine.Rate = Rates[speed];
        }

        void Jump(double seconds)
        {
            if (!loaded) return;
            engine.Position = engine.Position + seconds;
            ShowPosition();
        }

        void ShowPosition()
        {
            double d = engine.Duration;
            if (!seek.Dragging) seek.Value = d > 0 ? Math.Min(1, engine.Position / d) : 0;
            ShowTime();
        }

        void ToggleMute() { muted = !muted; ApplyVolume(); }
        void ApplyVolume()
        {
            mute.Text = muted ? MuteIcon : SoundIcon;
            level.Text = volume.Value.ToString();
            if (engine == null) return;
            engine.Volume = volume.Value / 100.0;
            engine.Muted = muted;
        }
        /// <summary>Sube o baja al siguiente multiplo de 5.</summary>
        void StepVolume(int direction)
        {
            int v = volume.Value;
            volume.Value = Theme.Clamp((direction > 0 ? v / 5 + 1 : (v + 4) / 5 - 1) * 5, 1, 100);
            muted = false;
            ApplyVolume();
        }

        // ---- Zoom ----
        /// <summary>Lo que ahora admite zoom: una foto o un video en pausa.</summary>
        Control Zoomable
        {
            get { return view.Visible && !view.Empty ? view : loaded && video.Visible && engine.Paused ? (Control)video : null; }
        }
        Size ImageSize { get { return view.Visible ? view.Full : engine.VideoSize; } }

        void PlaceImage(bool moving)
        {
            if (view.Visible) { if (!view.Empty) view.Place(zoom.Place(view.ClientSize, view.Full, false), moving); }
            else if (loaded) engine.Show(video.ClientSize, zoom.Place(video.ClientSize, engine.VideoSize, true));
            var cursor = zoom.On ? Cursors.SizeAll : Cursors.Default;
            if (video.Cursor != cursor) video.Cursor = view.Cursor = cursor;
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            base.OnMouseWheel(e);
            var c = Zoomable;
            if (c == null || !c.Bounds.Contains(e.Location) || bar.Visible && bar.Bounds.Contains(e.Location)) return;
            if (zoom.Wheel(new Point(e.X - c.Left, e.Y - c.Top), e.Delta / 120.0, c.ClientSize, ImageSize, c == video)) PlaceImage(true);
        }

        bool StartPan(MouseEventArgs e)
        {
            panning = zoom.On && Zoomable != null;
            panned = false;
            panFrom = e.Location;
            return panning;
        }
        void Pan(MouseEventArgs e)
        {
            var c = Zoomable;
            if (!panning || c == null) return;
            int dx = e.X - panFrom.X, dy = e.Y - panFrom.Y;
            if (dx == 0 && dy == 0 || !panned && Math.Abs(dx) + Math.Abs(dy) < S(4)) return; // un clic puede temblar un poco
            panned = true;
            panFrom = e.Location;
            zoom.Drag(dx, dy, c.ClientSize, ImageSize, c == video);
            PlaceImage(true);
        }

        // ---- Estado ----
        void RefreshState()
        {
            bool playing = loaded && !engine.Paused;
            play.Text = playing ? PauseIcon : PlayIcon;
            KeepAwake(!playing ? 0 : engine.HasVideo ? 2u : 1u); // con musica la pantalla se puede apagar
            timer.Enabled = playing || fullscreen; // en pausa no se gasta nada
            if (loaded) ShowTime();
        }

        void Tick()
        {
            if (WindowState == FormWindowState.Minimized || menu.Visible) return; // con el menu abierto el raton no se esconde
            if (loaded && bar.Visible) ShowPosition();
            if (!fullscreen) return;
            MouseMoved();
            if (unchecked(Environment.TickCount - lastMove) > HideAfter && !seek.Dragging && !bar.ClientRectangle.Contains(bar.PointToClient(lastMouse)))
                ShowBar(false);
        }

        /// <summary>A pantalla completa, mover el raton saca la barra y, cerca de su esquina, los botones de la ventana.</summary>
        void MouseMoved()
        {
            if (!fullscreen || Cursor.Position == lastMouse) return;
            lastMouse = Cursor.Position; lastMove = Environment.TickCount;
            ShowBar(true);
            var zone = caption.Bounds;
            zone.Inflate(S(40), S(30));
            var at = PointToClient(lastMouse);
            bool near = zone.Contains(at) && ClientRectangle.Contains(at);
            if (near != caption.Visible && (!near || MouseButtons == MouseButtons.None)) caption.Visible = near; // arrastrando no estorban
        }

        void ShowTime()
        {
            double d = engine.Duration, t = seek.Dragging ? seek.Value * d : engine.Position;
            time.Text = TimeText(t) + " / " + TimeText(d);
        }
        static string TimeText(double s)
        {
            var t = TimeSpan.FromSeconds(Math.Max(0, s));
            return t.TotalHours >= 1 ? (int)t.TotalHours + t.ToString(@"\:mm\:ss") : (int)t.TotalMinutes + t.ToString(@"\:ss");
        }

        [DllImport("kernel32.dll")] static extern uint SetThreadExecutionState(uint flags);
        /// <param name="what">0 nada, 1 que el equipo no se duerma, 2 que tampoco se apague la pantalla.</param>
        void KeepAwake(uint what)
        {
            if (what == awake) return;
            awake = what;
            SetThreadExecutionState(0x80000000 | what);
        }

        // ---- Pantalla completa ----
        void ToggleFullscreen()
        {
            fullscreen = !fullscreen;
            full.Text = fullscreen ? WindowIcon : FullIcon;
            SuspendLayout();
            if (fullscreen)
            {
                normalState = WindowState;
                normalBounds = WindowState == FormWindowState.Normal ? Bounds : RestoreBounds;
                var screen = Screen.FromControl(this).Bounds;
                WindowState = FormWindowState.Normal; // maximizada no taparia la barra de tareas
                FormBorderStyle = FormBorderStyle.None;
                Bounds = screen;
                lastMouse = Cursor.Position; lastMove = Environment.TickCount;
            }
            else
            {
                var state = normalState; // cambia en cuanto se toca la ventana
                ShowBar(true);
                caption.Visible = false;
                FormBorderStyle = FormBorderStyle.Sizable;
                Bounds = normalBounds;
                WindowState = state;
            }
            ResumeLayout(true);
            RefreshState();
        }

        void ShowBar(bool on)
        {
            if (bar.Visible != on) bar.Visible = on;
            if (!on) caption.Visible = false; // tambien con el raton encima: hay quien lo aparta a la esquina
            HideCursor(!on);
        }

        void HideCursor(bool hide)
        {
            if (hide == cursorHidden) return;
            cursorHidden = hide;
            if (hide) Cursor.Hide(); else Cursor.Show();
        }

        // ---- Teclado ----
        static readonly Keys[] VideoKeys = { Keys.Space, Keys.Up, Keys.Down, Keys.M, Keys.Add, Keys.Oemplus, Keys.Oemplus | Keys.Shift, Keys.Subtract, Keys.OemMinus,
            Keys.Oemcomma, Keys.OemPeriod, Keys.Decimal };
        protected override bool ProcessCmdKey(ref Message m, Keys k)
        {
            if (compact && Array.IndexOf(VideoKeys, k) >= 0) return true;
            switch (k)
            {
                case Keys.Space: TogglePlay(); return true;
                case Keys.Left: if (loaded) Jump(-5); else Go(-1); return true; // con fotos, pasar de una a otra
                case Keys.Right: if (loaded) Jump(5); else Go(1); return true;
                case Keys.PageUp: case Keys.Control | Keys.Left: Go(-1); return true;
                case Keys.PageDown: case Keys.Control | Keys.Right: Go(1); return true;
                case Keys.Up: StepVolume(1); return true;
                case Keys.Down: StepVolume(-1); return true;
                case Keys.Add: case Keys.Oemplus: case Keys.Oemplus | Keys.Shift: SetSpeed(speed + 1); return true;
                case Keys.Subtract: case Keys.OemMinus: SetSpeed(speed - 1); return true;
                case Keys.Oemcomma: StepFrame(-1); return true;
                case Keys.OemPeriod: case Keys.Decimal: StepFrame(1); return true;
                case Keys.M: ToggleMute(); return true;
                case Keys.F: case Keys.F11: ToggleFullscreen(); return true;
                case Keys.Escape: if (fullscreen) ToggleFullscreen(); return true;
                case Keys.Control | Keys.O: Browse(); return true;
                case Keys.Delete: if (((long)m.LParam & 0x40000000) == 0) Recycle(); return true; // con la tecla apretada, uno solo
            }
            return base.ProcessCmdKey(ref m, k);
        }
    }
}
