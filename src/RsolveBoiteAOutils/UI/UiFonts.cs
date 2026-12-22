using System;
using System.Collections.Generic;
using System.Drawing;
using System.Runtime.InteropServices;
using Rsolve.Core;

namespace Rsolve.UI
{
    /// <summary>
    /// Polices dans WinPE : l'image de Microsoft n'a pas toutes les variantes de Segoe UI. Quand la normale manque,
    /// Windows prend l'italique et toute l'appli penche. On vérifie ce qui sort vraiment et on prend la suivante au besoin.
    /// </summary>
    static class UiFonts
    {
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct TEXTMETRIC
        {
            public int Height, Ascent, Descent, InternalLeading, ExternalLeading, AveCharWidth, MaxCharWidth, Weight, Overhang, DigitizedAspectX, DigitizedAspectY;
            public char FirstChar, LastChar, DefaultChar, BreakChar;
            public byte Italic, Underlined, StruckOut, PitchAndFamily, Charset;
        }

        [DllImport("gdi32.dll")] static extern IntPtr CreateCompatibleDC(IntPtr dc);
        [DllImport("gdi32.dll")] static extern bool DeleteDC(IntPtr dc);
        [DllImport("gdi32.dll")] static extern IntPtr SelectObject(IntPtr dc, IntPtr o);
        [DllImport("gdi32.dll")] static extern bool DeleteObject(IntPtr o);
        [DllImport("gdi32.dll", CharSet = CharSet.Unicode)] static extern bool GetTextMetrics(IntPtr dc, out TEXTMETRIC tm);

        static readonly Dictionary<string, string> Known = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        /// <summary>La police demandée si elle s'affiche droite, sinon la première qui marche.</summary>
        public static string Pick(string family)
        {
            if (!Env.IsWinPE) return family;
            lock (Known)
            {
                if (Known.TryGetValue(family, out var known)) return known;
                foreach (var f in new[] { family, "Tahoma", "Microsoft Sans Serif", "Arial", "Lucida Console" })
                    if (IsUpright(f)) return Known[family] = f;
                return Known[family] = family;
            }
        }

        /// <summary>Vrai si la police est installée et que sa variante normale n'est pas remplacée par l'italique.</summary>
        public static bool IsUpright(string family)
        {
            try
            {
                using (var f = new Font(family, 10f))
                {
                    if (!f.Name.Equals(family, StringComparison.OrdinalIgnoreCase)) return false;
                    var dc = CreateCompatibleDC(IntPtr.Zero);
                    var h = f.ToHfont();
                    try
                    {
                        var old = SelectObject(dc, h);
                        var ok = GetTextMetrics(dc, out var tm);
                        SelectObject(dc, old);
                        return !ok || tm.Italic == 0;
                    }
                    finally { DeleteObject(h); DeleteDC(dc); }
                }
            }
            catch { return false; }
        }
    }
}
