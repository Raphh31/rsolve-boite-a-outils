using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Management;
using System.Text;
using System.Threading.Tasks;
using Rsolve.Core;

namespace Rsolve.Disks
{
    public class PartInfo
    {
        public int Disk;
        public int Number;
        public long Offset;
        public long Size;
        public char Letter;
        public string Label = "";
        public string FileSystem = "";
        public long Free = -1;
        public string Kind = "";        // EFI, MSR, Récupération, Données…
        public bool IsBoot;              // contient le Windows en cours
        public bool IsSystem;            // partition de démarrage (EFI / active)
        public bool IsHidden;
        public bool IsActive;            // MBR : partition sur laquelle le BIOS démarre
        public bool IsUnallocated;       // zone libre (pas une vraie partition)
        public ManagementObject Wmi;

        public bool IsProtected => IsBoot || IsSystem || Kind == "EFI" || Kind == "Réservée Microsoft" || Kind == "Récupération";
        public string Title => IsUnallocated ? "Espace non alloué"
            : (Letter != '\0' ? Letter + ":  " : "") + (string.IsNullOrEmpty(Label) ? Kind : Label);
    }

    public class DiskLayout
    {
        public int Number;
        public string Name = "";
        public long Size;
        public string Style = "";        // GPT, MBR, Non initialisé
        public bool IsBoot;
        public bool IsSystem;
        public bool IsOffline;
        public bool IsReadOnly;
        public string Bus = "";
        public string Identity = "";     // identifiant GPT ou signature MBR (le même sur un disque et son clone)
        public List<PartInfo> Parts = new List<PartInfo>();
        public bool HoldsWindows => IsBoot || IsSystem;
    }

    /// <summary>Lecture de l'organisation des disques et actions via diskpart (présent aussi dans WinPE).</summary>
    public static class PartitionService
    {
        const string Ns = @"root\Microsoft\Windows\Storage";

        public static List<DiskLayout> Read()
        {
            var vols = new Dictionary<string, ManagementBaseObject>(StringComparer.OrdinalIgnoreCase);
            try { foreach (var v in Wmi.Query("SELECT * FROM MSFT_Volume", Ns)) vols[Wmi.Str(v, "Path")] = v; } catch { }

            var disks = new List<DiskLayout>();
            foreach (var d in Wmi.Query("SELECT * FROM MSFT_Disk", Ns))
            {
                var style = Wmi.Long(d, "PartitionStyle") ?? 0;
                var bus = Wmi.Long(d, "BusType") ?? 0;
                disks.Add(new DiskLayout
                {
                    Number = (int)(Wmi.Long(d, "Number") ?? -1),
                    Name = Wmi.Str(d, "FriendlyName"),
                    Size = Wmi.Long(d, "Size") ?? 0,
                    Style = style == 1 ? "MBR" : style == 2 ? "GPT" : "Non initialisé",
                    IsBoot = Wmi.Str(d, "IsBoot") == "True",
                    IsSystem = Wmi.Str(d, "IsSystem") == "True",
                    IsOffline = Wmi.Str(d, "IsOffline") == "True",
                    IsReadOnly = Wmi.Str(d, "IsReadOnly") == "True",
                    Identity = style == 2 ? Wmi.Str(d, "Guid") : style == 1 ? Wmi.Str(d, "Signature") : "",
                    Bus = bus == 17 ? "NVMe" : bus == 11 ? "SATA" : bus == 7 ? "USB" : bus == 8 ? "RAID" : "",
                });
            }

            foreach (ManagementObject p in Wmi.Query("SELECT * FROM MSFT_Partition", Ns))
            {
                var dn = (int)(Wmi.Long(p, "DiskNumber") ?? -1);
                var disk = disks.FirstOrDefault(x => x.Number == dn);
                if (disk == null) continue;
                var letterCode = Wmi.Long(p, "DriveLetter") ?? 0;
                var part = new PartInfo
                {
                    Disk = dn,
                    Number = (int)(Wmi.Long(p, "PartitionNumber") ?? 0),
                    Offset = Wmi.Long(p, "Offset") ?? 0,
                    Size = Wmi.Long(p, "Size") ?? 0,
                    Letter = letterCode > 0 ? (char)letterCode : '\0',
                    IsBoot = Wmi.Str(p, "IsBoot") == "True",
                    IsSystem = Wmi.Str(p, "IsSystem") == "True",
                    IsHidden = Wmi.Str(p, "IsHidden") == "True",
                    IsActive = Wmi.Str(p, "IsActive") == "True",
                    Kind = KindOf(Wmi.Str(p, "GptType"), (int)(Wmi.Long(p, "MbrType") ?? 0)),
                    Wmi = p,
                };
                if (Wmi.Raw(p, "AccessPaths") is string[] paths)
                {
                    foreach (var path in paths)
                    {
                        if (!vols.TryGetValue(path, out var v)) continue;
                        part.Label = Wmi.Str(v, "FileSystemLabel");
                        part.FileSystem = Wmi.Str(v, "FileSystem");
                        part.Free = Wmi.Long(v, "SizeRemaining") ?? -1;
                    }
                }
                disk.Parts.Add(part);
            }

            // Zones non allouées entre les partitions (et à la fin du disque)
            foreach (var d in disks)
            {
                var ordered = d.Parts.OrderBy(x => x.Offset).ToList();
                var withFree = new List<PartInfo>();
                long cursor = d.Style == "Non initialisé" ? 0 : 1024 * 1024;
                foreach (var p in ordered)
                {
                    if (p.Offset - cursor > 16L * 1024 * 1024)
                        withFree.Add(new PartInfo { Disk = d.Number, Offset = cursor, Size = p.Offset - cursor, IsUnallocated = true, Kind = "Non alloué" });
                    withFree.Add(p);
                    cursor = Math.Max(cursor, p.Offset + p.Size);
                }
                if (d.Size - cursor > 16L * 1024 * 1024)
                    withFree.Add(new PartInfo { Disk = d.Number, Offset = cursor, Size = d.Size - cursor, IsUnallocated = true, Kind = "Non alloué" });
                d.Parts = withFree;
            }
            return disks.OrderBy(d => d.Number).ToList();
        }

