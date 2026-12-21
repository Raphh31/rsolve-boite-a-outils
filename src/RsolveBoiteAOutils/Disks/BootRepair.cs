using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Rsolve.Core;

namespace Rsolve.Disks
{
    /// <summary>
    /// Recrée les fichiers de démarrage d'un Windows, sur la partition de démarrage du BON disque.
    /// Sans « /s », bcdboot écrit sur la partition système du moment : dans WinPE, ça peut être la clé USB
    /// du technicien, et le PC du client ne démarre toujours pas.
    /// </summary>
    public static class BootRepair
    {
        /// <summary>windows : « D:\Windows ». Retourne vrai si les fichiers de démarrage sont bien là à la fin.</summary>
        public static async Task<(bool ok, string message)> RepairAsync(string windows, Action<string> log)
        {
            var layouts = await Task.Run(() => PartitionService.Read());
            var letter = char.ToUpperInvariant(windows[0]);
            var disk = layouts.FirstOrDefault(d => d.Parts.Any(p => char.ToUpperInvariant(p.Letter) == letter));
            if (disk == null) return (false, "Disque de " + windows + " introuvable");
            var gpt = disk.Style == "GPT";

            var boot = gpt ? FindEfi(layouts, disk) : FindActive(disk, letter);
            if (boot == null)
                return (false, "Aucune partition EFI sur ce PC : le disque a sans doute été mal cloné ou effacé en partie. Crée une partition EFI de 100 Mo (FAT32), ou réinstalle Windows en gardant les données");
            log("Partition de démarrage : disque " + boot.Disk + ", partition " + boot.Number + " (" + (gpt ? "EFI" : boot.Letter == letter ? "celle de Windows" : "active") + ", " + Fmt.Size(boot.Size) + ").");

            var temp = '\0';
            try
            {
                if (boot.Letter == '\0')
                {
                    temp = FreeLetter();
                    if (temp == '\0') return (false, "Plus aucune lettre de lecteur libre");
                    var (code, output) = await PartitionService.Diskpart("select disk " + boot.Disk, "select partition " + boot.Number, "assign letter=" + temp);
                    if (code != 0) { log(output.Trim()); return (false, "Impossible d'ouvrir la partition de démarrage"); }
                }
                var target = (temp != '\0' ? temp : boot.Letter) + ":";
                if (!gpt && !boot.IsActive)
                {
                    log("Cette partition n'était pas marquée active : corrigé.");
                    await PartitionService.Diskpart("select disk " + boot.Disk, "select partition " + boot.Number, "active");
                }
                var lang = Directory.Exists(Path.Combine(windows, "Boot", "EFI", "fr-FR")) ? " /l fr-FR" : "";
                var args = "\"" + windows + "\" /s " + target + " /f " + (gpt ? "UEFI" : "BIOS") + lang;
                log("> bcdboot " + args);
                var exit = await Runner.RunAsync(Runner.Sys("bcdboot.exe"), args, log);
                if (!gpt)
                {
                    var bootsect = Runner.Sys("bootsect.exe");
                    if (File.Exists(bootsect)) await Runner.RunAsync(bootsect, "/nt60 " + target + " /mbr", log);
                }
                var bcd = Path.Combine(target + "\\", gpt ? @"EFI\Microsoft\Boot\BCD" : @"Boot\BCD");
                if (exit != 0) return (false, "bcdboot a échoué (code " + exit + ")");
                if (!File.Exists(bcd)) return (false, "bcdboot n'a rien écrit sur la partition de démarrage");
                return (true, "Démarrage réparé");
            }
            finally
            {
                if (temp != '\0')
                    try { await PartitionService.Diskpart("select volume " + temp, "remove letter=" + temp); } catch { }
            }
        }

        /// <summary>Partition EFI du même disque ; à défaut, celle d'un autre disque interne qui contient déjà le démarrage de Windows.</summary>
        static PartInfo FindEfi(List<DiskLayout> all, DiskLayout disk)
            => disk.Parts.FirstOrDefault(p => p.Kind == "EFI")
               ?? all.Where(d => d.Number != disk.Number && d.Bus != "USB" && !d.IsOffline).SelectMany(d => d.Parts).FirstOrDefault(p => p.Kind == "EFI");

        /// <summary>Disque MBR : la partition active, sinon la petite partition « Réservé au système », sinon celle de Windows.</summary>
        static PartInfo FindActive(DiskLayout disk, char windowsLetter)
            => disk.Parts.FirstOrDefault(p => p.IsActive && !p.IsUnallocated)
               ?? disk.Parts.FirstOrDefault(p => !p.IsUnallocated && p.FileSystem == "NTFS" && p.Size < 1024L * 1024 * 1024 && p.Kind != "Récupération")
               ?? disk.Parts.FirstOrDefault(p => char.ToUpperInvariant(p.Letter) == windowsLetter);

        /// <summary>Lettre libre pour un montage temporaire (« \0 » s'il n'y en a plus).</summary>
        public static char FreeLetter()
        {
            var used = new HashSet<char>(DriveInfo.GetDrives().Select(d => char.ToUpperInvariant(d.Name[0])));
            foreach (var c in "SRTUVWYZQPONMLKJIHGFED") if (!used.Contains(c)) return c;
            return '\0';
        }
    }
}
