using System.Globalization;

namespace Vistazo
{
    /// <summary>Cada texto se escribe en los dos idiomas en el lugar donde se usa: asi no puede faltar ninguno.</summary>
    static class L
    {
        /// <summary>"es" o "en".</summary>
        public static string Code { get; private set; }
        static L() { Code = Windows; }

        static string Windows { get { return CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "es" ? "es" : "en"; } }

        /// <summary>Con "" usa el de Windows.</summary>
        public static void Use(string code) { Code = code == "es" || code == "en" ? code : Windows; }

        public static string T(string es, string en) { return Code == "es" ? es : en; }
    }
}
