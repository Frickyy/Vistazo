using System;
using System.Collections.Generic;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;

namespace Vistazo
{
    /// <summary>
    /// Llamadas a interfaces de Windows por su lugar en la tabla. A diferencia de los objetos COM de .NET, sirven
    /// desde cualquier hilo y se sueltan en el momento, algo necesario con cientos de fotogramas por segundo.
    /// </summary>
    class Slot<T> where T : class
    {
        readonly int index;
        IntPtr table;
        T call;
        public Slot(int index) { this.index = index; }
        public T On(IntPtr o)
        {
            IntPtr t = Marshal.ReadIntPtr(o);
            if (t != table) { call = (T)(object)Marshal.GetDelegateForFunctionPointer(Marshal.ReadIntPtr(t, index * IntPtr.Size), typeof(T)); table = t; }
            return call;
        }
    }

    static class Com
    {
        public static void Check(int hr) { if (hr < 0) Marshal.ThrowExceptionForHR(hr); }
        public static void Free(ref IntPtr o) { if (o != IntPtr.Zero) { Marshal.Release(o); o = IntPtr.Zero; } }
        public static IntPtr Query(IntPtr o, string iid)
        {
            Guid g = new Guid(iid);
            IntPtr r;
            Check(Marshal.QueryInterface(o, ref g, out r));
            return r;
        }

        static bool started;
        public static void Start() { if (!started) { Check(MFStartup(0x20070, 0)); started = true; } }

        [DllImport("mfplat.dll")] static extern int MFStartup(uint version, uint flags);
        [DllImport("mfplat.dll")] public static extern int MFCreateAttributes(out IntPtr a, uint size);
        [DllImport("mfplat.dll")] public static extern int MFCreateMediaType(out IntPtr t);
        [DllImport("mfplat.dll")] public static extern int MFCreateDXGIDeviceManager(out uint token, out IntPtr m);
        [DllImport("mfplat.dll", CharSet = CharSet.Unicode)] public static extern int MFCreateFile(int access, int open, int flags, string path, out IntPtr stream);
        [DllImport("mfreadwrite.dll")] public static extern int MFCreateSourceReaderFromByteStream(IntPtr stream, IntPtr attributes, out IntPtr reader);
    }

    // Firmas compartidas: "self" es siempre el objeto.
    delegate int SelfFn(IntPtr self);
    delegate int OutPtrFn(IntPtr self, out IntPtr o);
    delegate int OutIntFn(IntPtr self, out uint v);
    delegate int OutLongFn(IntPtr self, out long v);

    /// <summary>Formato de lo que entrega un lector: imagen o sonido.</summary>
    class Format
    {
        // ---- Video ----
        public Size Coded;           // con el relleno del codec: 1920x1088
        public bool Deep;            // 10 bits por color, si los fotogramas llegan por la memoria normal
        public Rectangle Picture;    // lo que se ve: 1920x1080
        public Size Display;         // ya girado y con pixeles cuadrados
        public int Turn;             // 0 a 3 cuartos de vuelta hacia la derecha
        public int Field;            // 0 progresivo, 1 o 2 entrelazado
        public uint Color;           // D3D11_VIDEO_PROCESSOR_COLOR_SPACE
        public long FrameTime;
        // ---- Sonido ----
        public int Channels, Hz;
        public uint Mask;
    }

    /// <summary>El archivo tiene esa pista, pero no se ha podido decodificar.</summary>
    class NoDecoder : COMException
    {
        public readonly string Codec;
        /// <summary>A Windows le falta el decodificador; si no, lo tiene pero no ha podido.</summary>
        public static bool Missing(int hr) { return hr == unchecked((int)0xC00D5212) || hr == unchecked((int)0xC00D36B4); }
        public NoDecoder(int hr, string codec) : base(codec, hr) { Codec = codec; }
    }

