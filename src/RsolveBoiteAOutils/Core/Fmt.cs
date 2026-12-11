using System.Globalization;

namespace Rsolve.Core
{
    public static class Fmt
    {
        static readonly CultureInfo Fr = CultureInfo.GetCultureInfo("fr-FR");

        /// <summary>Taille en unités décimales (comme les fabricants de disques : 1 To = 10^12 octets).</summary>
        public static string Size(long bytes, bool decimalUnits = true)
        {
            if (bytes <= 0) return "0";
            string[] u = { "o", "Ko", "Mo", "Go", "To", "Po" };
            double k = decimalUnits ? 1000 : 1024, v = bytes;
            int i = 0;
            while (v >= k && i < u.Length - 1) { v /= k; i++; }
            return v.ToString(v >= 100 || i == 0 ? "0" : "0.#", Fr) + " " + u[i];
        }

        public static string Num(long n) => n.ToString("#,0", Fr);

        public static string Hours(long hours)
        {
            if (hours < 48) return Num(hours) + " h";
            var days = hours / 24.0;
            if (days < 365) return Num(hours) + " h (" + ((int)days) + " jours)";
            return Num(hours) + " h (" + (days / 365).ToString("0.#", Fr) + " ans)";
        }
    }
}
