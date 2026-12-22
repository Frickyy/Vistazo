using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

namespace Vistazo
{
    /// <summary>
    /// Lee fotos con los decodificadores de Windows (WIC). Se reducen al tamaño de la pantalla mientras se leen:
    /// una foto de 48 megapixeles ocuparia 190 MB entera y asi ocupa unos 8.
    /// </summary>
    static class Photo
    {
        const double MaxPixels = 80e6; // 320 MB: el tope de una foto con zoom

        /// <param name="box">Tamaño maximo en el que se va a mostrar.</param>
        /// <param name="full">Tamaño de la foto entera; si no se sabe, el de lo leido.</param>
        /// <param name="more">La foto tiene, o puede tener, mas detalle que lo leido.</param>
        public static Image Load(string path, Size box, out Size full, out bool more)
        {
            try { return LoadWindows(path, box, out full, out more); }
            catch (Exception)
            {
                // Windows necesita extensiones para estos formatos. Si esta ffmpeg, los convierte el.
                string ext = Path.GetExtension(path).ToLowerInvariant(), ffmpeg = FindFfmpeg();
                if (ffmpeg == null || !File.Exists(path) || Array.IndexOf(new[] { ".webp", ".avif", ".heic", ".heif", ".jxl" }, ext) < 0) throw;
                Image image = LoadFfmpeg(ffmpeg, path, box);
                if (image == null) throw;
                full = image.Size;
                more = full.Width >= box.Width || full.Height >= box.Height;
                return image;
            }
        }

        static Image LoadFfmpeg(string ffmpeg, string path, Size box)
        {
            var info = new ProcessStartInfo(ffmpeg, "-v quiet -nostdin -i \"" + path + "\" -frames:v 1 -vf \"scale='min(" + box.Width + ",iw)':'min(" + box.Height
                + ",ih)':force_original_aspect_ratio=decrease\" -c:v png -compression_level 1 -f image2pipe -")
            { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true };
            using (var p = Process.Start(info))
            using (var limit = new System.Threading.Timer(delegate { try { p.Kill(); } catch (Exception) { } }, null, 10000, Timeout.Infinite))
            {
                var png = new MemoryStream();
                p.StandardOutput.BaseStream.CopyTo(png);
                p.WaitForExit();
                return png.Length == 0 ? null : Image.FromStream(png);
            }
        }

        /// <summary>Junto al reproductor o en el PATH. No se busca en la carpeta de la foto: podria haber un programa falso.</summary>
        static string FindFfmpeg()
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

