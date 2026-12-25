using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows.Forms;

namespace Vistazo
{
    /// <summary>De donde sale el sonido: de Windows o, para lo que no conoce, de ffmpeg. Los tiempos van en unidades de 100 ns.</summary>
    interface ISoundSource : IDisposable
    {
        Format Format { get; }
        /// <summary>Lo que dice el archivo que dura; en algunos es una estimacion, y cero si no se sabe.</summary>
        long Duration { get; }
        bool End { get; }
        void Seek(long time);
        /// <summary>El siguiente trozo. Devuelve cuantas muestras float trae, contando todos los canales; cero al llegar al final.</summary>
        int ReadSound(ref float[] to, out long time);
    }

    static class Ffmpeg
    {
        /// <summary>Junto al reproductor o en el PATH. No se busca en la carpeta del archivo: podria haber un programa falso.</summary>
        public static string Find()
        {
            foreach (string dir in (Application.StartupPath + ";" + Environment.GetEnvironmentVariable("PATH")).Split(';'))
                try
                {
                    string f = Path.Combine(dir.Trim(' ', '"'), "ffmpeg.exe");
                    if (Path.IsPathRooted(f) && File.Exists(f)) return f;
                }
                catch (ArgumentException) { } // entrada del PATH mal escrita
            return null;
        }
    }

    /// <summary>
    /// Sonido decodificado por ffmpeg, que lo va entregando por una tuberia: no hay archivos intermedios y se detiene
    /// solo cuando no se le pide mas. Para saltar se vuelve a lanzar desde el sitio nuevo.
    /// </summary>
    class FfmpegSound : ISoundSource
    {
        readonly string program, path;
        readonly bool film;
        readonly System.Threading.Timer limit; // por si se queda colgado
        Process process;
        Stream pipe;
        readonly long shift; // de los tiempos escritos en el archivo a los de Windows, que en algunos empieza a contar en otro sitio
        long origin; // el primer tiempo escrito en el archivo: ffmpeg salta contando desde ahi
        long from, done; // donde empezo este proceso; muestras por canal ya leidas
        byte[] block;

        public Format Format { get; private set; }
        public long Duration { get; private set; }
        public bool End { get; private set; }

        /// <param name="film">Es la pista de un video: hay que rellenar los huecos y el comienzo, o el sonido se adelantaria a la imagen.</param>
        /// <param name="picture">Cuando empieza la imagen segun Windows, para que coincidan; -1 si ya cuentan igual.</param>
        public FfmpegSound(string program, string path, bool film, long picture)
        {
            this.program = program; this.path = path;
            this.film = film;
            limit = new System.Threading.Timer(delegate { Kill(); });
            try
            {
                if (picture >= 0) shift = picture - PictureStart();
                Start(0);
            }
            catch { Dispose(); throw; }
        }

        /// <summary>Cuando empieza la imagen segun esta escrito en el archivo.</summary>
        long PictureStart()
        {
            var info = new ProcessStartInfo(program, "-v quiet -nostdin -protocol_whitelist file -copyts -i \"" + path + "\" -map 0:v:0 -c copy -frames:v 1 -f framecrc -")
            { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true };
            using (var p = process = Process.Start(info))
            {
                limit.Change(10000, Timeout.Infinite);
                string s = p.StandardOutput.ReadToEnd();
                limit.Change(Timeout.Infinite, Timeout.Infinite);
                process = null;
                Match unit = Regex.Match(s, @"#tb 0: (\d+)/(\d+)"), row = Regex.Match(s, @"^0,\s*-?\d+,\s*(-?\d+),", RegexOptions.Multiline);
                return unit.Success && row.Success ? (long)(double.Parse(row.Groups[1].Value) * double.Parse(unit.Groups[1].Value) / double.Parse(unit.Groups[2].Value) * 10000000) : 0;
            }
        }

