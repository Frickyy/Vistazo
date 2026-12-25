using System;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Threading;
using Microsoft.Win32.SafeHandles;

namespace Vistazo
{
    /// <summary>De donde sale la imagen: de Windows o, si le falta el decodificador, de ffmpeg. Los tiempos van en unidades de 100 ns.</summary>
    interface IVideoSource : IDisposable
    {
        Format Format { get; }
        long Duration { get; }
        /// <summary>Nombre del codec, o null si no se sabe.</summary>
        string Codec { get; }
        /// <summary>El siguiente fotograma, o cero al llegar al final. Hay que soltarlo antes de pedir otro.</summary>
        IntPtr Read(out long time);
        /// <summary>Salta a ese tiempo o a algo antes.</summary>
        void Seek(long time);
    }

    /// <summary>
    /// Imagen decodificada por ffmpeg: por una tuberia llegan los fotogramas y por otra el tiempo de cada uno. Aunque decodifica
    /// la grafica, gasta mucho mas que Windows (la imagen baja a la memoria y vuelve a subir): es solo para lo que Windows no
    /// puede abrir. Para saltar se vuelve a lanzar desde el sitio nuevo.
    /// </summary>
    class FfmpegVideo : IVideoSource
    {
        delegate int LockFn(IntPtr self, out IntPtr data, out uint max, out uint length);
        delegate int LengthFn(IntPtr self, uint length);
        delegate int AddFn(IntPtr self, IntPtr buffer);
        [DllImport("mfplat.dll")] static extern int MFCreateSample(out IntPtr sample);
        [DllImport("mfplat.dll")] static extern int MFCreateMemoryBuffer(uint size, out IntPtr buffer);
        [DllImport("kernel32.dll")] static extern bool ReadFile(SafePipeHandle pipe, IntPtr to, int size, out int read, IntPtr overlapped);

        readonly string program, path;
        readonly System.Threading.Timer watch; // corta a ffmpeg si se queda colgado o si ya no hace falta
        readonly Func<bool> stop;
        int since;                             // desde cuando se lo espera
        readonly long shift;                   // de los tiempos escritos en el archivo a los de Windows, que es quien lleva el sonido
        long origin;                           // el primer tiempo escrito en el archivo: ffmpeg salta contando desde ahi
        IntPtr sample, buffer;                 // siempre el mismo: el motor lo copia a la grafica antes de pedir otro
        int size;                              // bytes por fotograma
        int step;                              // se muestra uno de cada tantos
        bool card = true;                      // que decodifique la grafica
        Process process;
        NamedPipeServerStream pipe;            // los fotogramas; con la salida normal, de 4 KB, un video 4K no llega a tiempo

        public Format Format { get; private set; }
        public long Duration { get; private set; }
        public string Codec { get; private set; }

        /// <summary>Lo abre con ffmpeg o, si no esta o tampoco puede, vuelve a lanzar el fallo de Windows.</summary>
        /// <param name="deep">Con false, los videos de 10 bits se pasan a 8: hay graficas que no los admiten.</param>
        /// <param name="stop">Si ya no hace falta. Se pregunta desde otro hilo.</param>
        public static FfmpegVideo Open(string path, NoDecoder failure, bool deep, Func<bool> stop)
        {
            string ffmpeg = Ffmpeg.Find();
            if (ffmpeg == null) throw failure;
            try { return new FfmpegVideo(ffmpeg, path, failure.Codec, deep, stop); }
            catch (Exception) { throw failure; }
        }

