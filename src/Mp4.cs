using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace Vistazo
{
    /// <summary>
    /// Un MP4 o un MOV puede decir desde que instante se ve y se oye cada pista: es su "lista de edicion". Windows no le
    /// hace caso, y en un clip cortado sin volver a codificar el sonido se iria hasta segundos respecto a la imagen.
    /// </summary>
    static class Mp4
    {
        struct Box { public string Type; public long From, To; }

        /// <param name="shift">Lo que hay que sumar a los tiempos que da Windows, en unidades de 100 ns.</param>
        /// <returns>Si el archivo es de este tipo.</returns>
        public static bool Shift(string path, bool video, out long shift)
        {
            string kinds;
            int track;
            return Find(path, video, out shift, out kinds, out track);
        }

        /// <param name="kinds">Las pistas de imagen y de sonido, en orden: "vaaaa" es un video con cuatro de sonido.</param>
        /// <param name="track">Cual de ellas toca: la primera de ese tipo, igual que con ffmpeg. -1 si no hay.</param>
        public static bool Find(string path, bool video, out long shift, out string kinds, out int track)
        {
            shift = 0; kinds = ""; track = -1;
            try
            {
                using (var f = new FileStream(Folder.Reach(path), FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                    foreach (var top in Boxes(f, 0, f.Length))
                    {
                        if (Array.IndexOf(new[] { "ftyp", "moov", "mdat", "wide", "free", "skip" }, top.Type) < 0) return false;
                        if (top.Type != "moov") continue;
                        long scale = 0;
                        foreach (var b in Boxes(f, top.From, top.To))
                        {
                            if (b.Type == "mvhd") scale = Scale(f, b);
                            if (b.Type != "trak") continue;
                            long own;
                            string kind = Track(f, b, scale, out own);
                            if (track < 0 && kind == (video ? "v" : "a")) { track = kinds.Length; shift = own; }
                            kinds += kind;
                        }
                        return true;
                    }
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            return false;
        }

        /// <returns>"v" si es de imagen, "a" si es de sonido o nada si es otra cosa.</returns>
        static string Track(Stream f, Box track, long scale, out long shift)
        {
            long own = 0;
            string kind = "";
            var list = new Box();
            shift = 0;
            foreach (var b in Boxes(f, track.From, track.To))
            {
                if (b.Type == "edts") foreach (var e in Boxes(f, b.From, b.To)) if (e.Type == "elst") list = e;
                if (b.Type != "mdia") continue;
                foreach (var m in Boxes(f, b.From, b.To))
                {
                    if (m.Type == "mdhd") own = Scale(f, m);
                    if (m.Type == "hdlr") { f.Position = m.From + 8; string name = Name(f); kind = name == "vide" ? "v" : name == "soun" ? "a" : ""; }
                }
            }
            if (list.Type == null || own <= 0 || scale <= 0) return kind;
            f.Position = list.From;
            int size = f.ReadByte() == 1 ? 8 : 4;
            f.Position = list.From + 4;
            double empty = 0;
            bool gap = false;
            for (long n = Number(f, 4); n > 0 && f.Position + 2 * size + 4 <= list.To; n--)
            {
                long length = Number(f, size), from = Number(f, size);
                if (size == 4) from = (int)from;
                Number(f, 4); // velocidad
                if (from < 0) { gap = true; empty += length / (double)scale; continue; } // al principio no hay nada
                // Si hay un hueco al principio, Windows ya ha descontado "from", pero no cuenta el hueco. Sin hueco, ignora la lista.
                shift = (long)((gap ? empty : -from / (double)own) * 10000000);
                break;
            }
            return kind;
        }

        /// <summary>Unidades de tiempo por segundo.</summary>
        static long Scale(Stream f, Box b)
        {
            f.Position = b.From;
            f.Position = b.From + (f.ReadByte() == 1 ? 20 : 12);
            return Number(f, 4);
        }

        static IEnumerable<Box> Boxes(Stream f, long from, long to)
        {
            while (from + 8 <= to)
            {
                f.Position = from;
                long size = Number(f, 4), head = 8;
                string type = Name(f);
                if (size == 1) { size = Number(f, 8); head = 16; }
                if (size == 0) size = to - from;
                if (size < head) yield break;
                yield return new Box { Type = type, From = from + head, To = Math.Min(to, from + size) };
                from += size;
            }
        }

        static long Number(Stream f, int size)
        {
            long v = 0;
            while (size-- > 0) { int b = f.ReadByte(); if (b < 0) throw new EndOfStreamException(); v = v << 8 | (uint)b; }
            return v;
        }
        static string Name(Stream f)
        {
            var b = new byte[4];
            f.Read(b, 0, 4);
            return Encoding.ASCII.GetString(b);
        }
    }
}
