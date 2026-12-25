using System;
using System.Runtime.InteropServices;

namespace Vistazo
{
    /// <summary>La papelera de Windows. Si el archivo no cabe en ella, Windows avisa antes de borrarlo del todo.</summary>
    static class Trash
    {
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct Operation
        {
            public IntPtr Window;
            public uint Kind;
            public string From, To;
            public ushort Flags;
            public int Aborted;
            public IntPtr Names;
            public string Title;
        }

        const uint Delete = 3;
        const ushort Undo = 0x40, NoConfirm = 0x10, WarnIfPermanent = 0x4000, Silent = 4;

        [DllImport("shell32.dll", CharSet = CharSet.Unicode)] static extern int SHFileOperationW(ref Operation o);

        public static bool Send(IntPtr window, string path)
        {
            // La lista de archivos termina en dos ceros: uno aqui y el otro lo pone el texto.
            var o = new Operation { Window = window, Kind = Delete, From = path + "\0", Flags = Undo | NoConfirm | WarnIfPermanent | Silent };
            return SHFileOperationW(ref o) == 0 && o.Aborted == 0;
        }
    }
}