        void Start(long time)
        {
            Kill();
            from = time; done = 0; End = false;
            bool ask = Format == null;
            string before = "", after = "";
            if (film)
            {
                // Que la primera muestra sea justo la de ese tiempo: si falta, silencio; si sobra, se quita.
                time -= shift;
                before = "-copyts ";
                after = "-af asetpts=PTS-(" + Seconds(time) + ")/TB,aresample=async=1:first_pts=0 ";
                time = ask ? 0 : time - origin;
            }
            if (time > 0) before += "-ss " + Seconds(time) + " ";
            var info = new ProcessStartInfo(program, "-hide_banner -nostdin -v " + (ask ? "info" : "quiet") + " -protocol_whitelist file " + before
                + "-i \"" + path + "\" -map 0:a:0 " + after + "-c:a pcm_f32le -f wav pipe:1")
            { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = ask };
            var p = Process.Start(info);
            process = p;
            pipe = p.StandardOutput.BaseStream;
            var told = new ManualResetEvent(false);
            if (ask)
            {
                p.ErrorDataReceived += (s, e) =>
                {
                    var m = e.Data == null ? null : Regex.Match(e.Data, @"^\s*Duration: (\d+):(\d\d):(\d\d\.\d+)(, start: (-?\d+\.\d+))?");
                    if (m != null && m.Groups[5].Success) origin = (long)(double.Parse(m.Groups[5].Value, CultureInfo.InvariantCulture) * 10000000);
                    if (m != null && m.Success)
                        Duration = (long)((int.Parse(m.Groups[1].Value) * 3600 + int.Parse(m.Groups[2].Value) * 60 + double.Parse(m.Groups[3].Value, CultureInfo.InvariantCulture)) * 10000000);
                    if (e.Data == null || m.Success || e.Data.StartsWith("Output")) told.Set();
                };
                p.BeginErrorReadLine();
            }
            ReadHeader();
            if (ask) told.WaitOne(1000);
        }

        static string Seconds(long time) { return (time / 10000000.0).ToString("0.######", CultureInfo.InvariantCulture); }

        /// <summary>Cabecera de un WAV: solo interesan los canales, las muestras por segundo y donde empieza el sonido.</summary>
        void ReadHeader()
        {
            var b = new byte[12];
            if (Fill(b, 12) < 12) throw new COMException("ffmpeg no puede con este archivo", unchecked((int)0xC00D36C4));
            while (true)
            {
                if (Fill(b, 8) < 8) throw new COMException("Falta el sonido", unchecked((int)0xC00D36C4));
                if (BitConverter.ToInt32(b, 0) == 0x61746164) break; // "data"
                var part = new byte[BitConverter.ToInt32(b, 4) + 1 & ~1];
                if (Fill(part, part.Length) < part.Length) throw new COMException("Cabecera cortada", unchecked((int)0xC00D36C4));
                if (BitConverter.ToInt32(b, 0) != 0x20746D66) continue; // "fmt "
                Format = new Format
                {
                    Channels = BitConverter.ToUInt16(part, 2), Hz = BitConverter.ToInt32(part, 4),
                    Mask = part.Length >= 24 && BitConverter.ToUInt16(part, 0) == 0xFFFE ? BitConverter.ToUInt32(part, 20) : 0
                };
                block = new byte[Format.Hz / 20 * Format.Channels * 4];
            }
        }

        int Fill(byte[] to, int size)
        {
            int n = 0;
            limit.Change(10000, Timeout.Infinite);
            while (n < size)
            {
                int k = pipe.Read(to, n, size - n);
                if (k <= 0) break;
                n += k;
            }
            limit.Change(Timeout.Infinite, Timeout.Infinite);
            return n;
        }

        public int ReadSound(ref float[] to, out long time)
        {
            int frame = Format.Channels * 4, n = End ? 0 : Fill(block, block.Length) / frame;
            time = from + (long)(done * 10000000.0 / Format.Hz);
            if (n * frame < block.Length) End = true;
            done += n;
            if (to.Length < n * Format.Channels) to = new float[n * Format.Channels];
            Buffer.BlockCopy(block, 0, to, 0, n * frame);
            return n * Format.Channels;
        }

        public void Seek(long time)
        {
            try { Start(Math.Max(0, time)); }
            catch (COMException) { End = true; } // mas alla del final no hay nada
        }

        void Kill()
        {
            var p = process;
            if (p == null) return;
            try { p.Kill(); } catch (Exception) { } // ya habia terminado
        }

        public void Dispose()
        {
            limit.Dispose();
            Kill();
            if (process != null) process.Dispose();
            process = null;
        }
    }
}
