using System;
using System.Runtime.InteropServices;
using System.Threading;

namespace Vistazo
{
    /// <summary>
    /// Reproduce el sonido siguiendo el reloj del motor. Guarda el audio ya decodificado de alrededor de la posicion
    /// actual, y por eso pausar, seguir o cambiar de velocidad no obliga a volver a leer nada.
    /// </summary>
    class Sound
    {
        delegate int ActivateFn(IntPtr self, ref Guid iid, uint context, IntPtr p, out IntPtr o);
        delegate int DefaultFn(IntPtr self, int flow, int role, out IntPtr device);
        delegate int InitFn(IntPtr self, int mode, uint flags, long buffer, long period, byte[] format, IntPtr session);
        delegate int SetEventFn(IntPtr self, IntPtr handle);
        delegate int ServiceFn(IntPtr self, ref Guid iid, out IntPtr o);
        delegate int GetBufferFn(IntPtr self, uint frames, out IntPtr data);
        delegate int ReleaseFn(IntPtr self, uint frames, uint flags);

        [DllImport("ole32.dll")] static extern int CoCreateInstance(ref Guid cls, IntPtr outer, uint context, ref Guid iid, out IntPtr o);
        [DllImport("avrt.dll", CharSet = CharSet.Unicode)] static extern IntPtr AvSetMmThreadCharacteristicsW(string task, ref uint index);

        readonly Engine engine;
        readonly Thread thread;
        readonly AutoResetEvent wake = new AutoResetEvent(false), ready = new AutoResetEvent(false);
        readonly WaitHandle[] both;

        public Sound(Engine engine)
        {
            this.engine = engine;
            both = new WaitHandle[] { wake, ready };
            thread = new Thread(Run) { IsBackground = true, Priority = ThreadPriority.Highest };
            thread.SetApartmentState(ApartmentState.MTA);
            thread.Start();
        }
        public void Wake() { wake.Set(); }
        public void Join() { wake.Set(); thread.Join(3000); }

        ISoundSource reader;
        public bool UsesFfmpeg { get { return reader is FfmpegSound; } }
        int channels, hz, opened;

        void Run()
        {
            uint task = 0;
            AvSetMmThreadCharacteristicsW("Audio", ref task); // prioridad de audio, para que no haya cortes
            int jump = 0;
            while (true)
            {
                var s = engine.Look();
                if (s.Quit) break;
                try
                {
                    if (s.Version != opened)
                    {
                        opened = s.Version;
                        Silence();
                        CloseDevice();
                        if (reader != null) { reader.Dispose(); reader = null; }
                        string unheard = null;
                        try { reader = Open(s.Path, FirstFrame); Restart(); }
                        catch (NoDecoder e) { reader = null; unheard = e.Codec; }
                        catch (Exception) { reader = null; } // sin audio, o el archivo no se puede leer
                        engine.SoundOpened(opened, reader != null, reader == null ? 0 : reader.Duration, unheard);
                        if (reader != null) OpenDevice();
                        continue;
                    }
                    if (reader == null) { wake.WaitOne(); continue; }
                    if (s.Jump != jump) { jump = s.Jump; Silence(); }
                    if (!s.Run) Silence();
                    if (!s.Run && reader is FfmpegSound && wake.WaitOne(250)) continue; // cada salto lanza un programa: mejor cuando se deja de tocar
                    if (!s.Run || s.Volume <= 0) { Silence(); Fill(s, 0.4 * Fast(s)); wake.WaitOne(s.Run && s.Alone ? 200 : -1); continue; }
                    Fill(s, 0.1 * Fast(s)); // lo justo para sonar ya
                    if (client == IntPtr.Zero && !OpenDevice()) { wake.WaitOne(500); continue; } // sin altavoces: el video sigue igual
                    Feed(s);
                    if (Left(s) < 0.25 * Fast(s)) Fill(s, 0.6 * Fast(s)); // y luego por tandas, que gasta menos
                    WaitHandle.WaitAny(both, 100);
                }
                catch (Exception)
                {
                    // Un tramo dañado no debe parar el video.
                    Silence(); CloseDevice();
                    wake.WaitOne(200);
                }
            }
            Silence();
            CloseDevice();
            if (reader != null) reader.Dispose();
        }