    /// <summary>
    /// Lee y decodifica una pista. El video y el sonido usan lectores distintos, y asi cada uno avanza y salta
    /// en su hilo sin esperar al otro. Los tiempos van en unidades de 100 ns.
    /// </summary>
    class Reader : ISoundSource, IVideoSource
    {
        public const int NoStream = unchecked((int)0xC00D36B3);
        const uint All = 0xFFFFFFFE, FirstVideo = 0xFFFFFFFC, FirstAudio = 0xFFFFFFFD, Source = 0xFFFFFFFF;

        delegate int LockFn(IntPtr self, out IntPtr data, out uint max, out uint length);
        delegate int SelectFn(IntPtr self, uint stream, int on);
        delegate int GetTypeFn(IntPtr self, uint stream, out IntPtr type);
        delegate int SetTypeFn(IntPtr self, uint stream, IntPtr reserved, IntPtr type);
        delegate int SeekFn(IntPtr self, ref Guid format, IntPtr value);
        delegate int ReadFn(IntPtr self, uint stream, uint control, out uint actual, out uint flags, out long time, out IntPtr sample);
        delegate int PropertyFn(IntPtr self, uint stream, ref Guid key, IntPtr value);
        delegate int GetIntFn(IntPtr self, ref Guid key, out uint v);
        delegate int GetLongFn(IntPtr self, ref Guid key, out ulong v);
        delegate int GetBlobFn(IntPtr self, ref Guid key, byte[] data, uint size, out uint used);
        delegate int SetIntFn(IntPtr self, ref Guid key, uint v);
        delegate int SetGuidFn(IntPtr self, ref Guid key, ref Guid v);
        delegate int GetGuidFn(IntPtr self, ref Guid key, out Guid v);
        delegate int NativeTypeFn(IntPtr self, uint stream, uint index, out IntPtr type);
        delegate int SetPtrFn(IntPtr self, ref Guid key, IntPtr v);

        static Guid Major = new Guid("48eba18e-f8c9-4687-bf11-0a74c9f96a8f"), Sub = new Guid("f7e34c9a-42e8-4714-b74b-cb29d72c35e5"),
            VideoType = new Guid("73646976-0000-0010-8000-00aa00389b71"), AudioType = new Guid("73647561-0000-0010-8000-00aa00389b71"),
            Nv12 = new Guid("3231564e-0000-0010-8000-00aa00389b71"), P010 = new Guid("30313050-0000-0010-8000-00aa00389b71"),
            Float = new Guid("00000003-0000-0010-8000-00aa00389b71");

        readonly bool video;
        readonly string kinds;       // las pistas de un MP4, y cual de ellas toca
        readonly int track;
        uint stream;
        readonly Slot<ReadFn> read = new Slot<ReadFn>(9);
        readonly IntPtr variant = Marshal.AllocHGlobal(24);
        IntPtr reader;
        long shift;                  // de los tiempos de Windows a los del archivo

        public Format Format { get; private set; }
        public long Duration { get; private set; }
        public bool End { get; private set; }
        /// <summary>Nombre del codec de la pista, o null si no se sabe.</summary>
        public string Codec { get; private set; }

        public Reader(string path, bool video, IntPtr manager)
        {
            this.video = video;
            try
            {
                Mp4.Find(path, video, out shift, out kinds, out track);
                int hr = Open(path, video, manager, false);
                // Hay codecs que no dan NV12 (MJPEG, AVI sin comprimir): se pide a Windows que lo convierta.
                if (hr < 0 && video && hr != NoStream) { int second = Open(path, true, manager, true); if (second >= 0) hr = second; }
                if (hr < 0 && Codec != null) throw new NoDecoder(hr, Codec);
                Com.Check(hr);
                ReadFormat();
                Guid duration = new Guid("6c990d33-bb8e-477a-8598-0d5d96fcd88a");
                Clear();
                if (new Slot<PropertyFn>(12).On(reader)(reader, Source, ref duration, variant) >= 0) Duration = Marshal.ReadInt64(variant, 8);
                if (-shift >= Duration) shift = 0; // no tiene sentido: no quedaria nada
            }
            catch { Dispose(); throw; }
        }

