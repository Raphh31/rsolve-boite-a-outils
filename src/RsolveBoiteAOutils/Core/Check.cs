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

        /// <summary>Phrase de synthèse d'une liste de points (« 2 point(s) à traiter, 1 à surveiller »).</summary>
        public static string Headline(IEnumerable<Check> checks)
        {
            var list = checks?.ToList() ?? new List<Check>();
            var bad = list.Count(c => c.Level == HealthLevel.Bad);
            var caution = list.Count(c => c.Level == HealthLevel.Caution);
            return bad > 0 ? bad + " point(s) à traiter en priorité" + (caution > 0 ? ", " + caution + " à surveiller" : "")
                : caution > 0 ? caution + " point(s) à surveiller, rien d'urgent" : "Tout est en ordre";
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