        /// <summary>Con Windows y, si no conoce el formato, con ffmpeg, si esta.</summary>
        /// <param name="picture">Cuando empieza la imagen, o -1 si no hay.</param>
        static ISoundSource Open(string path, Func<long> picture)
        {
            bool alone = Folder.IsAudio(path);
            string ffmpeg = null; // solo se busca si hace falta
            if (!alone || !Folder.IsForeign(path))
                try { return new Reader(path, false, IntPtr.Zero); }
                catch (Exception e)
                {
                    if (!alone && !(e is NoDecoder)) throw; // un video sin sonido, por ejemplo
                    if ((ffmpeg = Ffmpeg.Find()) == null) throw;
                }
            if ((ffmpeg = ffmpeg ?? Ffmpeg.Find()) == null) throw new NotSupportedException();
            long unused, first = alone || Mp4.Shift(path, false, out unused) ? -1 : picture();
            return new FfmpegSound(ffmpeg, path, !alone, first);
        }
        long FirstFrame()
        {
            long time;
            while (!engine.FirstFrame(opened, out time)) wake.WaitOne(50);
            return time;
        }

        // ---- Audio decodificado: un tramo seguido alrededor de la posicion ----
        float[] data;
        long first;      // numero de la primera muestra guardada, desde el principio del video; -1 si aun no hay
        long lowest;     // desde donde se sabe lo que suena: antes de la primera muestra puede haber silencio
        int count;
        float[] piece = new float[0];

        void Restart()
        {
            channels = reader.Format.Channels; hz = reader.Format.Hz;
            data = new float[hz * 4 * channels];
            count = 0; first = -1; lowest = 0;
            hop = hz * 24 / 1000; fade = hz * 10 / 1000; reach = hz * 12 / 1000;
            grain = new float[hop * channels]; tail = new float[fade * channels];
            monoTail = new float[fade]; mono = new float[fade + 2 * reach];
            pending = 0;
        }

        static double Fast(Engine.State s) { return Math.Max(1, s.Rate); }
        /// <summary>Segundos ya decodificados por delante.</summary>
        double Left(Engine.State s) { return reader.End ? double.MaxValue : (first + count - Samples(s.At(Engine.Now))) / (double)hz; }

        void Fill(Engine.State s, double ahead)
        {
            long pos = Samples(s.At(Engine.Now)), need = pos + (long)(hz * ahead);
            long target = 0, back = 0;
            if (pos < lowest - hz / 20 || first >= 0 && pos > first + count + hz && !reader.End) // lejos de lo guardado: saltar
            {
                lowest = target = Math.Max(0, pos - hz * 6 / 100);
                reader.Seek(lowest * 10000000 / hz);
                count = 0; first = -1;
            }
            while (!reader.End && (first < 0 || first + count < need))
            {
                long time;
                int n = reader.ReadSound(ref piece, out time) / reader.Format.Channels;
                if (n == 0) break;
                if (reader.Format.Channels != channels || reader.Format.Hz != hz) // cambia a mitad, como en la tele grabada
                {
                    Silence(); CloseDevice(); Restart();
                    pos = Samples(s.At(Engine.Now)); need = pos + (long)(hz * ahead);
                    target = 0; first = Samples(time); lowest = Math.Min(pos, first); // lo que faltaba del formato anterior se pierde: es menos de un segundo
                }
                long at = Samples(time);
                if (first < 0)
                {
                    // Los FLAC caen algo despues de donde se pide: se vuelve a saltar, desde mas atras.
                    if (at > target + hz / 50 && back < hz * 8 && target > 0)
                    {
                        back = back * 2 + hz;
                        reader.Seek(Math.Max(0, target - back) * 10000000 / hz);
                        if (target <= back) target = 0;
                        continue;
                    }
                    first = at; lowest = Math.Min(lowest, at);
                }
                long gap = at - (first + count);
                if (gap >= hz * 2) { first = at; count = 0; } // un hueco largo en la pista
                else if (gap > hz / 50) Add(null, (int)gap, pos);
                Add(piece, n, pos);
            }
            if (first < 0) first = pos; // el sonido acaba antes que el video
            // Sin imagen manda el sonido, y lo que dice el archivo que dura puede ser una estimacion.
            if (s.Alone && s.Run) engine.SoundLength(opened, (long)((first + count) * 10000000.0 / hz), reader.End);
        }

        void Add(float[] from, int n, long pos)
        {
            int size = data.Length / channels;
            n = Math.Min(n, size);
            if (count + n > size)
            {
                // Se tira lo ya escuchado, dejando un poco por si se retrocede.
                int drop = (int)Math.Max(count + n - size, Math.Min(count, pos - hz / 2 - first));
                drop = Math.Min(drop, count);
                Buffer.BlockCopy(data, drop * channels * 4, data, 0, (count - drop) * channels * 4);
                first += drop; count -= drop; lowest = first;
            }
            if (from == null) Array.Clear(data, count * channels, n * channels);
            else Buffer.BlockCopy(from, 0, data, count * channels * 4, n * channels * 4);
            count += n;
        }
        long Samples(long time) { return (long)(time / 10000000.0 * hz); }