        FfmpegVideo(string program, string path, string codec, bool deep, Func<bool> stop)
        {
            this.program = program; this.path = path; this.stop = stop;
            Codec = codec;
            watch = new System.Threading.Timer(delegate { if (stop() || unchecked(Environment.TickCount - since) > 10000) Kill(); });
            try
            {
                long sound = ReadInfo(deep), heard, unused;
                if (Duration <= 0) Duration = Measure();
                // En MP4 los dos cuentan igual. Si el sonido no lo lleva Windows, se cuenta desde cero: la television empieza en cualquier hora.
                if (!Mp4.Shift(path, true, out unused)) shift = sound != long.MinValue && WindowsSound(out heard) ? heard - sound : -origin;
                CreateSample();
                Start(long.MinValue);
                if (!Fill())
                {
                    // Hay codecs, como AV1, que ffmpeg no pasa solo al procesador cuando la grafica no los conoce.
                    card = false;
                    Start(long.MinValue);
                    if (!Fill()) throw new COMException("ffmpeg no puede con este video", unchecked((int)0xC00D36C4));
                }
                ready = true;
            }
            catch { Dispose(); throw; }
        }

        // ---- Que dice ffmpeg del archivo ----
        /// <summary>Lee el formato y devuelve cuando empieza el sonido, o el minimo si no hay.</summary>
        long ReadInfo(bool deep)
        {
            var info = new ProcessStartInfo(program, "-hide_banner -nostdin -nostats -v info -protocol_whitelist file -copyts -i \"" + path + "\" -map 0:a:0? -vn -sn -dn -c copy -frames:a 1 -f framecrc -")
            { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
            string s, packet;
            using (var p = process = Process.Start(info))
            {
                Watch(true);
                s = p.StandardError.ReadToEnd();
                packet = p.StandardOutput.ReadToEnd(); // son unas pocas lineas: no puede llenar la tuberia mientras se lee la otra
                Watch(false);
                process = null;
            }

            Match m = Regex.Match(s, @"^\s*Duration: (\d+):(\d\d):(\d\d\.\d+)", RegexOptions.Multiline);
            if (m.Success) Duration = (long)((int.Parse(m.Groups[1].Value) * 3600 + int.Parse(m.Groups[2].Value) * 60 + Number(m.Groups[3])) * 10000000);
            m = Regex.Match(s, @"^\s*Duration: .*, start: (-?\d+\.\d+)", RegexOptions.Multiline);
            if (m.Success) origin = (long)(Number(m.Groups[1]) * 10000000);

            // Stream #0:0[0x1](und): Video: hevc (Main) (hvc1 / 0x31637668), yuv420p(tv, bt470bg/bt709/iec61966-2-1), 1920x1080 [SAR 1:1 DAR 16:9], 28750 kb/s, 60 fps, 60 tbr, 90k tbn
            m = Regex.Match(s, @"^\s*Stream #0:\d+.*?: Video: (?!.*\(attached pic\))(.*?), (\d+)x(\d+)(.*)$((?:\r?\n(?!\s*Stream #).*)*)", RegexOptions.Multiline);
            int w = m.Success ? int.Parse(m.Groups[2].Value) : 0, h = m.Success ? int.Parse(m.Groups[3].Value) : 0;
            if (w < 1 || h < 1 || w > 16384 || h > 16384) throw new COMException("No se sabe que tamaño tiene", unchecked((int)0xC00D36C4));
            string color = m.Groups[1].Value, rest = m.Groups[4].Value;
            Match pixel = Regex.Match(rest, @"SAR (\d+):(\d+)"), fps = Regex.Match(rest, @"([\d.]+) fps"), turn = Regex.Match(m.Groups[5].Value, @"rotation of (-?\d+(\.\d+)?) degrees");
            double wide = pixel.Success && Number(pixel.Groups[1]) > 0 && Number(pixel.Groups[2]) > 0 ? Number(pixel.Groups[1]) / Number(pixel.Groups[2]) : 1;
            var f = new Format { Coded = new Size(w + 1 & ~1, h + 1 & ~1), Deep = deep && Regex.IsMatch(color, @"\byuv420p10"), Turn = turn.Success ? ((int)Math.Round(-Number(turn.Groups[1]) / 90) % 4 + 4) % 4 : 0 };
            f.Picture = new Rectangle(Point.Empty, f.Coded);
            var shown = new Size(Math.Max(1, (int)Math.Round(w * wide)), h);
            f.Display = f.Turn % 2 == 0 ? shown : new Size(shown.Height, shown.Width);
            f.FrameTime = fps.Success && Number(fps.Groups[1]) > 0 ? (long)(10000000 / Number(fps.Groups[1])) : 333333;
            f.Field = Regex.IsMatch(color, "top first|bottom coded first") ? 1 : Regex.IsMatch(color, "bottom first|top coded first") ? 2 : 0; // "coded": se muestran al reves
            // Lo mismo que con Windows: si no lo dice, BT.709 en alta definicion y BT.601 en el resto.
            string matrix = Regex.Match(color, @"[(,] ?(bt709|bt470bg|smpte170m|smpte240m|fcc|bt2020)").Groups[1].Value;
            bool hd = matrix == "" ? h >= 720 || w >= 1280 : matrix != "bt470bg" && matrix != "smpte170m" && matrix != "fcc";
            f.Color = (hd ? 4u : 0u) | (Regex.IsMatch(color, @"\bpc\b|yuvj") ? 2u : 1u) << 4;
            Format = f;
            size = f.Coded.Width * f.Coded.Height * 3 / (f.Deep ? 1 : 2);
            // Por encima de 1 GB por segundo, como un 4K de 10 bits a 60, no se llega a mover todo y el sonido se cortaria: mejor saltear fotogramas.
            step = Math.Max(1, (int)Math.Ceiling(size / 100.0 / f.FrameTime));
            f.FrameTime *= step;

            Match unit = Regex.Match(packet, @"#tb 0: (\d+)/(\d+)"), row = Regex.Match(packet, @"^0,\s*-?\d+,\s*(-?\d+),", RegexOptions.Multiline);
            return unit.Success && row.Success ? Time(row.Groups[1], unit.Groups[1], unit.Groups[2]) : long.MinValue;
        }

        static double Number(Group g) { return double.Parse(g.Value, CultureInfo.InvariantCulture); }
        static long Time(Group count, Group unit, Group per) { return (long)Math.Round(Number(count) * Number(unit) / Number(per) * 10000000); }

        /// <summary>Lo que dura la imagen, para los archivos que no lo dicen, como los que graba un navegador: se recorren sin decodificar.</summary>
        long Measure()
        {
            var info = new ProcessStartInfo(program, "-nostdin -v quiet -protocol_whitelist file -copyts -i \"" + path + "\" -map 0:V:0 -c copy -f framecrc -")
            { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true };
            long last = origin;
            using (var p = process = Process.Start(info))
            {
                Watch(true);
                Match unit = null;
                for (string s; (s = p.StandardOutput.ReadLine()) != null;)
                {
                    if (s.StartsWith("#tb 0:")) unit = Regex.Match(s, @"(\d+)/(\d+)");
                    Match row = Regex.Match(s, @"^0,\s*-?\d+,\s*(-?\d+),");
                    if (row.Success && unit != null) last = Math.Max(last, Time(row.Groups[1], unit.Groups[1], unit.Groups[2]));
                }
                Watch(false);
                process = null;
            }
            return last - origin + Format.FrameTime / step;
        }

        /// <summary>Cuando empieza el sonido segun Windows. Devuelve false si no lo puede leer.</summary>
        bool WindowsSound(out long time)
        {
            time = 0;
            try
            {
                using (var r = new Reader(path, false, IntPtr.Zero))
                {
                    IntPtr first = r.Read(out time);
                    if (first == IntPtr.Zero) return false;
                    Marshal.Release(first);
                    return true;
                }
            }
            catch (Exception) { return false; }
        }

        void Watch(bool on)
        {
            since = Environment.TickCount;
            watch.Change(on ? 200 : Timeout.Infinite, on ? 200 : Timeout.Infinite);
        }

        // ---- Fotogramas ----
        void CreateSample()
        {
            Com.Check(MFCreateSample(out sample));
            Com.Check(MFCreateMemoryBuffer((uint)size, out buffer));
            Com.Check(new Slot<LengthFn>(6).On(buffer)(buffer, (uint)size));
            Com.Check(new Slot<AddFn>(42).On(sample)(sample, buffer));
        }

        /// <param name="time">Desde donde, en los tiempos de Windows; el minimo es el principio.</param>
        void Start(long time)
        {
            Close();
            if (stop()) return;
            time = time == long.MinValue ? 0 : time - shift - origin;
            string name = "vistazo-" + Guid.NewGuid().ToString("N");
            pipe = new NamedPipeServerStream(name, PipeDirection.In, 1, PipeTransmissionMode.Byte, PipeOptions.None, 1 << 22, 0);
            var info = new ProcessStartInfo(program, "-nostdin -v quiet -protocol_whitelist file " + (card ? "-hwaccel d3d11va " : "") + "-threads 4 -noautorotate -copyts "
                + (time > 0 ? "-ss " + (time / 10000000.0).ToString("0.######", CultureInfo.InvariantCulture) + " " : "") + "-i \"" + path + "\" -map 0:V:0 " + (step > 1 ? "-vf framestep=" + step + " " : "") + "-s "
                + Format.Coded.Width + "x" + Format.Coded.Height + " -pix_fmt " + (Format.Deep ? "p010le" : "nv12") + " -fps_mode passthrough -enc_time_base demux"
                + " -stats_enc_post pipe:1 -stats_enc_post_fmt \"{pts} {tb}\" -f rawvideo -y \\\\.\\pipe\\" + name)
            { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true };
            process = new Process { StartInfo = info, EnableRaisingEvents = true };
            // Si termina sin haber abierto la tuberia, se abre desde aqui: si no, se la esperaria para siempre.
            process.Exited += delegate { try { using (var c = new NamedPipeClientStream(".", name, PipeDirection.Out)) c.Connect(0); } catch (Exception) { } };
            process.Start();
        }

        long next;       // tiempo del fotograma que esta en el bufer
        bool ready;      // el del bufer todavia no se ha entregado

        /// <summary>Trae el siguiente fotograma al bufer. Devuelve false si no hay mas.</summary>
        bool Fill()
        {
            if (process == null) return false;
            IntPtr to;
            uint max, length;
            Com.Check(new Slot<LockFn>(3).On(buffer)(buffer, out to, out max, out length));
            Watch(true);
            try
            {
                if (!pipe.IsConnected) pipe.WaitForConnection();
                for (int done = 0, n; done < size; done += n)
                    if (!ReadFile(pipe.SafePipeHandle, to + done, size - done, out n, IntPtr.Zero) || n <= 0) return false;
                // ffmpeg anota el tiempo antes de mandar el fotograma: ya tiene que estar.
                Match m = Regex.Match(process.StandardOutput.ReadLine() ?? "", @"^(-?\d+) (\d+)/(\d+)$");
                if (!m.Success) return false;
                next = Time(m.Groups[1], m.Groups[2], m.Groups[3]) + shift;
                return true;
            }
            finally
            {
                Watch(false);
                new Slot<SelfFn>(4).On(buffer)(buffer);
            }
        }

        public IntPtr Read(out long time)
        {
            bool any = ready || Fill();
            ready = false;
            time = next;
            if (!any) return IntPtr.Zero;
            Marshal.AddRef(sample);
            return sample;
        }

        /// <summary>Se pide desde unos fotogramas antes, porque hace falta el que se esta viendo en ese momento y no el siguiente.</summary>
        public void Seek(long time) { ready = false; Start(time - 4 * Format.FrameTime); }

        void Kill()
        {
            var p = process;
            if (p == null) return;
            try { p.Kill(); } catch (Exception) { } // ya habia terminado
        }
        void Close()
        {
            Kill();
            if (process != null) process.Dispose();
            if (pipe != null) pipe.Dispose();
            process = null; pipe = null;
        }

        public void Dispose()
        {
            watch.Dispose();
            Close();
            Com.Free(ref sample); Com.Free(ref buffer);
        }
    }
}
