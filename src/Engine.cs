using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using Microsoft.Win32.SafeHandles;

namespace Vistazo
{
    /// <summary>
    /// Motor de video. Todo sigue un unico reloj propio: pausar, cambiar de velocidad o pasar un fotograma es solo
    /// tocar ese reloj, y se nota en el momento. Un hilo decodifica por adelantado, otro dibuja cada fotograma cuando
    /// le toca y otro lleva el sonido. Los tiempos van en unidades de 100 ns.
    /// </summary>
    class Engine : IDisposable
    {
        /// <summary>Moved: la posicion ha cambiado estando en pausa.</summary>
        /// <summary>Resized: el video cambia de tamaño a mitad.</summary>
        public event Action Ready, Ended, Moved, Resized;
        public event Action<int, string> Failed; // HRESULT, y el codec si es lo que ha fallado
        public event Action<string> Unheard;     // tiene sonido, pero en este codec, que no se puede leer

        const int Behind = 3;                        // fotogramas ya vistos que se guardan durante la reproduccion
        const long AheadMemory = 50 << 20;           // memoria de la grafica para los fotogramas por venir
        const long Retry = 25000;                    // 2,5 ms: cada cuanto se prueba si el monitor admite otro
        const long StepMemory = 80 << 20;            // memoria de la grafica para retroceder fotograma a fotograma

        readonly SynchronizationContext ui;          // hilo de la ventana: los avisos salen de otros
        readonly object sync = new object();         // protege todo el estado; nunca se retiene al hablar con la grafica, que puede tardar
        readonly AutoResetEvent decodeWake = new AutoResetEvent(false), drawWake = new AutoResetEvent(false);
        readonly Thread decoder, drawer;
        readonly Canvas canvas;
        readonly Sound sound;

        // ---- Estado ----
        string path;
        int version;                                 // cambia con cada archivo
        bool quit, opening, loaded, hasVideo, hasAudio, noVideo, soundKnown;
        bool playing, waiting, starved, ended;       // waiting: el reloj espera a que llegue un fotograma
        long duration, clock, stamp, firstFrame;
        double rate = 1;
        float volume = 1;
        bool muted, hidden;                          // hidden: minimizado, solo hace falta el sonido
        int jump;                                    // cambia cuando el reloj da un salto
        long seekTo = -1;
        bool jumping;                                // el lector esta yendo a otro sitio
        int steps;                                   // fotogramas que faltan por avanzar o retroceder
        bool stepping;                               // se ha ido hacia atras: conviene guardar mas fotogramas
        int steppedAt;
        RectangleF view;
        bool dirty;

        // ---- Fotogramas guardados, seguidos y en orden ----
        readonly List<Frame> cache = new List<Frame>();
        readonly Stack<Frame> spare = new Stack<Frame>();
        readonly List<Frame> trash = new List<Frame>(); // por soltar, fuera del candado
        Frame current, held;                         // held: el que sigue en pantalla mientras se salta a otro sitio
        Frame drawing;                               // lo esta usando el hilo que dibuja: ni se reutiliza ni se suelta
        bool filling;                                // se esta decodificando una tanda
        bool aligned, end, start;                    // el lector sigue justo tras el ultimo; no hay mas despues; no hay mas antes
        Format format;

        public Engine(IntPtr window, Size size, SynchronizationContext ui)
        {
            this.ui = ui;
            canvas = new Canvas(window, size);
            decoder = Start(Decode);
            drawer = Start(Draw);
            sound = new Sound(this);
        }
        static Thread Start(ThreadStart run)
        {
            var t = new Thread(run) { IsBackground = true, Priority = ThreadPriority.AboveNormal };
            t.SetApartmentState(ApartmentState.MTA);
            t.Start();
            return t;
        }

        // ---- Reloj ----
        public static long Now
        {
            get { long t = Stopwatch.GetTimestamp(), f = Stopwatch.Frequency; return f == 10000000 ? t : (long)(t * (10000000.0 / f)); }
        }
        bool Running { get { return playing && !waiting; } }
        long Clock { get { return Running ? clock + (long)((Now - stamp) * rate) : clock; } }
        void SetClock(long t) { clock = t; stamp = Now; }