        // ---- Velocidad sin cambiar el tono (WSOLA) ----
        // El sonido se arma con trozos de 24 ms fundidos entre si. Cada uno se toma de donde manda el reloj, corrido hasta
        // 12 ms para que la onda empalme con la anterior. A x1 los trozos son consecutivos y queda igual que el original.
        int hop, fade, reach, pending;
        long last = long.MinValue; // donde empieza el trozo anterior
        float[] grain, tail, monoTail, mono;

        void Next(long wanted, bool natural)
        {
            bool fresh = last == long.MinValue;
            long next = last + hop, start = wanted;
            if (!fresh)
            {
                Copy(next, tail);
                start = natural && Math.Abs(wanted - next) < hz / 25 ? next : Match(wanted, next);
            }
            Copy(start, grain);
            if (fresh || start != next)
                for (int i = 0, k = 0; i < fade; i++)
                {
                    float up = (i + 0.5f) / fade, down = fresh ? 0 : 1 - up;
                    for (int c = 0; c < channels; c++, k++) grain[k] = grain[k] * up + (fresh ? 0 : tail[k] * down);
                }
            last = start;
            pending = hop;
        }

        void Copy(long from, float[] to)
        {
            int n = to.Length / channels;
            long a = Math.Max(from, first), b = Math.Min(from + n, first + count);
            if (a != from || b != from + n) Array.Clear(to, 0, to.Length);
            if (b > a) Buffer.BlockCopy(data, (int)(a - first) * channels * 4, to, (int)(a - from) * channels * 4, (int)(b - a) * channels * 4);
        }

        /// <summary>El comienzo, cerca de donde toca, que mejor continua lo que estaba sonando.</summary>
        long Match(long wanted, long next)
        {
            Mono(next, monoTail); Mono(wanted - reach, mono);
            int best = reach;
            double top = double.MinValue;
            for (int shift = 0; shift <= 2 * reach; shift += 4) Try(shift, 4, ref best, ref top); // primero a grandes rasgos
            int near = best;
            top = double.MinValue;
            for (int shift = Math.Max(0, near - 4); shift <= Math.Min(2 * reach, near + 4); shift++) Try(shift, 1, ref best, ref top);
            return wanted - reach + best;
        }
        void Try(int shift, int step, ref int best, ref double top)
        {
            double sum = 0, power = 1e-6;
            for (int i = 0; i < fade; i += step) { float v = mono[shift + i]; sum += v * monoTail[i]; power += v * v; }
            double score = sum / Math.Sqrt(power);
            if (score > top) { top = score; best = shift; }
        }
        void Mono(long from, float[] to)
        {
            for (int i = 0; i < to.Length; i++)
            {
                long at = from + i - first;
                float v = 0;
                if (at >= 0 && at < count) for (int c = 0, k = (int)at * channels; c < channels; c++) v += data[k + c];
                to[i] = v;
            }
        }

        // ---- Salida de Windows (WASAPI) ----
        IntPtr client, render;
        uint capacity;
        long latency;
        bool started;
        float gain;
        float[] block = new float[0];
        string deviceId;
        int checkedAt;
        readonly Slot<OutIntFn> padding = new Slot<OutIntFn>(6);
        readonly Slot<GetBufferFn> getBuffer = new Slot<GetBufferFn>(3);
        readonly Slot<ReleaseFn> releaseBuffer = new Slot<ReleaseFn>(4);

        void Feed(Engine.State s)
        {
            if (unchecked(Environment.TickCount - checkedAt) > 1000)
            {
                checkedAt = Environment.TickCount;
                if (DefaultDevice() != deviceId) { CloseDevice(); if (!OpenDevice()) return; } // se han conectado unos cascos, por ejemplo
            }
            uint queued;
            Com.Check(padding.On(client)(client, out queued));
            int n = (int)Math.Min(hz * 25 / 1000, capacity) - (int)queued; // 25 ms en cola: poco retraso y sin cortes
            if (n <= 0) return;
            if (block.Length < n * channels) block = new float[n * channels];
            for (int done = 0; done < n;)
            {
                if (pending == 0)
                {
                    double ahead = (queued + done) / (double)hz + latency / 10000000.0; // cuanto falta para que se oiga
                    Next(Samples(s.At(Engine.Now)) + (long)(ahead * s.Rate * hz), s.Rate == 1);
                }
                int take = Math.Min(pending, n - done), at = (hop - pending) * channels, k = done * channels;
                for (int i = 0; i < take; i++)
                {
                    gain += (s.Volume - gain) * 0.01f; // sin chasquidos al mover el volumen
                    for (int c = 0; c < channels; c++) block[k++] = grain[at++] * gain;
                }
                pending -= take; done += take;
            }
            IntPtr p;
            Com.Check(getBuffer.On(render)(render, (uint)n, out p));
            Marshal.Copy(block, 0, p, n * channels);
            Com.Check(releaseBuffer.On(render)(render, (uint)n, 0));
            if (!started) { Com.Check(new Slot<SelfFn>(10).On(client)(client)); started = true; }
        }

