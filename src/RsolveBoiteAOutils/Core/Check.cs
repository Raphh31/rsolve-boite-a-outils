using System.Collections.Generic;
using System.Linq;
using Rsolve.Disks;

namespace Rsolve.Core
{
    /// <summary>Un point vérifié (Bilan, scénarios) : domaine, niveau, constat et conseil.</summary>
    public class Check
    {
        public string Area = "";
        public string Text = "";
        public string Advice = "";
        public HealthLevel Level = HealthLevel.Good;

        public static Check Of(string area, HealthLevel level, string text, string advice = "")
            => new Check { Area = area, Level = level, Text = text ?? "", Advice = advice ?? "" };

        /// <summary>Gravité pour trier : à traiter (3), à surveiller (2), info (1), OK (0).</summary>
        public static int Severity(HealthLevel l)
            => l == HealthLevel.Bad ? 3 : l == HealthLevel.Caution ? 2 : l == HealthLevel.Unknown ? 1 : 0;

        /// <summary>Libellé court d'un niveau, pour les pastilles et le rapport.</summary>
        public static string LabelOf(HealthLevel l)
            => l == HealthLevel.Good ? "OK" : l == HealthLevel.Caution ? "À surveiller" : l == HealthLevel.Bad ? "À traiter" : "Info";

        /// <summary>
        /// Où régler ce point : texte du bouton, écran et carte à ouvrir. Une adresse « ms-settings: » ouvre les Paramètres
        /// de Windows. Null s'il n'y a rien à faire dans l'appli.
        /// </summary>
        public static (string label, string module, string card)? FixFor(Check c, bool winpe)
        {
            if (c == null || Severity(c.Level) < 2) return null;
            var a = c.Area;
            if (a == "Disque") return ("Voir le disque", "Disques", null);
            if (a == "Disque de Windows") return ("Cloner vers un SSD", "Image et clonage", "Cloner un disque entier");
            if (a.StartsWith("BitLocker")) return winpe ? ("Déverrouiller", "Outils WinPE", "BitLocker") : ((string, string, string)?)null;
            if (winpe) return null;
            if (a.StartsWith("Espace ")) return ("Libérer de la place", "Nettoyage", null);
            switch (a)
            {
                case "Antivirus": return ("Ouvrir Defender", "Réparations", "Analyse antivirus (Microsoft Defender)");
                case "Antivirus en double": return ("En désinstaller un", "Logiciels", null);
                case "Mises à jour Windows":
                case "Version de Windows": return ("Ouvrir Windows Update", "ms-settings:windowsupdate", null);
                case "Pilotes": return ("Réparer", "Périphérique disparu", null);
                case "Points de restauration": return ("Créer un point", "Réparations", "Créer un point de restauration");
                case "Activation": return ("Voir la licence", "Système", "Licence Windows");
                case "Démarrage": return ("Voir la liste", "Démarrage", null);
                case "Plantages (30 jours)": return ("Voir le détail", "Plantages", null);
                case "Batterie": return ("Voir la batterie", "Système", "Batterie");
                case "Températures au repos": return ("Voir les températures", "Performances", null);
                case "Certificats Secure Boot": return ("Ouvrir Windows Update", "ms-settings:windowsupdate", null);
                default: return null;
            }
        }

        /// <summary>
        /// Conseil à écrire dans le rapport du client : ceux qui parlent des écrans de l'appli sont pour le technicien.
        /// </summary>
        public static string ClientAdvice(Check c)
        {
            var t = c?.Advice ?? "";
            foreach (var w in new[] { "Module ", "module ", "Réparations >", "Réparer >", "Outils WinPE", "manage-bde", "Bilan" })
                if (t.Contains(w)) return "";
            return t;
        }

        /// <summary>Phrase de synthèse d'une liste de points (« 2 point(s) à traiter, 1 à surveiller »).</summary>
        public static string Headline(IEnumerable<Check> checks)
        {
            var list = checks?.ToList() ?? new List<Check>();
            var bad = list.Count(c => c.Level == HealthLevel.Bad);
            var caution = list.Count(c => c.Level == HealthLevel.Caution);
            return bad > 0 ? bad + " point(s) à traiter en priorité" + (caution > 0 ? ", " + caution + " à surveiller" : "")
                : caution > 0 ? caution + " point(s) à surveiller, rien d'urgent"
                // Une santé qu'on n'a pas pu lire n'est pas une bonne santé
                : list.Any(c => c.Area == "Disque" && c.Level == HealthLevel.Unknown) ? "Rien d'anormal trouvé, mais la santé d'un disque n'a pas pu être lue"
                : "Tout est en ordre";
        }

        /// <summary>
        /// Points améliorés entre le premier et le dernier bilan de la séance (même domaine, présent une seule fois
        /// dans chaque bilan, passé de « à traiter » ou « à surveiller » à un meilleur niveau connu).
        /// Sert au rapport : montrer au client ce qui a changé grâce à l'intervention.
        /// </summary>
        public static List<(string area, string before, string after)> Improvements(IList<Check> before, IList<Check> after)
        {
            var result = new List<(string, string, string)>();
            if (before == null || after == null) return result;
            foreach (var group in before.GroupBy(c => c.Area))
            {
                if (group.Count() != 1) continue;
                var now = after.Where(c => c.Area == group.Key).ToList();
                if (now.Count != 1) continue;
                var b = group.First();
                var a = now[0];
                if (Severity(b.Level) < 2 || a.Level == HealthLevel.Unknown || Severity(a.Level) >= Severity(b.Level)) continue;
                result.Add((b.Area, b.Text, a.Text));
            }
            return result;
        }
    }
}