        /// <summary>Lo que necesita saber el hilo del sonido.</summary>
        public struct State
        {
            public bool Quit, Run, Alone; // Alone: no hay imagen
            public int Version, Jump;
            public string Path;
            public double Rate;
            public float Volume;
            public long Time, Stamp;
            public long At(long now) { return Run ? Time + (long)((now - Stamp) * Rate) : Time; }
        }
        public State Look()
        {
            lock (sync)
                return new State
                {
                    Quit = quit, Run = Running && loaded, Alone = noVideo, Version = version, Jump = jump, Path = path, Rate = rate, Volume = muted ? 0 : volume, Time = clock, Stamp = stamp
                };
        }

        void Wake() { drawWake.Set(); sound.Wake(); decodeWake.Set(); }

        // ---- Ordenes ----
        /// <summary>Carga el video y empieza a reproducirlo, a la velocidad que ya estuviera elegida.</summary>
        public void Open(string file)
        {
            lock (sync)
            {
                path = file; version++;
                opening = playing = waiting = true;
                loaded = ended = starved = stepping = soundKnown = noVideo = hasAudio = false;
                seekTo = -1; steps = 0; duration = 0;
                view = RectangleF.Empty;
                SetClock(0);
            }
            Wake();
        }

        public void Play()
        {
            lock (sync)
            {
                if (playing) return;
                if (ended || duration > 0 && clock >= duration) SeekLocked(0);
                playing = true; stepping = false; steps = 0; jump++;
                SetClock(clock);
            }
            Wake();
        }

        public void Pause()
        {
            lock (sync) PauseLocked();
            Wake();
        }
        void PauseLocked()
        {
            if (!playing) return;
            long t = Clock;
            playing = false;
            SetClock(t);
        }

        public double Rate
        {
            get { return rate; }
            set { lock (sync) { long t = Clock; rate = value; SetClock(t); } Wake(); }
        }

        /// <summary>Pausa y pasa al fotograma siguiente (1) o al anterior (-1).</summary>
        public void Step(int direction)
        {
            lock (sync)
            {
                if (!loaded || !hasVideo || hidden) return;
                PauseLocked();
                steps = Math.Max(-4, Math.Min(4, steps + direction)); // con la tecla apretada no se acumulan de mas
                if (direction < 0) stepping = true;
                steppedAt = Environment.TickCount;
                TakeSteps();
            }
            Wake();
        }

        public double Position
        {
            get { lock (sync) return Math.Max(0, Math.Min(duration, Clock)) / 10000000.0; }
            set { lock (sync) if (loaded) SeekLocked((long)(value * 10000000)); Wake(); }
        }
        void SeekLocked(long t)
        {
            t = Math.Max(0, Math.Min(duration, t));
            steps = 0; ended = starved = false; jump++;
            int i = jumping || !hasVideo ? -1 : Find(t);
            if (i >= 0) { current = cache[i]; dirty = true; } // ya esta guardado: es inmediato
            waiting = hasVideo && i < 0;
            seekTo = waiting ? t : -1;
            SetClock(t);
        }

        /// <summary>Tamaño de la ventana, y donde quedaria la imagen entera (con zoom, mas grande que la ventana).</summary>
        public void Show(Size window, RectangleF image)
        {
            try
            {
                canvas.Resize(window);
                lock (sync) { view = image; dirty = true; }
                drawWake.Set();
            }
            catch (Exception e) { Fail(e); }
        }