        /// <summary>Callar ya, sin que suene lo que quedaba en cola.</summary>
        void Silence()
        {
            pending = 0; last = long.MinValue;
            if (!started) return;
            started = false;
            new Slot<SelfFn>(11).On(client)(client);
            new Slot<SelfFn>(12).On(client)(client);
        }

        bool OpenDevice()
        {
            CloseDevice();
            IntPtr list = IntPtr.Zero, device = IntPtr.Zero;
            try
            {
                Guid cls = new Guid("bcde0395-e52f-467c-8e3d-c4579291692e"), iid = new Guid("a95664d2-9614-4f35-a746-de8db63617e6"),
                    audio = new Guid("1cb9ad4c-dbfa-4c32-b178-c2f568a703b2"), output = new Guid("f294acfc-3146-4483-a7bf-addca7c260e2");
                if (CoCreateInstance(ref cls, IntPtr.Zero, 23, ref iid, out list) < 0) return false;
                if (new Slot<DefaultFn>(4).On(list)(list, 0, 1, out device) < 0) return false;
                Com.Check(new Slot<ActivateFn>(3).On(device)(device, ref audio, 23, IntPtr.Zero, out client));
                // Compartido, por eventos, y que Windows convierta al formato del dispositivo.
                Com.Check(new Slot<InitFn>(3).On(client)(client, 0, 0x88040000, 400000, 0, WaveFormat(), IntPtr.Zero));
                Com.Check(new Slot<OutIntFn>(4).On(client)(client, out capacity));
                new Slot<OutLongFn>(5).On(client)(client, out latency);
                Com.Check(new Slot<SetEventFn>(13).On(client)(client, ready.SafeWaitHandle.DangerousGetHandle()));
                Com.Check(new Slot<ServiceFn>(14).On(client)(client, ref output, out render));
                deviceId = DefaultDevice();
                checkedAt = Environment.TickCount;
                return true;
            }
            catch (Exception) { CloseDevice(); return false; }
            finally { Com.Free(ref device); Com.Free(ref list); }
        }

        static string DefaultDevice()
        {
            IntPtr list = IntPtr.Zero, device = IntPtr.Zero, id;
            Guid cls = new Guid("bcde0395-e52f-467c-8e3d-c4579291692e"), iid = new Guid("a95664d2-9614-4f35-a746-de8db63617e6");
            try
            {
                if (CoCreateInstance(ref cls, IntPtr.Zero, 23, ref iid, out list) < 0) return null;
                if (new Slot<DefaultFn>(4).On(list)(list, 0, 1, out device) < 0 || new Slot<OutPtrFn>(5).On(device)(device, out id) < 0) return null;
                string s = Marshal.PtrToStringUni(id);
                Marshal.FreeCoTaskMem(id);
                return s;
            }
            finally { Com.Free(ref device); Com.Free(ref list); }
        }

        byte[] WaveFormat()
        {
            var b = new byte[40]; // WAVEFORMATEXTENSIBLE, muestras float
            Action<int, int, int> put = (at, size, v) => Array.Copy(BitConverter.GetBytes(v), 0, b, at, size);
            put(0, 2, 0xFFFE); put(2, 2, channels); put(4, 4, hz); put(8, 4, hz * channels * 4); put(12, 2, channels * 4); put(14, 2, 32); put(16, 2, 22); put(18, 2, 32);
            uint mask = reader.Format.Mask != 0 ? reader.Format.Mask : channels == 1 ? 4u : channels == 2 ? 3u : channels == 6 ? 0x3Fu : channels == 8 ? 0x63Fu : 0;
            put(20, 4, (int)mask);
            new Guid("00000003-0000-0010-8000-00aa00389b71").ToByteArray().CopyTo(b, 24);
            return b;
        }

        void CloseDevice() { started = false; Com.Free(ref render); Com.Free(ref client); }
    }
}