        static Image LoadWindows(string path, Size box, out Size full, out bool more)
        {
            more = false;
            if (Path.GetExtension(path).Equals(".gif", StringComparison.OrdinalIgnoreCase))
            {
                // La copia en memoria tiene que durar tanto como la imagen; el archivo queda libre.
                var gif = Image.FromStream(new MemoryStream(File.ReadAllBytes(path)));
                if (ImageAnimator.CanAnimate(gif)) { full = gif.Size; return gif; }
                gif.Dispose();
            }

            IWICBitmapDecoder decoder = null;
            IWICBitmapFrameDecode frame = null;
            IWICFormatConverter color = null;
            IWICBitmapScaler small = null;
            var factory = (IWICImagingFactory)Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("cacaf262-9370-4615-a13b-9f5539da4c0a")));
            try
            {
                Check(factory.CreateDecoderFromFilename(path, IntPtr.Zero, 0x80000000, 0, out decoder)); // solo lectura
                Check(decoder.GetFrame(0, out frame));
                int turn = Orientation(frame);
                uint w, h;
                Check(frame.GetSize(out w, out h));
                full = turn >= 5 ? new Size((int)h, (int)w) : new Size((int)w, (int)h);
                if (turn >= 5) box = new Size(box.Height, box.Width); // guardada de lado: se gira al final
                double k = Math.Min(Math.Min(1, Math.Sqrt(MaxPixels / ((double)w * h))), Math.Min(box.Width / (double)w, box.Height / (double)h));
                more = k < 1;

                Guid pbgra = new Guid("6fddc324-4e03-4bfe-b185-3d77768dc910");
                Check(factory.CreateFormatConverter(out color));
                Check(color.Initialize(frame, ref pbgra, 0, IntPtr.Zero, 0, 0));
                IWICBitmapSource source = (IWICBitmapSource)color;
                if (k < 1)
                {
                    w = (uint)Math.Max(1, Math.Round(w * k)); h = (uint)Math.Max(1, Math.Round(h * k));
                    Check(factory.CreateBitmapScaler(out small));
                    Check(small.Initialize(source, w, h, 3)); // Fant: promedia, sin dientes de sierra
                    source = (IWICBitmapSource)small;
                }

                var bmp = new Bitmap((int)w, (int)h, PixelFormat.Format32bppPArgb);
                try
                {
                    var d = bmp.LockBits(new Rectangle(0, 0, bmp.Width, bmp.Height), ImageLockMode.WriteOnly, bmp.PixelFormat);
                    int hr = source.CopyPixels(IntPtr.Zero, (uint)d.Stride, (uint)(d.Stride * d.Height), d.Scan0);
                    bmp.UnlockBits(d);
                    Check(hr);
                    if (turn > 1) bmp.RotateFlip(Turns[turn - 2]);
                }
                catch { bmp.Dispose(); throw; }
                return bmp;
            }
            finally
            {
                // Sin esto el archivo quedaria bloqueado hasta que pasara el recolector.
                foreach (object o in new object[] { small, color, frame, decoder, factory }) if (o != null) Marshal.ReleaseComObject(o);
            }
        }

        // Valores 2 a 8 de la orientacion EXIF.
        static readonly RotateFlipType[] Turns =
        {
            RotateFlipType.RotateNoneFlipX, RotateFlipType.Rotate180FlipNone, RotateFlipType.RotateNoneFlipY, RotateFlipType.Rotate90FlipX,
            RotateFlipType.Rotate90FlipNone, RotateFlipType.Rotate270FlipX, RotateFlipType.Rotate270FlipNone
        };

        static int Orientation(IWICBitmapFrameDecode frame)
        {
            IWICMetadataQueryReader meta;
            if (frame.GetMetadataQueryReader(out meta) < 0 || meta == null) return 1;
            IntPtr p = Marshal.AllocHGlobal(24);
            try
            {
                for (int i = 0; i < 24; i += 4) Marshal.WriteInt32(p, i, 0);
                if (meta.GetMetadataByName("System.Photo.Orientation", p) < 0 || Marshal.ReadInt16(p) != 18) return 1; // VT_UI2
                int v = Marshal.ReadInt16(p, 8);
                return v >= 1 && v <= 8 ? v : 1;
            }
            finally { Marshal.FreeHGlobal(p); Marshal.ReleaseComObject(meta); }
        }

        static void Check(int hr) { if (hr < 0) Marshal.ThrowExceptionForHR(hr); }
    }

    /// <summary>
    /// Muestra una foto donde se le diga. Las grandes se leen al tamaño de la pantalla; al hacer zoom se vuelven a leer
    /// enteras, y ese detalle se suelta al pasar a otra.
    /// </summary>
    class PhotoView : Control
    {
        readonly SynchronizationContext ui = SynchronizationContext.Current;
        readonly System.Windows.Forms.Timer settle = new System.Windows.Forms.Timer { Interval = 120 };
        Image picture, sharp;
        string path;
        bool more, reading, quick; // quick: se esta moviendo, prima la rapidez
        RectangleF place;

        /// <summary>Tamaño de la foto entera.</summary>
        public Size Full { get; private set; }
        public bool Empty { get { return picture == null; } }

        public PhotoView()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            BackColor = Color.Black;
            settle.Tick += delegate { settle.Stop(); quick = false; Invalidate(); };
        }

        /// <param name="more">En el archivo hay mas detalle que en la imagen.</param>
        public void Open(Image image, string path, Size full, bool more)
        {
            Clear();
            picture = image; this.path = path; Full = full; this.more = more;
            ImageAnimator.Animate(picture, NextFrame); // solo hace algo con los GIF animados
            Invalidate();
        }

        public void Clear()
        {
            settle.Stop();
            quick = false;
            if (picture != null) { ImageAnimator.StopAnimate(picture, NextFrame); picture.Dispose(); picture = null; }
            if (sharp != null) { sharp.Dispose(); sharp = null; }
            path = null; more = false;
            Invalidate();
        }

        /// <summary>Donde va la foto entera; puede salirse del control.</summary>
        public void Place(RectangleF r, bool moving)
        {
            if (picture == null || r == place) return;
            place = r;
            if (moving) { quick = true; settle.Stop(); settle.Start(); }
            if (more && !reading && r.Width > picture.Width * 1.05f) ReadSharp();
            Invalidate();
        }

        void ReadSharp()
        {
            string file = path;
            more = false; reading = true;
            ThreadPool.QueueUserWorkItem(delegate
            {
                Image image = null;
                Size full = Size.Empty;
                bool rest;
                try { image = Photo.Load(file, new Size(20000, 20000), out full, out rest); }
                catch (Exception) { } // se queda la que ya hay
                ui.Post(delegate
                {
                    reading = false;
                    if (image == null) return;
                    if (IsDisposed || file != path) { image.Dispose(); return; } // ya se ha pasado a otra
                    sharp = image; Full = full;
                    Invalidate();
                }, null);
            });
        }

        void NextFrame(object s, EventArgs e) { ui.Post(delegate { Invalidate(); }, null); } // llega desde otro hilo

        protected override void OnPaint(PaintEventArgs e)
        {
            if (picture == null) return;
            ImageAnimator.UpdateFrames(picture);
            var image = sharp != null && place.Width > picture.Width ? sharp : picture;
            float k = place.Width / image.Width;
            var g = e.Graphics;
            g.PixelOffsetMode = PixelOffsetMode.Half;
            g.CompositingMode = CompositingMode.SourceOver;
            g.InterpolationMode = Math.Abs(k - 1) < 0.001f ? InterpolationMode.NearestNeighbor
                : quick ? InterpolationMode.Bilinear : k < 1 ? InterpolationMode.HighQualityBicubic : InterpolationMode.Bicubic;
            if (k <= 1.001f && place.Width <= Width + 1 && place.Height <= Height + 1)
            {
                g.DrawImage(image, new Rectangle((int)Math.Round(place.X), (int)Math.Round(place.Y), (int)Math.Round(place.Width), (int)Math.Round(place.Height)));
                return;
            }
            // Solo la parte que se ve, con un pixel de mas a cada lado para que el borde salga bien.
            var seen = RectangleF.Intersect(place, ClientRectangle);
            int x0 = Math.Max(0, (int)((seen.Left - place.Left) / k) - 1), y0 = Math.Max(0, (int)((seen.Top - place.Top) / k) - 1),
                x1 = Math.Min(image.Width, (int)Math.Ceiling((seen.Right - place.Left) / k) + 1), y1 = Math.Min(image.Height, (int)Math.Ceiling((seen.Bottom - place.Top) / k) + 1);
            if (x1 <= x0 || y1 <= y0) return;
            var target = new RectangleF(place.Left + x0 * k, place.Top + y0 * k, (x1 - x0) * k, (y1 - y0) * k);
            using (var edge = new ImageAttributes())
            {
                edge.SetWrapMode(WrapMode.TileFlipXY); // sin borde oscuro alrededor
                g.DrawImage(image, new[] { target.Location, new PointF(target.Right, target.Top), new PointF(target.Left, target.Bottom) },
                    new RectangleF(x0, y0, x1 - x0, y1 - y0), GraphicsUnit.Pixel, edge);
            }
        }

        protected override void Dispose(bool d) { if (d) { Clear(); settle.Dispose(); } base.Dispose(d); }
    }

    // Interfaces de Windows: importa el orden de los metodos, no los que no se usan.
    [ComImport, Guid("ec5ec8a9-c395-4314-9c77-54d7a935ff70"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IWICImagingFactory
    {
        [PreserveSig] int CreateDecoderFromFilename([MarshalAs(UnmanagedType.LPWStr)] string path, IntPtr vendor, uint access, int options, out IWICBitmapDecoder d);
        void CreateDecoderFromStream(); void CreateDecoderFromFileHandle(); void CreateComponentInfo(); void CreateDecoder(); void CreateEncoder(); void CreatePalette();
        [PreserveSig] int CreateFormatConverter(out IWICFormatConverter c);
        [PreserveSig] int CreateBitmapScaler(out IWICBitmapScaler s);
    }

    [ComImport, Guid("9edde9e7-8dee-47ea-99df-e6faf2ed44bf"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IWICBitmapDecoder
    {
        void QueryCapability(); void Initialize(); void GetContainerFormat(); void GetDecoderInfo(); void CopyPalette(); void GetMetadataQueryReader();
        void GetPreview(); void GetColorContexts(); void GetThumbnail(); void GetFrameCount();
        [PreserveSig] int GetFrame(uint i, out IWICBitmapFrameDecode f);
    }

    [ComImport, Guid("00000120-a8f2-4877-ba0a-fd2b6645fb94"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IWICBitmapSource
    {
        void GetSize(); void GetPixelFormat(); void GetResolution(); void CopyPalette();
        [PreserveSig] int CopyPixels(IntPtr rect, uint stride, uint size, IntPtr pixels);
    }

    [ComImport, Guid("3b16811b-6a43-4ec9-a813-3d930c13b940"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IWICBitmapFrameDecode
    {
        [PreserveSig] int GetSize(out uint w, out uint h);
        void GetPixelFormat(); void GetResolution(); void CopyPalette(); void CopyPixels();
        [PreserveSig] int GetMetadataQueryReader(out IWICMetadataQueryReader m);
    }

    [ComImport, Guid("00000301-a8f2-4877-ba0a-fd2b6645fb94"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IWICFormatConverter
    {
        void GetSize(); void GetPixelFormat(); void GetResolution(); void CopyPalette(); void CopyPixels();
        [PreserveSig] int Initialize([MarshalAs(UnmanagedType.Interface)] IWICBitmapFrameDecode source, ref Guid format, int dither, IntPtr palette, double alpha, int type);
    }

    [ComImport, Guid("00000302-a8f2-4877-ba0a-fd2b6645fb94"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IWICBitmapScaler
    {
        void GetSize(); void GetPixelFormat(); void GetResolution(); void CopyPalette(); void CopyPixels();
        [PreserveSig] int Initialize(IWICBitmapSource source, uint w, uint h, int mode);
    }

    [ComImport, Guid("30989668-e1c9-4597-b395-458eedb808df"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IWICMetadataQueryReader
    {
        void GetContainerFormat(); void GetLocation();
        [PreserveSig] int GetMetadataByName([MarshalAs(UnmanagedType.LPWStr)] string name, IntPtr value);
    }
}