        int Open(string path, bool video, IntPtr manager, bool convert)
        {
            Com.Free(ref reader);
            IntPtr file, options, type = IntPtr.Zero;
            Com.Check(Com.MFCreateFile(1, 0, 0, Folder.Reach(path), out file)); // solo lectura; vale cualquier nombre, tambien con # o %
            Com.Check(Com.MFCreateAttributes(out options, 3));
            try
            {
                if (video)
                {
                    SetPtr(options, "ec822da2-e1e9-4b29-a0d8-563c719f5269", manager); // decodificar en la grafica
                    SetInt(options, "a634a91c-822b-41b9-a494-4de4643612b0", 1);       // y usar tambien otros decodificadores por hardware
                    if (convert) SetInt(options, "0f81da2c-b537-4672-a8b2-a681b17307a3", 1);
                }
                int hr = Com.MFCreateSourceReaderFromByteStream(file, options, out reader);
                if (hr < 0) return hr;
                stream = Pick();
                var select = new Slot<SelectFn>(4).On(reader);
                select(reader, All, 0);
                hr = select(reader, stream, 1);
                if (hr < 0) return hr;
                Codec = ReadCodec();
                Com.Check(Com.MFCreateMediaType(out type));
                SetGuid(type, Major, video ? VideoType : AudioType);
                SetGuid(type, Sub, video ? Nv12 : Float);
                var set = new Slot<SetTypeFn>(7).On(reader);
                hr = set(reader, stream, IntPtr.Zero, type);
                if (hr < 0 && video && !convert)
                {
                    SetGuid(type, Sub, P010); // 10 bits
                    if (set(reader, stream, IntPtr.Zero, type) >= 0) hr = 0;
                }
                return hr;
            }
            finally { Com.Free(ref type); Com.Free(ref options); Com.Free(ref file); }
        }

        /// <summary>
        /// En los MP4, Windows cuenta las pistas de atras para adelante: si hay varias, como en los clips de OBS, "la primera"
        /// suele ser la ultima, que puede estar en silencio. Se busca la que toca comparando su lista con la del archivo.
        /// </summary>
        uint Pick()
        {
            uint usual = video ? FirstVideo : FirstAudio;
            char kind = video ? 'v' : 'a';
            if (track < 0 || kinds.IndexOf(kind) == kinds.LastIndexOf(kind)) return usual;
            var found = new List<uint>();
            string order = "", back = "";
            foreach (char k in kinds) back = k + back;
            for (uint i = 0; i < 100; i++)
            {
                IntPtr t;
                int hr = new Slot<NativeTypeFn>(5).On(reader)(reader, i, 0, out t);
                if (hr == NoStream) break;
                if (hr < 0) continue;
                Guid key = Major, v;
                hr = new Slot<GetGuidFn>(10).On(t)(t, ref key, out v);
                Com.Free(ref t);
                if (hr < 0 || v != VideoType && v != AudioType) continue;
                found.Add(i); order += v == VideoType ? "v" : "a";
            }
            return order == back ? found[found.Count - 1 - track] : order == kinds ? found[track] : usual;
        }