        /// <summary>Con la ventana minimizada no se decodifica ni se dibuja la imagen: sigue solo el sonido.</summary>
        public bool Hidden
        {
            set
            {
                lock (sync)
                {
                    if (hidden == value) return;
                    hidden = value;
                    if (hidden && starved) { starved = waiting = false; SetClock(clock); }
                    if (!hidden && loaded && hasVideo && !jumping && seekTo < 0)
                    {
                        // Se busca la imagen de ahora sin parar el reloj, para que el sonido no se corte.
                        int i = Find(Clock);
                        if (i >= 0) { current = cache[i]; dirty = true; }
                        else seekTo = Math.Min(duration, Clock + (Running ? (long)(600000 * rate) : 0)); // con margen para no quedarse corto
                    }
                }
                Wake();
            }
        }

        public bool Paused { get { lock (sync) return !playing; } }
        public bool Seeking { get { lock (sync) return seekTo >= 0 || jumping; } }
        public double Duration { get { lock (sync) return duration / 10000000.0; } }
        public bool HasVideo { get { lock (sync) return hasVideo; } }
        /// <summary>Tamaño con el que se ve: ya girado y con pixeles cuadrados.</summary>
        public Size VideoSize { get { lock (sync) return format == null ? new Size(16, 9) : format.Display; } }
        public double Volume { set { lock (sync) volume = (float)value; sound.Wake(); } }
        public bool Muted { set { lock (sync) muted = value; sound.Wake(); } }

        // ---- Fotogramas (siempre con el estado protegido) ----
        int Index { get { return cache.IndexOf(current); } }
        /// <summary>El que se ve en ese momento, o -1 si no esta guardado.</summary>
        int Find(long t)
        {
            if (cache.Count == 0 || t < cache[0].Time && !start) return -1;
            int i = 0;
            while (i + 1 < cache.Count && cache[i + 1].Time <= t) i++;
            return i + 1 < cache.Count || t < cache[i].End || end && aligned ? i : -1;
        }

        void TakeSteps()
        {
            if (steps == 0 || jumping || seekTo >= 0) return;
            int i = Index;
            if (i < 0) return;
            int to = Math.Max(0, Math.Min(cache.Count - 1, i + steps));
            steps -= to - i;
            if (steps > 0 && end && aligned || steps < 0 && start) steps = 0; // no hay mas por ese lado
            if (to == i) return;
            current = cache[to];
            ended = waiting = starved = false; dirty = true; jump++;
            SetClock(current.Time);
        }

        // Al ir hacia atras se guardan bastantes: cada tanda cuesta decodificar desde el fotograma clave.
        int MaxBehind { get { return !stepping ? Behind : (int)Math.Max(12, Math.Min(24, StepMemory / Math.Max(1, canvas.FrameBytes))); } }
        // Se decodifica por tandas de media reserva: despertar a la grafica para cada fotograma suelto gasta bastante mas.
        int Ahead { get { return rate > 2 ? 16 : (int)Math.Max(6, Math.Min(12, AheadMemory / Math.Max(1, canvas.FrameBytes))); } }
        int MaxAhead { get { return !stepping ? Ahead : Math.Max(Ahead, MaxBehind / 2); } }

        void Trim()
        {
            int i = Index;
            if (i < 0) return;
            for (int max = MaxBehind; i > max; i--) { spare.Push(cache[0]); cache.RemoveAt(0); start = false; }
            if (stepping) // al retroceder sobran por delante
                for (int max = MaxAhead; cache.Count - i - 1 > max; aligned = end = false) { spare.Push(cache[cache.Count - 1]); cache.RemoveAt(cache.Count - 1); }
            while (spare.Count > (stepping ? 12 : Ahead / 2 + 2)) trash.Add(spare.Pop());
        }

        void Clear()
        {
            trash.AddRange(cache);
            trash.AddRange(spare);
            if (held != null) trash.Add(held);
            cache.Clear(); spare.Clear();
            current = held = null;
            jumping = false;
        }

        /// <summary>Suelta los descartados. Se llama sin el candado.</summary>
        void Sweep()
        {
            Frame[] old;
            lock (sync)
            {
                if (trash.Count == 0) return;
                old = trash.FindAll(f => f != drawing).ToArray();
                trash.RemoveAll(f => f != drawing);
            }
            foreach (var f in old) f.Free();
        }