        static string KindOf(string gpt, int mbr)
        {
            switch ((gpt ?? "").Trim('{', '}').ToLowerInvariant())
            {
                case "c12a7328-f81f-11d2-ba4b-00a0c93ec93b": return "EFI";
                case "e3c9e316-0b5c-4db8-817d-f92df00215ae": return "Réservée Microsoft";
                case "de94bba4-06d1-4d40-a16a-bfd50179d6ac": return "Récupération";
                case "ebd0a0a2-b9e5-4433-87c0-68b6b72699c7": return "Données";
            }
            switch (mbr)
            {
                case 0x07: return "Données";
                case 0x0B:
                case 0x0C: return "Données (FAT32)";
                case 0x27: return "Récupération";
                case 0x05:
                case 0x0F: return "Étendue";
                case 0x83: return "Linux";
                case 0: return "Données";
                default: return "Type 0x" + mbr.ToString("X2");
            }
        }

        /// <summary>Taille minimale et maximale possibles pour réduire / agrandir une partition.</summary>
        public static (long min, long max)? SupportedSize(PartInfo p)
        {
            try
            {
                var o = p.Wmi.InvokeMethod("GetSupportedSize", null, null);
                if (o == null) return null;
                return (Convert.ToInt64(o["SizeMin"]), Convert.ToInt64(o["SizeMax"]));
            }
            catch { return null; }
        }

        /// <summary>Exécute un script diskpart et renvoie sa sortie.</summary>
        public static async Task<(int code, string output)> Diskpart(params string[] lines)
        {
            // Une ligne de script ne doit jamais en contenir deux (un nom de volume avec un retour à la ligne
            // pourrait sinon glisser une commande en plus)
            foreach (var l in lines)
                if (l == null || l.IndexOfAny(new[] { '\r', '\n' }) >= 0) throw new ArgumentException("ligne de script diskpart invalide");

            // Script dans un dossier protégé : il ne peut pas être modifié avant que diskpart le lise
            var dir = RsolvePilotes.Infra.SecureTemp.NewDirectory("rsolve-diskpart");
            var script = Path.Combine(dir, "script.txt");
            File.WriteAllLines(script, lines, Encoding.Default);
            var sb = new StringBuilder();
            try
            {
                var code = await Runner.RunAsync(Runner.Sys("diskpart.exe"), "/s \"" + script + "\"", l => sb.AppendLine(l));
                return (code, sb.ToString());
            }
            finally
            {
                RsolvePilotes.Infra.SecureTemp.Delete(dir);
            }
        }

        /// <summary>Vrai si une partition du disque contient un Windows (dans WinPE, il n'est ni « boot » ni « system »).</summary>
        public static bool HasWindows(DiskLayout d)
            => d.HoldsWindows || d.Parts.Any(p => p.Letter != '\0' && File.Exists(p.Letter + @":\Windows\System32\config\SYSTEM"));

        /// <summary>
        /// Windows éteint avec le « démarrage rapide » ou en veille prolongée : hiberfil.sys commence par « HIBR ». Son système
        /// de fichiers est figé, le modifier (réduire, agrandir, réparer) peut l'abîmer.
        /// </summary>
        public static bool IsHibernated(string root)
        {
            try
            {
                using (var f = new FileStream(root.TrimEnd('\\') + @"\hiberfil.sys", FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                {
                    var b = new byte[4];
                    return f.Read(b, 0, 4) == 4 && Encoding.ASCII.GetString(b).ToUpperInvariant() == "HIBR";
                }
            }
            catch { return false; }
        }

        /// <summary>
        /// Avertissement à ajouter avant d'effacer un lecteur qui contient un Windows ou des profils d'utilisateurs.
        /// Depuis WinPE, le Windows du client n'est ni « boot » ni « system » : rien d'autre ne le signale.
        /// </summary>
        public static string ContentWarning(char letter)
        {
            if (letter == '\0') return "";
            try
            {
                if (File.Exists(letter + @":\Windows\System32\config\SYSTEM"))
                    return "\n\nATTENTION : ce lecteur contient une installation de Windows (et sans doute les fichiers du client dans Users).";
                if (Directory.Exists(letter + @":\Users"))
                    return "\n\nATTENTION : ce lecteur contient un dossier Users (données d'utilisateurs).";
            }
            catch { }
            return "";
        }

        /// <summary>Nom de volume sûr pour diskpart et format : lettres, chiffres, espace, tiret, souligné, 32 caractères max.</summary>
        public static string SafeLabel(string label, int max = 32)
        {
            var sb = new StringBuilder();
            foreach (var c in label ?? "")
                if (char.IsLetterOrDigit(c) || c == ' ' || c == '-' || c == '_') sb.Append(c);
            var s = sb.ToString().Trim();
            return s.Length > max ? s.Substring(0, max).Trim() : s;
        }
    }
}
