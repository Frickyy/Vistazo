using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;

namespace Vistazo
{
    /// <summary>Las fotos, los videos y el audio de una carpeta, en el mismo orden en que los muestra el Explorador.</summary>
    class Folder
    {
        public static readonly string[] Videos = { ".mp4", ".m4v", ".mov", ".mkv", ".webm", ".avi", ".wmv", ".mpg", ".mpeg", ".ts", ".mts", ".m2ts", ".3gp" };
        public static readonly string[] Photos = { ".jpg", ".jpeg", ".jfif", ".png", ".gif", ".bmp", ".webp", ".tif", ".tiff", ".heic", ".heif", ".avif", ".jxl" };

        public static readonly string[] Audios = { ".mp3", ".m4a", ".m4b", ".m4r", ".aac", ".flac", ".wav", ".wma", ".ogg", ".oga", ".opus", ".aif", ".aiff", ".aifc",
            ".amr", ".awb", ".3ga", ".mp2", ".mpa", ".mka", ".weba", ".ac3", ".eac3", ".dts", ".ape", ".wv", ".tta", ".tak", ".mpc", ".spx", ".au", ".snd", ".caf", ".ra", ".dsf", ".dff", ".voc", ".w64" };
        // Windows no los conoce, y con alguno se confunde: un DTS lo toma por un MP3 y suena ruido.
        static readonly string[] Foreign = { ".dts", ".ape", ".wv", ".tta", ".tak", ".mpc", ".spx", ".au", ".snd", ".caf", ".ra", ".dsf", ".dff", ".voc", ".w64" };

        public static bool IsAudio(string path) { return Has(Audios, path); }
        public static bool IsForeign(string path) { return Has(Foreign, path); }
        public static bool IsPhoto(string path) { return Has(Photos, path); }
        static bool Has(string[] list, string path) { return Array.IndexOf(list, Path.GetExtension(path).ToLowerInvariant()) >= 0; }