        /// <summary>Un fotograma ya visto para volver a llenarlo, o null.</summary>
        Frame Reuse()
        {
            lock (sync)
            {
                if (spare.Count == 0) return null;
                var f = spare.Pop();
                if (f != drawing) return f;
                var other = spare.Count > 0 ? spare.Pop() : null;
                spare.Push(f);
                return other;
            }
        }

        // ---- Hilo que decodifica ----
        IVideoSource reader;
        bool Interrupted { get { lock (sync) return quit || opening || seekTo >= 0; } }

        void Decode()
        {
            while (true)
            {
                int job = 0, wait = -1;
                long target = 0;
                Sweep();
                lock (sync)
                {
                    if (quit) break;
                    if (opening) job = 1;
                    else if (loaded && hasVideo)
                    {
                        int i = Index, ahead = cache.Count - i - 1;
                        bool rest = hidden && playing;
                        if (ahead <= Ahead / 2) filling = true; else if (ahead >= Ahead) filling = false;
                        if (seekTo >= 0) { job = 2; target = seekTo; seekTo = -1; jumping = true; }
                        else if (rest) job = 0;
                        else if (stepping && i < MaxBehind / 3 && !start) job = 3;
                        else if (aligned && !end && filling) job = 4;
                        else if (!aligned && !end && (playing || ahead < MaxAhead))
                        {
                            // Volver a colocar el lector cuesta decodificar un tramo: mejor cuando se deja de tocar la tecla.
                            int still = unchecked(Environment.TickCount - steppedAt);
                            if (playing || ahead < 3 || still > 200) job = 5; else wait = 210 - still;
                        }
                        if (job == 0) Trim();
                    }
                }
                try
                {
                    if (job == 0) decodeWake.WaitOne(wait);
                    else if (job == 1) OpenFile();
                    else if (job == 2) Jump(target);
                    else if (job == 3) ReadBack();
                    else ReadNext(job == 5);
                }
                catch (Exception e) { Fail(e); }
            }
            if (reader != null) reader.Dispose();
        }

        void OpenFile()
        {
            string file;
            int v;
            lock (sync)
            {
                file = path; v = version;
                opening = hasVideo = false;
                Clear();
            }
            Sweep();
            if (reader != null) { reader.Dispose(); reader = null; }
            if (Folder.IsAudio(file))
            {
                new FileStream(Folder.Reach(file), FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete).Dispose(); // si no se puede leer, que se sepa por que
                lock (sync) if (v == version) { noVideo = true; OnlySound(); }
                return;
            }
            NoDecoder missing = null;
            try { reader = new Reader(file, true, canvas.Manager); }
            catch (NoDecoder e) { missing = e; }
            catch (Exception e)
            {
                if (Marshal.GetHRForException(e) != Reader.NoStream) throw;
                lock (sync) if (v == version) { noVideo = true; OnlySound(); }
                return;
            }
            Frame f = null;
            if (missing == null)
                try { f = Read(); }
                catch (COMException e) { missing = new NoDecoder(e.ErrorCode, reader.Codec); } // Windows decia que podia
            if (missing != null)
            {
                if (reader != null) { reader.Dispose(); reader = null; }
                Func<bool> stop = delegate { lock (sync) return quit || opening; };
                reader = FfmpegVideo.Open(file, missing, true, stop); // con ffmpeg, si esta
                try { f = Read(); }
                catch (COMException)
                {
                    if (!reader.Format.Deep) throw;
                    reader.Dispose(); reader = null;
                    reader = FfmpegVideo.Open(file, missing, false, stop);
                    f = Read();
                }
            }
            lock (sync)
            {
                if (v != version || quit) { if (f != null) f.Free(); return; }
                if (f == null) Com.Check(unchecked((int)0xC00D36C4)); // no hay ni un fotograma
                format = reader.Format;
                duration = Math.Max(duration, reader.Duration);
                cache.Add(f);
                current = f;
                aligned = start = true; end = false;
                hasVideo = loaded = true; waiting = false; dirty = true; jump++;
                firstFrame = f.Time;
                SetClock(f.Time);
                Post(delegate { if (Ready != null) Ready(); });
            }
            Wake();
        }

