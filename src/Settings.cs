using System;
using System.IO;
using System.Windows.Forms;

namespace Vistazo
{
    /// <summary>Lo que se recuerda de una vez para otra, en vistazo.ini, junto al programa.</summary>
    class Settings
    {
        public int Volume = 100; // de 1 a 100
        public bool Muted;

        static string FilePath { get { return Path.Combine(Application.StartupPath, "vistazo.ini"); } }

        public static Settings Load()
        {
            var s = new Settings();
            try
            {
                foreach (string line in File.ReadAllLines(FilePath))
                {
                    string[] p = line.Split(new[] { '=' }, 2);
                    int v;
                    if (p.Length < 2 || !int.TryParse(p[1].Trim(), out v)) continue;
                    string key = p[0].Trim().ToLowerInvariant();
                    if (key == "volumen") s.Volume = Theme.Clamp(v, 1, 100);
                    else if (key == "silenciado") s.Muted = v != 0;
                }
            }
            catch (IOException) { } // la primera vez no existe
            catch (UnauthorizedAccessException) { }
            return s;
        }

        /// <summary>Solo escribe si ha cambiado: con varias ventanas abiertas, la que no se ha tocado no pisa a la otra.</summary>
        public void Save(int volume, bool muted)
        {
            if (volume == Volume && muted == Muted) return;
            Volume = volume; Muted = muted;
            try { File.WriteAllText(FilePath, "volumen=" + volume + "\r\nsilenciado=" + (muted ? 1 : 0) + "\r\n"); }
            catch (IOException) { } // carpeta de solo lectura: se usa igual, pero no se recuerda
            catch (UnauthorizedAccessException) { }
        }
    }
}
