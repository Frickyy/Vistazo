using System;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace Vistazo
{
    /// <summary>Un fotograma guardado en la memoria de la grafica.</summary>
    class Frame
    {
        public IntPtr Texture, View;
        public long Time, End;
        public int Version;
        public void Free() { Com.Free(ref View); Com.Free(ref Texture); }
    }

    /// <summary>
    /// Dibuja fotogramas en una ventana con la grafica (Direct3D 11). La parte de la grafica dedicada a video convierte
    /// el color y escala, asi que el procesador casi no trabaja.
    /// </summary>
    class Canvas : IDisposable
    {
        [StructLayout(LayoutKind.Sequential)]
        struct TextureDesc { public uint Width, Height, Mips, Slices, Format, Samples, Quality, Usage, Bind, Cpu, Misc; }
        [StructLayout(LayoutKind.Sequential)]
        struct ChainDesc { public uint Width, Height, Format; public int Stereo; public uint Samples, Quality, Usage, Buffers, Scaling, Effect, Alpha, Flags; }
        [StructLayout(LayoutKind.Sequential)]
        struct ContentDesc { public int Field; public uint InNum, InDen, InWidth, InHeight, OutNum, OutDen, OutWidth, OutHeight; public int Usage; }
        [StructLayout(LayoutKind.Sequential)]
        struct ViewDesc { public uint A, B, C, D; }
        [StructLayout(LayoutKind.Sequential)]
        struct Box { public int Left, Top, Right, Bottom; }
        [StructLayout(LayoutKind.Sequential)]
        struct Black { public float R, G, B, A; }
        [StructLayout(LayoutKind.Sequential)]
        struct StreamDesc { public int On; public uint Output, Field, Past, Future; public IntPtr PastViews, View, FutureViews, PastRight, Right, FutureRight; }

        delegate int ResetDeviceFn(IntPtr self, IntPtr device, uint token);
        delegate int ProtectFn(IntPtr self, int on);
        delegate int GetIidFn(IntPtr self, ref Guid iid, out IntPtr o);
        delegate int CreateChainFn(IntPtr self, IntPtr device, IntPtr window, ref ChainDesc d, IntPtr full, IntPtr output, out IntPtr chain);
        delegate int AssociateFn(IntPtr self, IntPtr window, uint flags);
        delegate int LatencyFn(IntPtr self, uint frames);
        delegate int PresentFn(IntPtr self, uint sync, uint flags);
        delegate int GetBufferFn(IntPtr self, uint i, ref Guid iid, out IntPtr o);
        delegate int ResizeFn(IntPtr self, uint buffers, uint w, uint h, uint format, uint flags);
        delegate int CreateTextureFn(IntPtr self, ref TextureDesc d, IntPtr data, out IntPtr texture);
        delegate void GetDescFn(IntPtr self, out TextureDesc d);
        delegate void CopyFn(IntPtr self, IntPtr to, uint toIndex, uint x, uint y, uint z, IntPtr from, uint fromIndex, IntPtr box);
        delegate void UpdateFn(IntPtr self, IntPtr to, uint index, IntPtr box, IntPtr data, uint row, uint total);
        delegate void VoidFn(IntPtr self);
        delegate int CreateEnumFn(IntPtr self, ref ContentDesc d, out IntPtr e);
        delegate int CreateProcessorFn(IntPtr self, IntPtr e, uint rate, out IntPtr p);
        delegate int CreateViewFn(IntPtr self, IntPtr resource, IntPtr e, ref ViewDesc d, out IntPtr view);
        delegate void BackgroundFn(IntPtr self, IntPtr p, int yuv, ref Black color);
        delegate void OutColorFn(IntPtr self, IntPtr p, ref uint color);
        delegate void StreamIntFn(IntPtr self, IntPtr p, uint stream, int v);
        delegate void StreamColorFn(IntPtr self, IntPtr p, uint stream, ref uint color);
        delegate void StreamBoxFn(IntPtr self, IntPtr p, uint stream, int on, ref Box r);
        delegate void StreamTurnFn(IntPtr self, IntPtr p, uint stream, int on, int turn);
        delegate int BltFn(IntPtr self, IntPtr p, IntPtr target, uint frame, uint streams, ref StreamDesc s);
        delegate int LockFn(IntPtr self, out IntPtr data, out uint max, out uint length);
        delegate int BufferAtFn(IntPtr self, uint i, out IntPtr buffer);

        [DllImport("d3d11.dll")]
        static extern int D3D11CreateDevice(IntPtr adapter, int driver, IntPtr software, uint flags, IntPtr levels, uint count, uint sdk,
            out IntPtr device, out int level, out IntPtr context);

        const uint Bgra = 87;
        readonly object gate = new object();
        IntPtr device, context, videoDevice, videoContext, chain, target, maker, processor;
        TextureDesc shape;
        Format format;
        int version;
        Size size;
        public IntPtr Manager;

        readonly Slot<PresentFn> present = new Slot<PresentFn>(8);
        readonly Slot<BltFn> blt = new Slot<BltFn>(53);
        readonly Slot<StreamBoxFn> from = new Slot<StreamBoxFn>(30), to = new Slot<StreamBoxFn>(31);
        readonly Slot<CopyFn> copy = new Slot<CopyFn>(46);
        readonly Slot<BufferAtFn> bufferAt = new Slot<BufferAtFn>(40);
        readonly Slot<GetIidFn> resource = new Slot<GetIidFn>(3);
        readonly Slot<OutIntFn> index = new Slot<OutIntFn>(4);
        readonly Slot<GetDescFn> describe = new Slot<GetDescFn>(10);
        static Guid DxgiBuffer = new Guid("e7174cfa-1c9e-48b1-8866-626226bfc258"), Texture2D = new Guid("6f15aaf2-d208-4e89-9ab4-489535d34f9c");

        public Canvas(IntPtr window, Size size)
        {
            Com.Start();
            try
            {
                int level;
                // Hardware, con soporte de video (0x800) y BGRA (0x20), y sin hilos propios del controlador (8): gastan mas de lo que ayudan.
                Com.Check(D3D11CreateDevice(IntPtr.Zero, 1, IntPtr.Zero, 0x828, IntPtr.Zero, 0, 7, out device, out level, out context));
                IntPtr safe = Com.Query(device, "9b7e4e00-342c-4106-a19f-4f2704f689f0");
                new Slot<ProtectFn>(5).On(safe)(safe, 1); // se usa desde varios hilos
                Com.Free(ref safe);
                videoDevice = Com.Query(device, "10ec4d5b-975a-4689-b9e4-d0aac30fe333");
                videoContext = Com.Query(context, "61f21c45-3c0e-4a74-9cea-67100d9ad5e4");
                uint token;
                Com.Check(Com.MFCreateDXGIDeviceManager(out token, out Manager));
                Com.Check(new Slot<ResetDeviceFn>(7).On(Manager)(Manager, device, token));

                IntPtr dxgi = Com.Query(device, "77db970f-6276-48ba-ba28-070143b4392c"), adapter, factory;
                new Slot<LatencyFn>(12).On(dxgi)(dxgi, 1); // como mucho un fotograma en cola
                Com.Check(new Slot<OutPtrFn>(7).On(dxgi)(dxgi, out adapter));
                Guid iid = new Guid("50c83a1c-e072-4c48-87b0-3630fa36a6d0");
                Com.Check(new Slot<GetIidFn>(6).On(adapter)(adapter, ref iid, out factory));
                this.size = new Size(Math.Max(1, size.Width), Math.Max(1, size.Height));
                var d = new ChainDesc
                {
                    Width = (uint)this.size.Width, Height = (uint)this.size.Height, Format = Bgra, Samples = 1, Usage = 0x20, Buffers = 2, Scaling = 1, Effect = 4
                };
                int hr = new Slot<CreateChainFn>(15).On(factory)(factory, device, window, ref d, IntPtr.Zero, IntPtr.Zero, out chain);
                new Slot<AssociateFn>(8).On(factory)(factory, window, 3); // que no intervenga en Alt+Intro ni en la ventana
                Com.Free(ref factory); Com.Free(ref adapter); Com.Free(ref dxgi);
                Com.Check(hr);
            }
            catch { Dispose(); throw; }
        }

        /// <summary>Copia un fotograma recien decodificado; el decodificador recupera el suyo enseguida.</summary>
        public Frame Keep(IntPtr sample, Format f, Frame reuse)
        {
            IntPtr buffer = IntPtr.Zero, gpu = IntPtr.Zero, texture = IntPtr.Zero;
            try
            {
                Com.Check(bufferAt.On(sample)(sample, 0, out buffer));
                TextureDesc d;
                uint slice = 0;
                if (Marshal.QueryInterface(buffer, ref DxgiBuffer, out gpu) >= 0)
                {
                    Com.Check(resource.On(gpu)(gpu, ref Texture2D, out texture));
                    index.On(gpu)(gpu, out slice);
                    describe.On(texture)(texture, out d);
                }
                else d = new TextureDesc { Width = (uint)(f.Coded.Width + 1 & ~1), Height = (uint)(f.Coded.Height + 1 & ~1), Format = f.Deep ? 104u : 103u }; // P010 o NV12 en memoria normal

                if (processor == IntPtr.Zero || f != format || d.Width != shape.Width || d.Height != shape.Height || d.Format != shape.Format) Prepare(d, f);
                if (reuse != null && reuse.Version != version) { reuse.Free(); reuse = null; }
                if (reuse == null) reuse = Create();

                if (texture != IntPtr.Zero) copy.On(context)(context, reuse.Texture, 0, 0, 0, 0, texture, slice, IntPtr.Zero);
                else Upload(sample, reuse.Texture);
                return reuse;
            }
            finally { Com.Free(ref texture); Com.Free(ref gpu); Com.Free(ref buffer); }
        }

        void Upload(IntPtr sample, IntPtr texture)
        {
            IntPtr whole, data;
            uint max, length;
            Com.Check(new Slot<OutPtrFn>(41).On(sample)(sample, out whole));
            try
            {
                Com.Check(new Slot<LockFn>(3).On(whole)(whole, out data, out max, out length));
                uint row = length * 2 / 3 / shape.Height;
                if (row >= shape.Width) new Slot<UpdateFn>(48).On(context)(context, texture, 0, IntPtr.Zero, data, row, length);
                new Slot<SelfFn>(4).On(whole)(whole);
            }
            finally { Com.Free(ref whole); }
        }

        void Prepare(TextureDesc d, Format f)
        {
            lock (gate)
            {
                Com.Free(ref processor); Com.Free(ref maker);
                version++;
                shape = d; format = f;
                var all = SystemInformation.VirtualScreen.Size;
                var c = new ContentDesc
                {
                    Field = f.Field, InNum = 60, InDen = 1, InWidth = d.Width, InHeight = d.Height, OutNum = 60, OutDen = 1,
                    OutWidth = (uint)all.Width, OutHeight = (uint)all.Height
                };
                Com.Check(new Slot<CreateEnumFn>(10).On(videoDevice)(videoDevice, ref c, out maker));
                Com.Check(new Slot<CreateProcessorFn>(4).On(videoDevice)(videoDevice, maker, 0, out processor));
                var black = new Black { A = 1 };
                uint rgb = 0;
                new Slot<BackgroundFn>(14).On(videoContext)(videoContext, processor, 0, ref black);
                new Slot<OutColorFn>(15).On(videoContext)(videoContext, processor, ref rgb);
                new Slot<StreamIntFn>(27).On(videoContext)(videoContext, processor, 0, f.Field);
                new Slot<StreamColorFn>(28).On(videoContext)(videoContext, processor, 0, ref f.Color);
                new Slot<StreamIntFn>(37).On(videoContext)(videoContext, processor, 0, 0); // sin "mejoras" del controlador
                if (f.Turn != 0) new Slot<StreamTurnFn>(63).On(videoContext)(videoContext, processor, 0, 1, f.Turn);
                Com.Free(ref target);
            }
        }

        Frame Create()
        {
            var f = new Frame { Version = version };
            var d = new TextureDesc { Width = shape.Width, Height = shape.Height, Mips = 1, Slices = 1, Format = shape.Format, Samples = 1, Bind = 0x200 };
            Com.Check(new Slot<CreateTextureFn>(5).On(device)(device, ref d, IntPtr.Zero, out f.Texture));
            var v = new ViewDesc { B = 1 }; // textura 2D, primera capa
            int hr = new Slot<CreateViewFn>(8).On(videoDevice)(videoDevice, f.Texture, maker, ref v, out f.View);
            if (hr < 0) { f.Free(); Com.Check(hr); }
            return f;
        }

        /// <summary>Lo que ocupa cada fotograma guardado, en bytes.</summary>
        public long FrameBytes { get { return shape.Width * (long)shape.Height * (shape.Format == 103 ? 3 : 6) / 2; } }

        public void Resize(Size s)
        {
            s = new Size(Math.Max(1, s.Width), Math.Max(1, s.Height));
            lock (gate)
            {
                if (s == size) return;
                size = s;
                Com.Free(ref target);
                Com.Check(new Slot<ResizeFn>(13).On(chain)(chain, 0, (uint)s.Width, (uint)s.Height, 0, 0));
            }
        }

        /// <summary>Dibuja y muestra. Devuelve false si el monitor aun no ha recogido el anterior y habria que esperar.</summary>
        /// <param name="all">Donde quedaria la imagen entera; con zoom es mas grande que la ventana.</param>
        public bool Draw(Frame f, RectangleF all)
        {
            lock (gate)
            {
                if (f.Version != version || all.Width < 1 || all.Height < 1) return true;
                if (target == IntPtr.Zero)
                {
                    IntPtr back;
                    Com.Check(new Slot<GetBufferFn>(9).On(chain)(chain, 0, ref Texture2D, out back));
                    var d = new ViewDesc { A = 1 };
                    int made = new Slot<CreateViewFn>(9).On(videoDevice)(videoDevice, back, maker, ref d, out target);
                    Com.Free(ref back);
                    Com.Check(made);
                }
                var seen = RectangleF.Intersect(all, new RectangleF(PointF.Empty, size));
                if (seen.Width < 1 || seen.Height < 1) return true;
                Box src = Source((seen.Left - all.Left) / all.Width, (seen.Top - all.Top) / all.Height, seen.Width / all.Width, seen.Height / all.Height);
                var dst = new Box { Left = (int)Math.Round(seen.Left), Top = (int)Math.Round(seen.Top), Right = (int)Math.Round(seen.Right), Bottom = (int)Math.Round(seen.Bottom) };
                from.On(videoContext)(videoContext, processor, 0, 1, ref src);
                to.On(videoContext)(videoContext, processor, 0, 1, ref dst);
                var s = new StreamDesc { On = 1, View = f.View };
                Com.Check(blt.On(videoContext)(videoContext, processor, target, 0, 1, ref s));
                int hr = present.On(chain)(chain, 0, 8);
                if (hr == unchecked((int)0x887A000A)) return false;
                Com.Check(hr);
                return true;
            }
        }

        /// <summary>De la parte visible, en proporcion a la imagen ya girada, a pixeles del fotograma sin girar.</summary>
        Box Source(double x, double y, double w, double h)
        {
            double a = x, b = y, c = w, d = h;
            if (format.Turn == 1) { a = y; b = 1 - x - w; c = h; d = w; }
            else if (format.Turn == 2) { a = 1 - x - w; b = 1 - y - h; }
            else if (format.Turn == 3) { a = 1 - y - h; b = x; c = h; d = w; }
            var p = format.Picture;
            // El tamaño se redondea aparte de la posicion: al arrastrar con zoom, la imagen no "respira".
            int sw = Math.Max(1, Math.Min(p.Width, (int)Math.Round(c * p.Width))), sh = Math.Max(1, Math.Min(p.Height, (int)Math.Round(d * p.Height)));
            int sx = Math.Max(0, Math.Min(p.Width - sw, (int)Math.Round(a * p.Width))), sy = Math.Max(0, Math.Min(p.Height - sh, (int)Math.Round(b * p.Height)));
            return new Box { Left = p.X + sx, Top = p.Y + sy, Right = p.X + sx + sw, Bottom = p.Y + sy + sh };
        }

        public void Dispose()
        {
            lock (gate)
            {
                Com.Free(ref target); Com.Free(ref processor); Com.Free(ref maker); Com.Free(ref chain); Com.Free(ref Manager);
                if (context != IntPtr.Zero)
                {
                    // Sin esto la ventana seguiria ocupada y no se podria volver a dibujar en ella.
                    new Slot<VoidFn>(110).On(context)(context);
                    new Slot<VoidFn>(111).On(context)(context);
                }
                Com.Free(ref videoContext); Com.Free(ref videoDevice); Com.Free(ref context); Com.Free(ref device);
            }
        }
    }
}