        /// <summary>Cuando empieza la imagen. Devuelve false mientras no se sabe; -1 si no hay o ya se ha abierto otro archivo.</summary>
        public bool FirstFrame(int v, out long time)
        {
            lock (sync)
            {
                bool gone = quit || v != version || noVideo || !playing && !loaded;
                time = gone ? -1 : firstFrame;
                return gone || loaded;
            }
        }

        /// <summary>El hilo del sonido avisa de si el archivo tiene audio.</summary>
        public void SoundOpened(int v, bool ok, long length, string unheard)
        {
            lock (sync)
            {
                if (v != version) return;
                soundKnown = true; hasAudio = ok;
                if (ok) duration = Math.Max(duration, length);
                if (unheard != null) Post(delegate { if (Unheard != null) Unheard(unheard); });
                OnlySound();
            }
        }
        /// <summary>Hasta donde se sabe que llega el sonido, cuando no hay imagen.</summary>
        /// <param name="sure">Ya se ha visto el final.</param>
        public void SoundLength(int v, long length, bool sure)
        {
            lock (sync)
            {
                if (v != version || !noVideo || !playing || length == duration || length < duration && !sure) return;
                duration = Math.Max(length, Clock);
            }
            drawWake.Set();
        }
        void OnlySound()
        {
            if (!noVideo || !soundKnown || loaded) return;
            if (!hasAudio) { Fail(Marshal.GetExceptionForHR(unchecked((int)0xC00D36C4))); return; }
            loaded = true; waiting = false; format = null; jump++;
            SetClock(0);
            Wake();
            Post(delegate { if (Ready != null) Ready(); });
        }

        /// <summary>El siguiente fotograma del lector, ya copiado, o null al final.</summary>
        Frame Read()
        {
            while (true)
            {
                long time, length;
                IntPtr sample = reader.Read(out time);
                if (sample == IntPtr.Zero) return null;
                try
                {
                    if (getDuration.On(sample)(sample, out length) < 0 || length <= 0) length = reader.Format.FrameTime;
                    if (time + length <= 0) continue; // un clip cortado trae fotogramas de antes, que no se ven
                    var f = canvas.Keep(sample, reader.Format, Reuse());
                    f.Time = time; f.End = time + length;
                    if (reader.Format != format)
                        lock (sync)
                            if (loaded && hasVideo) { format = reader.Format; Post(delegate { if (Resized != null) Resized(); }); }
                    return f;
                }
                finally { Marshal.Release(sample); }
            }
        }
        readonly Slot<OutLongFn> getDuration = new Slot<OutLongFn>(37);

        /// <summary>En algunos archivos, como los .ts, Windows cae despues de donde se le pide: se vuelve a probar desde mas atras.</summary>
        const long Farther = 20000000;

        void ReadNext(bool align)
        {
            long after = long.MinValue;
            if (align)
            {
                lock (sync) after = cache[cache.Count - 1].Time;
                reader.Seek(after);
            }
            Frame f = Read();
            for (long from = after, back = Farther; align && from > 0 && (f == null || f.Time > after); back *= 4)
            {
                if (f != null) lock (sync) spare.Push(f);
                if (Interrupted) return;
                reader.Seek(from = Math.Max(0, from - back));
                f = Read();
            }
            for (; f != null && f.Time <= after; f = Read())
            {
                lock (sync) spare.Push(f);
                if (Interrupted) return;
            }
            bool late;
            lock (sync)
            {
                late = starved || cache[cache.Count - 1] == current; // el que dibuja no sabia cuando venia el siguiente
                if (f == null) end = true; else cache.Add(f);
                aligned = true;
                if (starved) { starved = waiting = false; SetClock(clock); sound.Wake(); }
                Moving();
                Trim();
                late |= dirty;
            }
            if (late) drawWake.Set();
        }

