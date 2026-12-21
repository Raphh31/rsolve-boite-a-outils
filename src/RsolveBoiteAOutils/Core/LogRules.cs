using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace Rsolve.Core
{
    /// <summary>Règles de lecture des sorties de commandes (sans dépendance Windows : testées dans tests/Logique).</summary>
    public static class LogRules
    {
        static readonly Regex Percent = new Regex(@"\d{1,3}([.,]\d+)?\s?%", RegexOptions.Compiled);

        /// <summary>
        /// « Signature » d'une ligne d'avancement : deux lignes qui ne diffèrent que par le pourcentage ont la même,
        /// la nouvelle remplace alors l'ancienne. Null si ce n'est pas une ligne d'avancement.
        /// </summary>
        public static string ProgressKey(string line)
        {
            if (string.IsNullOrWhiteSpace(line) || line.Length > 160 || !Percent.IsMatch(line)) return null;
            var b = new StringBuilder();
            foreach (var c in line)
                if (!char.IsDigit(c) && c != '=' && c != '.' && c != ',' && !char.IsWhiteSpace(c)) b.Append(c);
            return b.ToString();
        }

        public enum SfcResult { Unknown, Clean, Repaired, NotAllRepaired, CouldNotRun }

        /// <summary>
        /// Résultat de « sfc /scannow ». Le code de retour ne dit pas grand-chose : c'est la phrase finale qui compte
        /// (Windows en français ou en anglais).
        /// </summary>
        public static SfcResult ReadSfc(string output)
        {
            var t = Fold(output);
            if (Has(t, "n'a trouve aucune violation", "did not find any integrity violations", "aucune violation d'integrite")) return SfcResult.Clean;
            if (Has(t, "mais n'a pas pu reparer", "mais n'a pu reparer", "mais n'a pas reussi a reparer", "but was unable to fix")) return SfcResult.NotAllRepaired;
            if (Has(t, "et les a repares", "and successfully repaired", "les a repares avec succes")) return SfcResult.Repaired;
            if (Has(t, "n'a pas pu effectuer l'operation", "could not perform the requested operation", "redemarrage pour terminer", "requires reboot to complete", "pending which requires reboot")) return SfcResult.CouldNotRun;
            return SfcResult.Unknown;
        }

        static bool Has(string t, params string[] any) => any.Any(t.Contains);

        /// <summary>Minuscules, sans accents, espaces simples et apostrophe droite : pour comparer des phrases.</summary>
        public static string Fold(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            var b = new StringBuilder();
            foreach (var c in s.Replace('\u2019', '\'').Replace("\0", "").Normalize(NormalizationForm.FormD))
                if (System.Globalization.CharUnicodeInfo.GetUnicodeCategory(c) != System.Globalization.UnicodeCategory.NonSpacingMark)
                    b.Append(char.IsWhiteSpace(c) || c == '\u00A0' || c == '\u202F' ? ' ' : char.ToLowerInvariant(c));
            return Regex.Replace(b.ToString().Replace("œ", "oe"), " +", " ").Trim();
        }
    }
}
