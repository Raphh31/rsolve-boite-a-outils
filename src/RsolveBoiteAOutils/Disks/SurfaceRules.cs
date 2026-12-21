using System;
using Rsolve.Core;

namespace Rsolve.Disks
{
    /// <summary>Comment lire un test de surface (sans dépendance Windows, testé).</summary>
    public static class SurfaceRules
    {
        // 0 = pas lu, 1 = rapide, 2 = correct, 3 = lent, 4 = très lent, 5 = illisible
        public static byte StateOf(bool ok, double ms) => !ok ? (byte)5 : ms < 30 ? (byte)1 : ms < 150 ? (byte)2 : ms < 500 ? (byte)3 : (byte)4;

        /// <summary>
        /// Erreurs Windows qui veulent dire « le disque n'est plus là » (débranché, dock coupé) et pas « zone abîmée » :
        /// sans ça, une clé retirée en plein test passerait pour un disque mort.
        /// </summary>
        public static bool IsGone(int win32) => win32 == 2 || win32 == 6 || win32 == 21 || win32 == 55 || win32 == 433 || win32 == 995 || win32 == 1006 || win32 == 1110 || win32 == 1112 || win32 == 1167;

        /// <summary>Conclusion affichée et notée au rapport. counts : nombre de blocs par état ; quick : test par échantillon.</summary>
        public static (HealthLevel level, string text) Verdict(int[] counts, long done, long total, bool quick)
        {
            if (done <= 0) return (HealthLevel.Unknown, "Rien n'a été lu.");
            var pct = total > 0 ? 100.0 * done / total : 0;
            bool partial = done < total;
            var part = partial ? " sur la partie lue (" + (pct < 1 ? "moins de 1" : Math.Floor(pct).ToString("0")) + " % du test)" : "";
            if (counts[5] > 0)
                return (HealthLevel.Bad, "Zones illisibles" + part + " : le disque est abîmé. Sauvegarde les données en priorité et prévois son remplacement.");
            // En proportion : 200 blocs lents sur un million ne veulent rien dire, 200 sur 4 000 beaucoup
            var slow = (double)(counts[3] + counts[4] * 5) / done;
            if (counts[4] > 10 && slow > 0.0005 || counts[3] + counts[4] > 20 && slow > 0.005)
                return (HealthLevel.Caution, "Aucune zone illisible" + part + ", mais des zones lentes, même à la deuxième lecture : le disque fatigue. Surveille-le et garde une sauvegarde à jour.");
            if (partial) return (HealthLevel.Unknown, "Rien d'anormal" + part + ". Le test n'est pas allé au bout : le reste du disque n'a pas été vérifié.");
            return (HealthLevel.Good, quick
                ? "Aucune zone illisible dans l'échantillon. Pour être sûr de tout le disque, lance le test complet."
                : "Surface en bon état : tout le disque a été lu, aucune zone illisible.");
        }
    }
}