        void Moving()
        {
            if (steps == 0) return;
            TakeSteps();
            Post(delegate { if (Moved != null) Moved(); });
        }

        void Jump(long target)
        {
            lock (sync)
            {
                if (held == null) { held = current; cache.Remove(current); }
                foreach (var f in cache) spare.Push(f);
                cache.Clear();
                aligned = true; end = start = false;
            }
            // Si alli ya no queda imagen (el sonido puede durar mas), se busca el ultimo fotograma desde mas atras.
            for (long from = target, back = Farther; ; back *= 4)
            {
                reader.Seek(from);
                lock (sync) end = false;
                bool found = false, late = false;
                while (!found)
                {
                    if (Interrupted) return; // ya se quiere ir a otro sitio
                    Frame f = Read();
                    lock (sync)
                    {
                        if (f == null) { end = true; break; }
                        if (cache.Count == 0 && f.Time > target && from > 0) { spare.Push(f); late = true; break; }
                        cache.Add(f);
                        found = f.End > (waiting ? target : Math.Max(target, Clock));
                        for (int max = waiting ? MaxBehind : Math.Max(MaxBehind, Ahead); !found && cache.Count > max;) { spare.Push(cache[0]); cache.RemoveAt(0); }
                    }
                }
                if (!late && (cache.Count > 0 || from == 0)) break;
                from = Math.Max(0, target - back);
            }
            lock (sync)
            {
                if (seekTo >= 0 || opening) return;
                if (cache.Count == 0) cache.Add(held); else spare.Push(held);
                held = null; jumping = false;
                if (waiting) { waiting = false; SetClock(target); }
                long now = Clock;
                int i = 0;
                while (i + 1 < cache.Count && cache[i + 1].Time <= now) i++;
                current = cache[i];
                dirty = true;
                Moving();
            }
            Wake();
        }

        /// <summary>Consigue fotogramas anteriores a los guardados. Hay que decodificar desde el fotograma clave previo.</summary>
        void ReadBack()
        {
            Frame first;
            int want;
            lock (sync) { first = cache[0]; aligned = end = false; want = MaxBehind * 2 / 3; }
            long from = Math.Max(0, first.Time - want * reader.Format.FrameTime);
            var found = new List<Frame>();
            Frame f;
            bool stop = false, dropped = false;
            for (long back = Farther; ; back *= 4)
            {
                reader.Seek(from);
                while (!(stop = Interrupted) && (f = Read()) != null)
                {
                    if (f.Time >= first.Time) { lock (sync) spare.Push(f); break; }
                    found.Add(f);
                    if (found.Count > want) { lock (sync) spare.Push(found[0]); found.RemoveAt(0); dropped = true; }
                }
                if (stop || found.Count > 0 || from == 0) break;
                from = Math.Max(0, from - back);
            }
            lock (sync)
            {
                if (stop) { foreach (var x in found) spare.Push(x); return; }
                cache.InsertRange(0, found);
                start = found.Count == 0 || from == 0 && !dropped;
                Moving();
                Trim();
            }
            drawWake.Set();
        }

        // ---- Hilo que dibuja ----
        [DllImport("kernel32.dll")] static extern IntPtr CreateWaitableTimerExW(IntPtr a, IntPtr name, uint flags, uint access);
        [DllImport("kernel32.dll")] static extern bool SetWaitableTimer(SafeWaitHandle h, ref long due, int period, IntPtr f, IntPtr arg, bool resume);

