using System;
using System.Drawing;

namespace Vistazo
{
    /// <summary>Zoom sobre una imagen: cuanto se agranda y que parte se ve. Vale igual para fotos y videos.</summary>
    class Zoom
    {
        double scale = 1;               // 1: la imagen entera, ajustada a la ventana
        double x = 0.5, y = 0.5;        // punto de la imagen que cae en el centro de la ventana, de 0 a 1

        public bool On { get { return scale > 1; } }
        public void Reset() { scale = 1; x = y = 0.5; }

        /// <summary>Cuanto se reduce o agranda la imagen para que quepa entera.</summary>
        static double Fit(Size area, Size image, bool enlarge)
        {
            double k = Math.Min(area.Width / (double)Math.Max(1, image.Width), area.Height / (double)Math.Max(1, image.Height));
            return enlarge ? k : Math.Min(1, k);
        }

        /// <summary>Donde queda la imagen entera. Con zoom se sale de la ventana.</summary>
        /// <param name="enlarge">Agrandar las que son mas pequeñas que la ventana.</param>
        public RectangleF Place(Size area, Size image, bool enlarge)
        {
            double k = Fit(area, image, enlarge) * scale, w = Math.Max(1, image.Width * k), h = Math.Max(1, image.Height * k);
            return new RectangleF((float)Side(area.Width, w, ref x), (float)Side(area.Height, h, ref y), (float)w, (float)h);
        }
        /// <summary>Si cabe, centrada; si no, sin dejar hueco en los bordes.</summary>
        static double Side(double area, double size, ref double center)
        {
            if (size <= area) { center = 0.5; return (area - size) / 2; }
            double at = Math.Max(area - size, Math.Min(0, area / 2 - center * size));
            center = (area / 2 - at) / size;
            return at;
        }

        /// <summary>Acerca o aleja dejando quieto lo que hay bajo el raton. Devuelve si ha cambiado algo.</summary>
        /// <param name="notches">Pasos de la rueda; los paneles tactiles mandan fracciones.</param>
        public bool Wheel(Point at, double notches, Size area, Size image, bool enlarge)
        {
            var r = Place(area, image, enlarge);
            double max = Math.Max(8, 8 / Fit(area, image, enlarge)); // hasta ver cada pixel a 8x
            double to = Math.Max(1, Math.Min(max, scale * Math.Pow(1.25, notches)));
            if (to < 1.01) to = 1;
            if (to == scale) return false;
            double px = Math.Max(0, Math.Min(1, (at.X - r.X) / r.Width)), py = Math.Max(0, Math.Min(1, (at.Y - r.Y) / r.Height));
            double w = r.Width * to / scale, h = r.Height * to / scale;
            scale = to;
            x = (area.Width / 2.0 - at.X) / w + px;
            y = (area.Height / 2.0 - at.Y) / h + py;
            return true;
        }

        /// <summary>Mueve la imagen con el raton.</summary>
        public void Drag(int dx, int dy, Size area, Size image, bool enlarge)
        {
            var r = Place(area, image, enlarge);
            x -= dx / (double)r.Width;
            y -= dy / (double)r.Height;
        }
    }
}
