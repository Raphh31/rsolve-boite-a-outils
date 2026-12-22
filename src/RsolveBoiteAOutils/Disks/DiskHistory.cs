using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace Rsolve.Disks
{
    /// <summary>
    /// Relevé de santé d'un disque à chaque passage, gardé dans la fiche du PC. Un disque avec 8 secteurs réalloués depuis
    /// trois ans va bien ; le même qui en gagne 8 entre deux passages est en train de mourir. C'est l'évolution qui compte.
    /// Sans accès au disque : testé dans tests/Logique.
    /// </summary>
    public class DiskRecord
    {
        public DateTime When;
        public string Serial = "", Model = "";
        public int Health;
        public long? Hours, Written, Reallocated, Pending, Uncorrectable;
        public int? LifeLeft;

        const string Stamp = "yyyy-MM-dd HH:mm";

        public static DiskRecord Of(DiskInfo d) => new DiskRecord
        {
            When = DateTime.Now, Serial = (d.Serial ?? "").Trim(), Model = d.Title, Health = d.Health, Hours = d.PowerOnHours, Written = d.BytesWritten,
            Reallocated = d.Reallocated, Pending = d.Pending, Uncorrectable = d.IsNvme && d.Nvme != null ? (long)Math.Min((double)d.Nvme.MediaErrors, long.MaxValue / 2) : d.Uncorrectable, LifeLeft = d.LifeLeft,
        };

        public string Line()
            => string.Join("\t", When.ToString(Stamp, CultureInfo.InvariantCulture), Clean(Serial), Clean(Model), Health.ToString(CultureInfo.InvariantCulture),
                N(Hours), N(Written), N(Reallocated), N(Pending), N(Uncorrectable), N(LifeLeft));

        static string N(long? v) => v.HasValue ? v.Value.ToString(CultureInfo.InvariantCulture) : "";
        static string Clean(string s) => (s ?? "").Replace('\t', ' ').Replace('\n', ' ').Replace('\r', ' ');

        public static DiskRecord Parse(string line)
        {
            var p = (line ?? "").Split('\t');
            if (p.Length < 10 || !DateTime.TryParseExact(p[0], Stamp, CultureInfo.InvariantCulture, DateTimeStyles.None, out var when)) return null;
            long? L(string s) => long.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out var v) ? v : (long?)null;
            return new DiskRecord
            {
                When = when, Serial = p[1], Model = p[2], Health = (int)(L(p[3]) ?? 0), Hours = L(p[4]), Written = L(p[5]),
                Reallocated = L(p[6]), Pending = L(p[7]), Uncorrectable = L(p[8]), LifeLeft = (int?)L(p[9]),
            };
        }

        /// <summary>
        /// Ce qui a changé depuis un ancien relevé du même disque, et si c'est inquiétant. Null si ce n'est pas le même disque
        /// ou si le relevé date de moins d'un jour.
        /// </summary>
        public static (string text, bool worse)? Compare(DiskRecord old, DiskRecord now)
        {
            if (old == null || now == null || old.Serial.Length < 4 || !old.Serial.Equals(now.Serial, StringComparison.OrdinalIgnoreCase)) return null;
            var days = (now.When - old.When).TotalDays;
            if (days < 1) return null;
            var parts = new List<string>();
            var worse = false;
            void More(long? a, long? b, string one)
            {
                if (!a.HasValue || !b.HasValue || b <= a) return;
                parts.Add("+" + (b - a) + " " + one);
                worse = true;
            }
            More(old.Reallocated, now.Reallocated, "secteur(s) réalloué(s)");
            More(old.Pending, now.Pending, "secteur(s) instable(s)");
            More(old.Uncorrectable, now.Uncorrectable, "erreur(s) non corrigible(s)");
            if (old.LifeLeft.HasValue && now.LifeLeft.HasValue && now.LifeLeft < old.LifeLeft)
            {
                var lost = old.LifeLeft.Value - now.LifeLeft.Value;
                parts.Add("usure +" + lost + " %");
                // À ce rythme, moins de deux ans devant lui
                if (days >= 60 && now.LifeLeft.Value / (lost / days) < 730) { worse = true; parts.Add("fin de vie estimée dans " + Math.Max(1, (int)(now.LifeLeft.Value / (lost / days) / 30)) + " mois à ce rythme"); }
            }
            if (old.Written.HasValue && now.Written > old.Written) parts.Add(Core.Fmt.Size(now.Written.Value - old.Written.Value) + " écrits");
            if (parts.Count == 0) parts.Add("rien n'a bougé");
            return ("Depuis le " + old.When.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture) + " : " + string.Join(", ", parts) + ".", worse);
        }

        /// <summary>Relevé de référence pour comparer : le plus ancien du même disque dans l'année, sinon le plus récent d'avant.</summary>
        public static DiskRecord Reference(IEnumerable<DiskRecord> history, DiskRecord now)
        {
            var same = history.Where(r => r != null && r.Serial.Length >= 4 && r.Serial.Equals(now.Serial, StringComparison.OrdinalIgnoreCase) && (now.When - r.When).TotalDays >= 1).OrderBy(r => r.When).ToList();
            return same.FirstOrDefault(r => (now.When - r.When).TotalDays <= 400) ?? same.LastOrDefault();
        }
    }
}
