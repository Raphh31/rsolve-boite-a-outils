using System;
using System.Text.RegularExpressions;

namespace Rsolve.Disks
{
    /// <summary>
    /// Firmwares de SSD connus pour un défaut grave, avec la version qui le corrige.
    /// Sources : annonces des fabricants et de Puget Systems, reprises par Tom's Hardware, heise, AnandTech.
    /// </summary>
    public static class FirmwareAdvisor
    {
        class Rule
        {
            public Regex Model;
            public Func<string, bool> Affected;
            public bool Critical;
            public string Problem;
            public string Advice;
        }

        static int Num(string fw, int fallback = int.MaxValue)
        {
            var m = Regex.Match(fw ?? "", @"\d{4,}");
            return m.Success && int.TryParse(m.Value, out var v) ? v : fallback;
        }

        static readonly Rule[] Rules =
        {
            new Rule
            {
                Model = new Regex(@"980\s*PRO", RegexOptions.IgnoreCase),
                Affected = fw => Regex.IsMatch(fw, @"^[0-3]B2QGXA7$", RegexOptions.IgnoreCase),
                Critical = true,
                Problem = "Firmware connu pour faire passer le SSD en lecture seule d'un coup (Samsung 980 PRO, firmware 3B2QGXA7 et antérieurs).",
                Advice = "Mets à jour le firmware en 5B2QGXA7 ou plus récent avec Samsung Magician, après une sauvegarde. Un SSD déjà passé en lecture seule ne se répare pas, mais ses données restent copiables.",
            },
            new Rule
            {
                Model = new Regex(@"990\s*PRO", RegexOptions.IgnoreCase),
                Affected = fw => fw.Equals("0B2QJXD7", StringComparison.OrdinalIgnoreCase),
                Critical = true,
                Problem = "Firmware d'origine du Samsung 990 PRO (0B2QJXD7) : la santé du SSD baisse anormalement vite.",
                Advice = "Mets à jour le firmware (1B2QJXD7 ou plus récent) avec Samsung Magician. La mise à jour arrête l'usure anormale mais ne rend pas les pourcentages déjà perdus.",
            },
            new Rule
            {
                // SN770 (WDS…3X0E), SN770M (…3X0G), SanDisk Extreme M.2 (SDSSDX3N)
                Model = new Regex(@"SN770|WDS\d+[GT]\d*3X0[EG]|SDSSDX3N", RegexOptions.IgnoreCase),
                Affected = fw => fw.EndsWith("WD", StringComparison.OrdinalIgnoreCase) && Num(fw) < 731130,
                Critical = true,
                Problem = "Firmware qui provoque des écrans bleus avec Windows 11 24H2 (gestion de la mémoire HMB).",
                Advice = "Mets à jour le firmware en 731130WD ou plus récent avec WD Dashboard (ou SanDisk Dashboard), après une sauvegarde.",
            },
            new Rule
            {
                Model = new Regex(@"SN580|WDS\d+[GT]\d*3B0E", RegexOptions.IgnoreCase),
                Affected = fw => fw.EndsWith("WD", StringComparison.OrdinalIgnoreCase) && Num(fw) < 281050,
                Critical = true,
                Problem = "Firmware qui provoque des écrans bleus avec Windows 11 24H2 (gestion de la mémoire HMB).",
                Advice = "Mets à jour le firmware en 281050WD ou plus récent avec WD Dashboard, après une sauvegarde.",
            },
            new Rule
            {
                Model = new Regex(@"SN5000|WDS\d+[GT]\d*4B0E", RegexOptions.IgnoreCase),
                Affected = fw => fw.EndsWith("WD", StringComparison.OrdinalIgnoreCase) && Num(fw) < 291020,
                Critical = true,
                Problem = "Firmware qui provoque des écrans bleus avec Windows 11 24H2 (gestion de la mémoire HMB).",
                Advice = "Mets à jour le firmware en 291020WD ou plus récent avec WD Dashboard, après une sauvegarde.",
            },
            new Rule
            {
                Model = new Regex(@"\bM4-CT|C400-MTFD|MTFDDA[CK]\d+MAM", RegexOptions.IgnoreCase),
                Affected = fw => fw == "0001" || fw == "0002" || fw == "0009",
                Critical = true,
                Problem = "Crucial m4 / Micron C400 avec un ancien firmware : écran bleu toutes les heures une fois passé 5 184 heures d'utilisation.",
                Advice = "Mets à jour le firmware en 0309 ou plus récent (outil de Crucial). Les données ne sont pas touchées par la mise à jour.",
            },
            new Rule
            {
                Model = new Regex(@"840\s*EVO", RegexOptions.IgnoreCase),
                Affected = fw => !fw.Equals("EXT0DB6Q", StringComparison.OrdinalIgnoreCase),
                Critical = false,
                Problem = "Samsung 840 EVO sans le dernier firmware : les anciens fichiers se relisent de plus en plus lentement.",
                Advice = "Mets à jour le firmware en EXT0DB6Q avec Samsung Magician pour retrouver la vitesse de lecture.",
            },
        };

        /// <summary>Ajoute l'alerte firmware au diagnostic du disque si son firmware est concerné.</summary>
        public static void Apply(DiskInfo d)
        {
            var fw = (d.Firmware ?? "").Trim();
            if (fw.Length == 0) return;
            var model = d.Model ?? "";
            foreach (var r in Rules)
            {
                if (!r.Model.IsMatch(model)) continue;
                bool hit;
                try { hit = r.Affected(fw); } catch { hit = false; }
                if (!hit) continue;
                d.Problems.Insert(0, r.Problem);
                d.Advice.Insert(0, r.Advice);
                d.FirmwareWarning = r.Problem;
                if (r.Critical && d.Level == HealthLevel.Good)
                {
                    d.Level = HealthLevel.Caution;
                    d.Advice.RemoveAll(a => a.StartsWith("Rien à signaler", StringComparison.Ordinal));
                }
                return;
            }
        }
    }
}