        static readonly Dictionary<string, string> Codecs = new Dictionary<string, string>
        {
            { "HEVC", "HEVC (H.265)" }, { "HVC1", "HEVC (H.265)" }, { "HEVS", "HEVC (H.265)" }, { "H264", "H.264" }, { "AVC1", "H.264" }, { "AV01", "AV1" }, { "VP90", "VP9" }, { "VP80", "VP8" },
            { "3f40f4f0", "H.264" }, { "e06d8026", "MPEG-2" }, { "e06d802c", "AC-3" }, { "a7fb87af", "E-AC-3" }, { "a2e58eb7", "DTS" }, { "eb27cec4", "TrueHD" }, { "8d2fd10b", "Vorbis" }
        };
        string ReadCodec()
        {
            IntPtr t;
            if (new Slot<NativeTypeFn>(5).On(reader)(reader, stream, 0, out t) < 0) return null;
            try
            {
                Guid key = Sub, v;
                if (new Slot<GetGuidFn>(10).On(t)(t, ref key, out v) < 0) return null;
                string start = v.ToString().Substring(0, 8), letters = Encoding.ASCII.GetString(v.ToByteArray(), 0, 4), name; // casi todos son cuatro letras
                if (Codecs.TryGetValue(start, out name) || Codecs.TryGetValue(letters.ToUpperInvariant(), out name)) return name;
                return Regex.IsMatch(letters, "^[A-Za-z0-9]{4}$") ? letters : L.T("desconocido", "an unknown format");
            }
            finally { Com.Free(ref t); }
        }

        void ReadFormat()
        {
            IntPtr t;
            Com.Check(new Slot<GetTypeFn>(6).On(reader)(reader, stream, out t));
            try
            {
                var f = new Format();
                if (!video)
                {
                    f.Channels = (int)GetInt(t, "37e48bf5-645e-4c5b-89de-ada9e29b696a", 2);
                    f.Hz = (int)GetInt(t, "5faeeae7-0290-4c31-9e8a-c534f68d9dba", 48000);
                    f.Mask = GetInt(t, "55fb5765-644a-4caf-8479-938983bb1588", 0);
                    Format = f;
                    return;
                }
                ulong size = GetLong(t, "1652c33d-d6b2-4012-b834-72030849a37d"), fps = GetLong(t, "c459a2e8-3d2c-4e44-b132-fee5156c7bb0"),
                    pixel = GetLong(t, "c6376a1e-8d0a-4027-be45-6d9a0ad39bb6");
                f.Coded = new Size((int)(size >> 32), (int)(size & 0xFFFFFFFF));
                f.Picture = new Rectangle(Point.Empty, f.Coded);
                var area = new byte[16]; // MFVideoArea
                uint used;
                Guid aperture = new Guid("d7388766-18fe-48c6-a177-ee894867c8c4");
                if (new Slot<GetBlobFn>(15).On(t)(t, ref aperture, area, 16, out used) >= 0 && used == 16)
                {
                    var r = new Rectangle(BitConverter.ToInt16(area, 2), BitConverter.ToInt16(area, 6), BitConverter.ToInt32(area, 8), BitConverter.ToInt32(area, 12));
                    if (r.Width > 0 && r.Height > 0 && f.Picture.Contains(r)) f.Picture = r;
                }
                f.Turn = (int)GetInt(t, "c380465d-2271-428c-9b83-ecea3b4a85c1", 0) / 90 % 4;
                double wide = (uint)pixel == 0 || pixel >> 32 == 0 ? 1 : (pixel >> 32) / (double)(uint)pixel;
                var shown = new Size(Math.Max(1, (int)Math.Round(f.Picture.Width * wide)), f.Picture.Height);
                f.Display = f.Turn % 2 == 0 ? shown : new Size(shown.Height, shown.Width);
                f.FrameTime = fps >> 32 == 0 || (uint)fps == 0 ? 333333 : (long)(10000000.0 * (uint)fps / (fps >> 32));
                uint mode = GetInt(t, "e2724bb8-e676-4806-b4b2-a8d6efb44ccd", 2);
                f.Field = mode == 3 ? 1 : mode == 4 ? 2 : 0;
                // Si el archivo no lo dice: BT.709 en alta definicion y BT.601 en el resto, como hacen todos.
                uint matrix = GetInt(t, "3e23d450-2c75-4d25-a00e-b91670d12327", 0), range = GetInt(t, "c21b8ee5-b956-4071-8daf-325edf5cab11", 0);
                bool hd = matrix == 0 ? f.Picture.Height >= 720 || f.Picture.Width >= 1280 : matrix != 2;
                f.Color = (hd ? 4u : 0u) | (range == 1 ? 2u : 1u) << 4;
                Format = f;
            }
            finally { Com.Free(ref t); }
        }

