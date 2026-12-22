using System;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Rsolve.Core;

namespace Rsolve.Disks
{
    /// <summary>
    /// « Agrandir C: » quand la partition de récupération est au milieu : elle est supprimée puis recréée au bout du disque,
    /// comme le conseille Microsoft (reagentc /disable, suppression, agrandissement, nouvelle partition, reagentc /enable).
    /// L'environnement de récupération est d'abord rapatrié sur C: et contrôlé : sans lui, rien n'est touché.
    /// </summary>
    public static class RecoveryMover
    {
        public const string RecoveryGuid = "de94bba4-06d1-4d40-a16a-bfd50179d6ac";

        /// <summary>Partition de récupération collée derrière celle-ci et suivie d'espace libre, ou null.</summary>
        public static PartInfo Find(DiskLayout disk, PartInfo main)
        {
            var i = disk.Parts.FindIndex(p => !p.IsUnallocated && p.Offset == main.Offset);
            if (i < 0 || i + 2 >= disk.Parts.Count) return null;
            var rec = disk.Parts[i + 1];
            var free = disk.Parts[i + 2];
            return rec.Kind == "Récupération" && free.IsUnallocated && free.Size > 100L * 1024 * 1024 ? rec : null;
        }

        /// <summary>
        /// Vrai si l'environnement de récupération du Windows en cours est bien sur cette partition. Sinon c'est sans doute une
        /// partition d'usine du fabricant (retour à l'état d'origine) : on n'y touche pas.
        /// </summary>
        public static bool HoldsWinRe(string reagentInfo, int disk, int partition)
        {
            var m = Regex.Match(reagentInfo ?? "", @"harddisk(\d+)\\partition(\d+)", RegexOptions.IgnoreCase);
            return m.Success && int.Parse(m.Groups[1].Value) == disk && int.Parse(m.Groups[2].Value) == partition;
        }

        /// <summary>Tout le parcours sur le Windows en cours. Retourne (réussi, message).</summary>
        public static async Task<(bool ok, string message)> RunAsync(DiskLayout disk, PartInfo main, PartInfo rec, Action<string> log)
        {
            var tool = Runner.Sys("reagentc.exe");
            var info = await Task.Run(() => Runner.Capture(tool, "/info"));
            if (!HoldsWinRe(info, rec.Disk, rec.Number))
                return (false, "Cette partition de récupération n'est pas celle de Windows (sans doute la restauration d'usine du fabricant) : elle n'est pas touchée");
            log("> reagentc /disable (l'environnement de récupération revient sur C:)");
            var code = await Runner.RunAsync(tool, "/disable", log);
            var wim = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "System32", "Recovery", "Winre.wim");
            var safe = false;
            try { safe = File.Exists(wim) && new FileInfo(wim).Length > 100L * 1024 * 1024; } catch { }
            if (code != 0 || !safe)
            {
                await Runner.RunAsync(tool, "/enable", log);
                return (false, "L'environnement de récupération n'a pas pu être mis à l'abri sur C: : rien n'a été modifié");
            }
            var moved = await MoveAsync(disk, main, rec, log);
            log("> reagentc /enable");
            var enabled = await Runner.RunAsync(tool, "/enable", log);
            if (!moved) return (false, "Le déplacement n'est pas complet (voir le journal). Windows marche normalement" + (enabled == 0 ? " et la récupération est active" : ""));
            return enabled == 0 ? (true, "C: agrandi, récupération recréée au bout du disque")
                : (true, "C: agrandi. La récupération n'a pas pu être réactivée : relance « reagentc /enable » après un redémarrage");
        }

        /// <summary>Partie disque : supprime la récupération, agrandit la partition principale, recrée la récupération au bout.</summary>
        public static async Task<bool> MoveAsync(DiskLayout disk, PartInfo main, PartInfo rec, Action<string> log)
        {
            var free = disk.Parts[disk.Parts.FindIndex(p => p.Offset == rec.Offset && !p.IsUnallocated) + 1];
            // Au moins 1 Go : les mises à jour de l'environnement de récupération échouent quand sa partition est trop petite
            long recMb = Math.Max(rec.Size / 1048576, Math.Min(1024, free.Size / 1048576 / 4));
            long growMb = (rec.Size + free.Size) / 1048576 - recMb - 2;
            if (growMb < 100) { log("Pas assez de place à gagner."); return false; }

            var check = await PartitionService.Diskpart("select disk " + rec.Disk, "select partition " + rec.Number, "detail partition");
            if (!Regex.IsMatch(check.output, @"(?<!\d)" + rec.Offset + @"(?!\d)")) { log("Sécurité : diskpart ne pointe pas sur la bonne partition. Rien n'a été fait."); return false; }

            log("> Suppression de l'ancienne partition de récupération");
            var r = await PartitionService.Diskpart("select disk " + rec.Disk, "select partition " + rec.Number, "delete partition override");
            if (r.code != 0) { log(r.output.Trim()); return false; }
            log("> Agrandissement de " + Fmt.Num(growMb) + " Mo");
            r = await PartitionService.Diskpart("select disk " + main.Disk, "select partition " + main.Number, "extend size=" + growMb);
            var grown = r.code == 0;
            if (!grown) log(r.output.Trim());
            log("> Nouvelle partition de récupération");
            r = disk.Style == "GPT"
                ? await PartitionService.Diskpart("select disk " + main.Disk, "create partition primary", "format quick fs=ntfs label=\"Windows RE\"", "set id=" + RecoveryGuid + " override", "gpt attributes=0x8000000000000001")
                : await PartitionService.Diskpart("select disk " + main.Disk, "create partition primary", "format quick fs=ntfs label=\"Windows RE\"", "set id=27 override");
            if (r.code != 0) log(r.output.Trim());
            return grown && r.code == 0;
        }
    }
}