        void Draw()
        {
            // Temporizador de alta precision; el normal de Windows puede irse 15 ms, un fotograma entero.
            var alarm = new AutoResetEvent(false);
            IntPtr h = CreateWaitableTimerExW(IntPtr.Zero, IntPtr.Zero, 2, 0x1F0003);
            if (h != IntPtr.Zero) { alarm.SafeWaitHandle.Dispose(); alarm.SafeWaitHandle = new SafeWaitHandle(h, true); }
            var both = new WaitHandle[] { drawWake, alarm };
            while (true)
            {
                long next = long.MaxValue; // cuando hay que volver a mirar
                RectangleF where;
                lock (sync)
                {
                    if (quit) break;
                    if (loaded && Running)
                    {
                        long wait = Advance();
                        if (wait >= 0) next = Now + wait;
                    }
                    if (dirty && !hidden) { drawing = current; dirty = false; }
                    where = view;
                }
                if (drawing != null)
                {
                    // Sin esperar al monitor: a x4 hay mas fotogramas que refrescos y se quedaria todo parado.
                    bool shown = true;
                    try { shown = canvas.Draw(drawing, where); }
                    catch (Exception e) { Fail(e); }
                    lock (sync) { drawing = null; if (!shown) dirty = true; }
                    if (!shown) next = Math.Min(next, Now + Retry);
                }
                if (next == long.MaxValue) drawWake.WaitOne();
                else if (h == IntPtr.Zero) drawWake.WaitOne((int)Math.Max(0, (next - Now) / 10000));
                else
                {
                    long due = -Math.Max(1, next - Now);
                    SetWaitableTimer(alarm.SafeWaitHandle, ref due, 0, IntPtr.Zero, IntPtr.Zero, false);
                    WaitHandle.WaitAny(both);
                }
            }
            alarm.Dispose();
        }

        /// <summary>Elige el fotograma que toca ahora. Devuelve cuanto falta para el siguiente, o -1 si hay que esperar un aviso.</summary>
        long Advance()
        {
            long now = Clock, last = duration;
            if (hasVideo && !hidden)
            {
                if (jumping || seekTo >= 0) return -1; // se esta buscando la imagen sin parar el sonido
                int i = Index, to = i;
                if (i < 0) return -1;
                while (to + 1 < cache.Count && cache[to + 1].Time <= now) to++;
                if (to != i)
                {
                    current = cache[to]; dirty = true;
                    if (cache.Count - to - 1 <= Ahead / 2) decodeWake.Set();
                }
                if (to + 1 < cache.Count) return (long)((cache[to + 1].Time - now) / rate);
                if (!(end && aligned))
                {
                    if (now < current.End) return (long)((current.End - now) / rate);
                    // La grafica no da abasto: el reloj espera, en vez de seguir sin imagen.
                    SetClock(now);
                    waiting = starved = true;
                    decodeWake.Set(); sound.Wake();
                    return -1;
                }
                last = hasAudio ? Math.Max(current.End, duration) : current.End;
            }
            if (now < last) return (long)((last - now) / rate);
            playing = false; ended = true;
            SetClock(duration);
            sound.Wake();
            Post(delegate { if (Ended != null) Ended(); });
            return -1;
        }

        // ---- Avisos ----
        void Fail(Exception e)
        {
            int hr = Marshal.GetHRForException(e);
            string codec = e is NoDecoder ? ((NoDecoder)e).Codec : null;
            lock (sync)
            {
                if (opening) return; // era del archivo anterior
                loaded = playing = false;
                Post(delegate { if (Failed != null) Failed(hr, codec); });
            }
        }
        /// <summary>Con el estado protegido, para que el aviso quede unido al archivo del que habla.</summary>
        void Post(Action a)
        {
            int v = version; // si mientras tanto se abre otro, el aviso ya no vale
            ui.Post(delegate { if (!quit && v == version) a(); }, null);
        }

        /// <summary>Hay un ffmpeg con el archivo abierto: mientras siga, Windows no deja borrarlo.</summary>
        public bool HoldsFile { get { return reader is FfmpegVideo || sound.UsesFfmpeg; } }

        public void Dispose()
        {
            lock (sync) quit = true;
            Wake();
            sound.Join();
            if (!decoder.Join(3000) | !drawer.Join(3000)) return; // sigue usando la grafica: soltarla cerraria el programa
            lock (sync) Clear();
            Sweep();
            canvas.Dispose();
        }
    }
}