        /// <summary>El siguiente fotograma o trozo de sonido, o cero al llegar al final.</summary>
        public IntPtr Read(out long time)
        {
            while (true)
            {
                uint actual, flags;
                IntPtr sample;
                Com.Check(read.On(reader)(reader, stream, 0, out actual, out flags, out time, out sample));
                time += shift;
                if ((flags & 0x20) != 0) ReadFormat(); // el video cambia de formato a mitad
                if ((flags & 2) != 0) End = true;
                if (sample != IntPtr.Zero || End) return sample;
                if ((flags & 1) != 0) Com.Check(unchecked((int)0x80004005));
            }
        }

        readonly Slot<OutPtrFn> whole = new Slot<OutPtrFn>(41);
        readonly Slot<LockFn> lockBuffer = new Slot<LockFn>(3);
        readonly Slot<SelfFn> unlock = new Slot<SelfFn>(4);

        public int ReadSound(ref float[] to, out long time)
        {
            while (true)
            {
                IntPtr sample = Read(out time), buffer = IntPtr.Zero;
                if (sample == IntPtr.Zero) return 0;
                try
                {
                    Com.Check(whole.On(sample)(sample, out buffer));
                    IntPtr raw; uint max, length;
                    Com.Check(lockBuffer.On(buffer)(buffer, out raw, out max, out length));
                    int n = (int)length / 4, before = time >= 0 ? 0 : (int)Math.Min(n, Math.Round(-time * (double)Format.Hz / 10000000) * Format.Channels);
                    n -= before; // lo de antes del comienzo no se oye
                    if (to.Length < n) to = new float[n];
                    Marshal.Copy(raw + before * 4, to, 0, n);
                    unlock.On(buffer)(buffer);
                    if (before > 0) time = 0;
                    if (n > 0) return n;
                }
                finally { Com.Free(ref buffer); Marshal.Release(sample); }
            }
        }

        /// <summary>Salta al fotograma clave anterior a ese tiempo.</summary>
        public void Seek(long time)
        {
            End = false;
            Clear();
            Marshal.WriteInt16(variant, 20); // VT_I8
            time = Math.Max(0, time - shift);
            if (Duration > 0) time = Math.Min(Duration, time); // mas alla, Windows da un error; desde ahi ya se sigue leyendo
            Marshal.WriteInt64(variant, 8, time);
            Guid none = Guid.Empty;
            Com.Check(new Slot<SeekFn>(8).On(reader)(reader, ref none, variant));
        }

        void Clear() { for (int i = 0; i < 24; i += 4) Marshal.WriteInt32(variant, i, 0); }
        static uint GetInt(IntPtr o, string key, uint otherwise) { Guid k = new Guid(key); uint v; return new Slot<GetIntFn>(7).On(o)(o, ref k, out v) >= 0 ? v : otherwise; }
        static ulong GetLong(IntPtr o, string key) { Guid k = new Guid(key); ulong v; return new Slot<GetLongFn>(8).On(o)(o, ref k, out v) >= 0 ? v : 0; }
        static void SetInt(IntPtr o, string key, uint v) { Guid k = new Guid(key); new Slot<SetIntFn>(21).On(o)(o, ref k, v); }
        static void SetGuid(IntPtr o, Guid key, Guid v) { new Slot<SetGuidFn>(24).On(o)(o, ref key, ref v); }
        static void SetPtr(IntPtr o, string key, IntPtr v) { Guid k = new Guid(key); new Slot<SetPtrFn>(27).On(o)(o, ref k, v); }

        public void Dispose() { Com.Free(ref reader); Marshal.FreeHGlobal(variant); }
    }
}