        /// <summary>Windows solo abre rutas de mas de 260 caracteres si se le piden con este prefijo.</summary>
        public static string Reach(string path)
        {
            if (path.Length < 240 || path.StartsWith(@"\\?\")) return path;
            return path.StartsWith(@"\\") ? @"\\?\UNC" + path.Substring(1) : @"\\?\" + path;
        }

        /// <summary>Otro programa lo esta escribiendo: un clip que se guarda, o una descarga.</summary>
        public static bool BeingWritten(string path)
        {
            if (CanRead(path, FileShare.Read | FileShare.Delete)) return false;
            return CanRead(path, FileShare.ReadWrite | FileShare.Delete); // si tampoco asi, no es que lo escriban: no hay permiso o no esta
        }
        static bool CanRead(string path, FileShare share)
        {
            try { using (new FileStream(Reach(path), FileMode.Open, FileAccess.Read, share)) return true; }
            catch (Exception) { return false; }
        }

        public readonly string Dir;
        readonly string column;
        readonly int sign = 1;
        List<string> files;
        DateTime stamp;

        /// <summary>Pregunta el orden al Explorador, si tiene la carpeta abierta; si no, por nombre. Se puede llamar desde cualquier hilo.</summary>
        public Folder(string dir)
        {
            Dir = dir;
            string order = ExplorerOrder(dir) ?? "";       // "prop:-System.DateModified;System.ItemNameDisplay;"
            column = order.Replace("prop:", "").Split(';')[0];
            if (column.StartsWith("-")) { sign = -1; column = column.Substring(1); }
            Read();
        }

        public int Count { get { return files.Count; } }
        public int IndexOf(string path) { return files.FindIndex(f => f.Equals(path, StringComparison.OrdinalIgnoreCase)); }

        /// <summary>Vuelve a leer la carpeta si ha cambiado, por ejemplo porque hay un clip nuevo. Si el archivo que falta
        /// es el que se esta viendo no toca nada: Beside necesita saber que lugar ocupaba.</summary>
        public void Refresh(string path)
        {
            if (Directory.GetLastWriteTimeUtc(Reach(Dir)) == stamp) return;
            var old = files; var when = stamp;
            Read();
            if (IndexOf(path) < 0) { files = old; stamp = when; }
        }

        /// <summary>El archivo que esta a tantos pasos de otro, o null si no hay mas por ese lado.</summary>
        public string Beside(string path, int step)
        {
            int i = IndexOf(path);
            if (Directory.GetLastWriteTimeUtc(Reach(Dir)) != stamp) // se han añadido, borrado o renombrado archivos
            {
                int old = i;
                Read();
                i = IndexOf(path);
                // Si el actual ya no esta, su hueco lo ocupa ahora el siguiente.
                if (i < 0 && old >= 0) i = step > 0 ? old - 1 : old;
            }
            i += step;
            return i >= 0 && i < files.Count ? files[i] : null;
        }

        /// <summary>Vuelve a mirar la carpeta, en el mismo orden.</summary>
        public void Read()
        {
            var list = new List<FileInfo>();
            var when = Directory.GetLastWriteTimeUtc(Reach(Dir));
            foreach (var f in new DirectoryInfo(Reach(Dir)).EnumerateFiles())
                if ((Has(Videos, f.Name) || Has(Photos, f.Name) || Has(Audios, f.Name)) && (f.Attributes & (FileAttributes.Hidden | FileAttributes.System)) == 0) list.Add(f);
            list.Sort(Compare);
            files = list.ConvertAll(f => Path.Combine(Dir, f.Name)); // sin el prefijo de las rutas largas
            stamp = when;
        }

        int Compare(FileInfo a, FileInfo b)
        {
            int c = 0;
            switch (column)
            {
                case "System.DateModified": case "System.ItemDate": c = a.LastWriteTimeUtc.CompareTo(b.LastWriteTimeUtc); break;
                case "System.DateCreated": c = a.CreationTimeUtc.CompareTo(b.CreationTimeUtc); break;
                case "System.Size": c = a.Length.CompareTo(b.Length); break;
                case "System.ItemTypeText": c = string.Compare(a.Extension, b.Extension, StringComparison.OrdinalIgnoreCase); break;
                default: return sign * StrCmpLogicalW(a.Name, b.Name);
            }
            return c != 0 ? sign * c : StrCmpLogicalW(a.Name, b.Name);
        }

        // La misma comparacion que usa el Explorador: "foto 2" va antes que "foto 10".
        [DllImport("shlwapi.dll", CharSet = CharSet.Unicode)] static extern int StrCmpLogicalW(string a, string b);

        static string ExplorerOrder(string dir)
        {
            object shell = null, windows = null;
            try
            {
                shell = Activator.CreateInstance(Type.GetTypeFromProgID("Shell.Application"));
                windows = shell.GetType().InvokeMember("Windows", BindingFlags.InvokeMethod, null, shell, null);
                int n = (int)Get(windows, "Count");
                for (int i = 0; i < n; i++)
                {
                    object w = null, view = null;
                    try
                    {
                        w = windows.GetType().InvokeMember("Item", BindingFlags.InvokeMethod, null, windows, new object[] { i });
                        string url = w == null ? null : Get(w, "LocationURL") as string;
                        if (string.IsNullOrEmpty(url) || !url.StartsWith("file:")) continue;
                        if (!new Uri(url).LocalPath.TrimEnd('\\').Equals(dir.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase)) continue;
                        view = Get(w, "Document");
                        return Get(view, "SortColumns") as string;
                    }
                    catch (Exception) { } // una ventana que se esta cerrando, o que no es una carpeta
                    finally { Release(view); Release(w); }
                }
            }
            catch (Exception) { }
            finally { Release(windows); Release(shell); }
            return null;
        }
        static object Get(object o, string name) { return o.GetType().InvokeMember(name, BindingFlags.GetProperty, null, o, null); }
        static void Release(object o) { if (o != null) Marshal.ReleaseComObject(o); }
    }
}
