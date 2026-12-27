using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;

namespace Vistazo
{
    /// <summary>Lo que se recuerda de una vez para otra, en vistazo.ini, junto al programa.</summary>
    class Settings
    {
        public int Volume = 100; // de 1 a 100
        public bool Muted;
        public Rectangle Window; // la ventana sin maximizar; vacia si no se sabe
        public bool Maximized, Fullscreen;
        public string Language = ""; // "" = el de Windows; si no, es | en

        static string FilePath { get { return Path.Combine(Application.StartupPath, "vistazo.ini"); } }

        public static Settings Load()
        {
            var s = new Settings();
            try
            {
                foreach (string line in File.ReadAllLines(FilePath))
                {
                    string[] p = line.Split(new[] { '=' }, 2);
                    if (p.Length == 2 && p[0].Trim() == "idioma") { s.Language = p[1].Trim(); continue; }
                    int[] v;
                    try { v = p.Length < 2 ? new int[0] : p[1].Split(',').Select(int.Parse).ToArray(); }
                    catch (Exception) { continue; } // no son numeros, o no caben
                    string key = p[0].Trim().ToLowerInvariant();
                    if (key == "ventana" && v.Length == 4 && v[2] > 0 && v[3] > 0) s.Window = new Rectangle(v[0], v[1], v[2], v[3]);
                    if (v.Length != 1) continue;
                    if (key == "volumen") s.Volume = Theme.Clamp(v[0], 1, 100);
                    else if (key == "silenciado") s.Muted = v[0] != 0;
                    else if (key == "maximizada") s.Maximized = v[0] != 0;
                    else if (key == "completa") s.Fullscreen = v[0] != 0;
                }
            }
            catch (IOException) { } // la primera vez no existe
            catch (UnauthorizedAccessException) { }
            return s;
        }

        /// <summary>Guarda solo lo que ha cambiado desde antes: con varias ventanas abiertas, una no pisa lo que se toco en otra.</summary>
        public void Save(Settings before)
        {
            var now = Load();
            bool sound = Volume != before.Volume || Muted != before.Muted;
            bool window = Window != before.Window || Maximized != before.Maximized || Fullscreen != before.Fullscreen;
            if (!sound && !window) return;
            if (sound) { now.Volume = Volume; now.Muted = Muted; }
            if (window) { now.Window = Window; now.Maximized = Maximized; now.Fullscreen = Fullscreen; }
            now.Write();
        }

        public static void SaveLanguage(string language)
        {
            var now = Load();
            now.Language = language;
            now.Write();
        }

        void Write()
        {
            var lines = new List<string> { "volumen=" + Volume, "silenciado=" + (Muted ? 1 : 0) };
            var w = Window;
            if (!w.IsEmpty) lines.Add("ventana=" + w.X + "," + w.Y + "," + w.Width + "," + w.Height);
            lines.Add("maximizada=" + (Maximized ? 1 : 0));
            lines.Add("completa=" + (Fullscreen ? 1 : 0));
            if (Language != "") lines.Add("idioma=" + Language);
            try { File.WriteAllLines(FilePath, lines); }
            catch (IOException) { } // carpeta de solo lectura: se usa igual, pero no se recuerda
            catch (UnauthorizedAccessException) { }
        }
    }
}
