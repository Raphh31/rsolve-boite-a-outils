using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Microsoft.Win32;

namespace Rsolve.Core
{
    /// <summary>Identité matérielle du PC en cours de dépannage (lue une fois par séance).</summary>
    public class PcIdentity
    {
        public string Id = "PC_inconnu";      // nom du dossier de la fiche
        public string Serial = "";            // numéro de série lisible (vide si le fabricant n'en a pas mis)
        public string Manufacturer = "";
        public string Model = "";
        public string MachineName = "";       // vide dans WinPE (le nom n'y a pas de sens)

        /// <summary>« Dell Latitude 5490 · n° 8XK2JQ2 »</summary>
        public string Label
        {
            get
            {
                var m = (Manufacturer + " " + Model).Trim();
                var parts = new List<string>();
                if (m.Length > 0) parts.Add(m);
                if (Serial.Length > 0) parts.Add("n° " + Serial);
                if (MachineName.Length > 0) parts.Add(MachineName);
                return parts.Count > 0 ? string.Join(" · ", parts) : "PC sans numéro de série";
            }
        }
    }

    /// <summary>
    /// Fiches clients rangées sur la clé : un dossier par PC (numéro de série du BIOS), avec la fiche,
    /// l'historique des passages et les rapports d'intervention. On retrouve tout au passage suivant,
    /// même si le client a renommé son PC ou réinstallé Windows.
    /// </summary>
    public static class ClientFiles
    {
        static PcIdentity _current;
        static readonly object Lock = new object();

        public static PcIdentity Current
        {
            get { lock (Lock) return _current ?? (_current = Detect()); }
        }

        static PcIdentity Detect()
        {
            var id = new PcIdentity { MachineName = Env.IsWinPE ? "" : Environment.MachineName };
            string bios = "", board = "", uuid = "";
            try { bios = Wmi.Str(Wmi.Query("SELECT SerialNumber FROM Win32_BIOS").FirstOrDefault(), "SerialNumber").Trim(); } catch { }
            try { board = Wmi.Str(Wmi.Query("SELECT SerialNumber FROM Win32_BaseBoard").FirstOrDefault(), "SerialNumber").Trim(); } catch { }
            try { uuid = Wmi.Str(Wmi.Query("SELECT UUID FROM Win32_ComputerSystemProduct").FirstOrDefault(), "UUID").Trim(); } catch { }
            try
            {
                var cs = Wmi.Query("SELECT Manufacturer, Model FROM Win32_ComputerSystem").FirstOrDefault();
                id.Manufacturer = Wmi.Str(cs, "Manufacturer").Trim();
                id.Model = Wmi.Str(cs, "Model").Trim();
                // Valeurs de remplissage des PC montés : on ne les affiche pas
                if (!ClientRules.IsUsableSerial(id.Manufacturer)) id.Manufacturer = "";
                if (!ClientRules.IsUsableSerial(id.Model)) id.Model = "";
            }
            catch { }
            id.Serial = ClientRules.IsUsableSerial(bios) ? bios : ClientRules.IsUsableSerial(board) ? board : "";
            id.Id = ClientRules.PcId(bios, board, uuid, Environment.MachineName);
            return id;
        }

        // ---------- Dossier des fiches ----------

        static string SettingFile => Path.Combine(Env.DataDir("Config"), "dossier-clients.txt");

        /// <summary>Dossier des fiches choisi par l'utilisateur mais introuvable en ce moment (deuxième clé pas branchée). Null si tout va bien.</summary>
        public static string MissingBaseDir
        {
            get { ReadSetting(out var wanted, out var found); return wanted != null && found == null ? wanted : null; }
        }

        /// <summary>Dossier qui contient les fiches : choisi par l'utilisateur, sinon « Clients » à côté de l'exe.</summary>
        public static string BaseDir
        {
            get { ReadSetting(out _, out var found); return found ?? Env.DataDir("Clients"); }
        }

        /// <summary>
        /// Le réglage garde le chemin et le numéro du volume : la clé des fiches est F: sur un PC et G: sur un autre.
        /// </summary>
        static void ReadSetting(out string wanted, out string found)
        {
            wanted = found = null;
            try
            {
                if (!File.Exists(SettingFile)) return;
                var lines = File.ReadAllLines(SettingFile);
                var dir = lines.Length > 0 ? lines[0].Trim() : "";
                if (dir.Length < 3) return;
                wanted = dir;
                var serial = lines.Length > 1 ? lines[1].Trim() : "";
                if (serial.Length == 0) { if (Directory.Exists(dir)) found = dir; return; }
                if (Directory.Exists(dir) && Env.VolumeSerial(dir) == serial) { found = dir; return; }
                var root = Env.FindVolume(serial);
                if (root == null) return;
                var moved = Path.Combine(root, dir.Substring(Math.Min(3, dir.Length)));
                if (Directory.Exists(moved)) found = moved;
            }
            catch { }
        }

        /// <summary>Change le dossier des fiches (null : revenir au dossier « Clients » à côté de l'exe).</summary>
        public static void SetBaseDir(string dir)
        {
            if (string.IsNullOrWhiteSpace(dir)) { try { File.Delete(SettingFile); } catch { } return; }
            dir = dir.Trim();
            Directory.CreateDirectory(dir);
            File.WriteAllLines(SettingFile, new[] { dir, Env.VolumeSerial(dir) }, new UTF8Encoding(false));
        }

        public static string FolderOf(PcIdentity pc)
        {
            var dir = Path.Combine(BaseDir, pc.Id);
            Directory.CreateDirectory(dir);
            return dir;
        }

        // ---------- Fiche ----------

        /// <summary>Nom du client noté au passage précédent (vide si c'est la première fois).</summary>
        public static string ClientName(PcIdentity pc)
        {
            try
            {
                var file = Path.Combine(BaseDir, pc.Id, "fiche.txt");
                if (!File.Exists(file)) return "";
                return ClientRules.ParseKeyValues(File.ReadAllLines(file, Encoding.UTF8)).TryGetValue("Client", out var c) ? c : "";
            }
            catch { return ""; }
        }

        static void SaveFiche(PcIdentity pc, string client)
        {
            var file = Path.Combine(FolderOf(pc), "fiche.txt");
            var lines = new List<string>
            {
                ClientRules.KeyValue("Client", client),
                ClientRules.KeyValue("Fabricant", pc.Manufacturer),
                ClientRules.KeyValue("Modele", pc.Model),
                ClientRules.KeyValue("NumeroDeSerie", pc.Serial),
            };
            if (pc.MachineName.Length > 0) lines.Add(ClientRules.KeyValue("NomDuPC", pc.MachineName));
            File.WriteAllLines(file, lines, new UTF8Encoding(true));
        }

        // ---------- Historique ----------

        public static List<ClientRules.Visit> History(PcIdentity pc)
        {
            try
            {
                var file = Path.Combine(BaseDir, pc.Id, "historique.txt");
                return File.Exists(file) ? ClientRules.ParseHistory(File.ReadAllLines(file, Encoding.UTF8)) : new List<ClientRules.Visit>();
            }
            catch { return new List<ClientRules.Visit>(); }
        }

        /// <summary>Ligne d'historique et rapport déjà écrits pendant cette séance (un nouveau rapport les remplace).</summary>
        static string _sessionLine, _sessionReport;

        /// <summary>Nom du rapport déjà créé pendant cette séance (null s'il n'y en a pas).</summary>
        public static string SessionReport => _sessionReport;
        public static string SessionReportLine => _sessionLine;

        /// <summary>Séance reprise après un redémarrage : le prochain rapport remplace celui d'avant.</summary>
        public static void ResumeReport(string report, string line)
        {
            _sessionReport = string.IsNullOrEmpty(report) ? null : Path.GetFileName(report);
            _sessionLine = string.IsNullOrEmpty(line) ? null : line;
        }

        /// <summary>
        /// Range le rapport dans la fiche du PC, met à jour la fiche et ajoute le passage à l'historique.
        /// Si un rapport a déjà été créé pendant la séance, il est remplacé (un seul passage par séance).
        /// Retourne le chemin du rapport.
        /// </summary>
        public static string SaveReport(PcIdentity pc, string client, string html, string summary)
        {
            var dir = FolderOf(pc);
            var when = DateTime.Now;
            var name = "Rapport_" + when.ToString("yyyy-MM-dd_HH-mm-ss") + ".html";
            var path = Path.Combine(dir, name);
            File.WriteAllText(path, html, new UTF8Encoding(true));
            if (!string.IsNullOrWhiteSpace(client) || !File.Exists(Path.Combine(dir, "fiche.txt"))) SaveFiche(pc, client ?? "");

            var history = Path.Combine(dir, "historique.txt");
            var line = ClientRules.HistoryLine(new ClientRules.Visit { When = when, Client = client ?? "", Summary = summary, Report = name });
            var lines = File.Exists(history) ? File.ReadAllLines(history, Encoding.UTF8).ToList() : new List<string>();
            if (_sessionLine != null)
            {
                var i = lines.LastIndexOf(_sessionLine);
                if (i >= 0) lines.RemoveAt(i);
                if (_sessionReport != null && _sessionReport != name) { try { File.Delete(Path.Combine(dir, _sessionReport)); } catch { } }
            }
            lines.Add(line);
            File.WriteAllLines(history, lines, new UTF8Encoding(false));
            _sessionLine = line;
            _sessionReport = name;
            return path;
        }

        // ---------- Santé des disques au fil des passages ----------

        public static List<Disks.DiskRecord> DiskRecords(PcIdentity pc)
        {
            try
            {
                var file = Path.Combine(BaseDir, pc.Id, "disques.txt");
                return File.Exists(file) ? File.ReadAllLines(file, Encoding.UTF8).Select(Disks.DiskRecord.Parse).Where(r => r != null).ToList() : new List<Disks.DiskRecord>();
            }
            catch { return new List<Disks.DiskRecord>(); }
        }

        /// <summary>Ajoute le relevé du jour (un seul par disque et par jour).</summary>
        public static void SaveDisks(PcIdentity pc, IEnumerable<Disks.DiskInfo> disks)
        {
            try
            {
                var add = disks.Where(d => (d.HasSmart || d.LifeLeft.HasValue) && !d.IsRemovable && (d.Serial ?? "").Trim().Length >= 4).Select(Disks.DiskRecord.Of).ToList();
                if (add.Count == 0) return;
                var all = DiskRecords(pc).Where(r => !(r.When.Date == DateTime.Today && add.Any(a => a.Serial.Equals(r.Serial, StringComparison.OrdinalIgnoreCase)))).Concat(add);
                File.WriteAllLines(Path.Combine(FolderOf(pc), "disques.txt"), all.Select(r => r.Line()), new UTF8Encoding(false));
            }
            catch { }
        }

        public static string ReportPath(PcIdentity pc, ClientRules.Visit v)
            => string.IsNullOrEmpty(v.Report) ? null : Path.Combine(BaseDir, pc.Id, Path.GetFileName(v.Report));

        // ---------- Protection de la clé ----------

        public class Protection
        {
            public string Drive = "";          // « E: »
            public bool Removable;
            public bool? Encrypted;            // null : impossible à savoir
            public bool BootKey;               // clé WinPE : la chiffrer l'empêcherait de démarrer
            public bool CanEncryptHere;        // Windows Pro / Entreprise / Éducation (Famille ne chiffre pas les clés)
        }

        /// <summary>État du lecteur qui contient les fiches clients (chiffré avec BitLocker ou non).</summary>
        public static Protection CheckProtection()
        {
            var p = new Protection();
            try
            {
                var root = Path.GetPathRoot(Path.GetFullPath(BaseDir)) ?? "";
                if (root.Length < 2 || root[1] != ':') return p;
                p.Drive = root.Substring(0, 2).ToUpperInvariant();
                try { p.Removable = new DriveInfo(root).DriveType == DriveType.Removable || IsUsb(p.Drive[0]); } catch { }
                p.BootKey = File.Exists(Path.Combine(root, "sources", "boot.wim")) || File.Exists(Path.Combine(root, "rsolve-winpe.txt"));
                try
                {
                    var v = Wmi.Query("SELECT ProtectionStatus, ConversionStatus FROM Win32_EncryptableVolume WHERE DriveLetter='" + p.Drive + "'",
                        @"root\CIMV2\Security\MicrosoftVolumeEncryption").FirstOrDefault();
                    if (v != null)
                    {
                        var conversion = Wmi.Long(v, "ConversionStatus") ?? 0;
                        var protection = Wmi.Long(v, "ProtectionStatus") ?? 0;
                        p.Encrypted = conversion != 0 || protection != 0;
                    }
                    else p.Encrypted = false;
                }
                catch { p.Encrypted = null; }
                if (!Env.IsWinPE)
                {
                    using (var k = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion"))
                    {
                        var edition = k?.GetValue("EditionID") as string ?? "";
                        p.CanEncryptHere = edition.Length > 0 && !edition.StartsWith("Core", StringComparison.OrdinalIgnoreCase);
                    }
                }
            }
            catch { }
            return p;
        }

        /// <summary>Vrai si le lecteur est sur un disque USB (les boîtiers SSD USB se présentent comme des disques fixes).</summary>
        static bool IsUsb(char letter)
        {
            try
            {
                const string Storage = @"root\Microsoft\Windows\Storage";
                foreach (var part in Wmi.Query("SELECT DriveLetter, DiskNumber FROM MSFT_Partition", Storage))
                {
                    var l = Wmi.Raw(part, "DriveLetter");
                    if (l == null || char.ToUpperInvariant(Convert.ToChar(l)) != char.ToUpperInvariant(letter)) continue;
                    var disk = Wmi.Query("SELECT BusType FROM MSFT_Disk WHERE Number=" + (Wmi.Long(part, "DiskNumber") ?? -1), Storage).FirstOrDefault();
                    return disk != null && (Wmi.Long(disk, "BusType") ?? 0) == 7;   // 7 = USB
                }
            }
            catch { }
            return false;
        }

        /// <summary>Conseil en une phrase selon l'état du lecteur des fiches.</summary>
        public static string Advice(Protection p)
        {
            var missing = MissingBaseDir;
            if (missing != null)
                return "La clé des fiches clients (" + missing + ") n'est pas branchée : en attendant, tout est rangé sur " + p.Drive + ". Branche-la avant de créer le rapport.";
            if (Env.DataIsVolatile) return "Aucune clé reconnue : ce qui est enregistré maintenant sera perdu au redémarrage. Choisis un lecteur dans « Outils WinPE ».";
            if (p.Drive.Length == 0) return "";
            if (p.Encrypted == true) return "Les fiches clients sont sur " + p.Drive + ", chiffré avec BitLocker : en cas de perte de la clé, personne ne peut les lire.";
            if (!p.Removable) return "Les fiches clients sont sur " + p.Drive + " (disque interne de ce PC) : pense à les copier sur ta clé.";
            if (p.BootKey)
                return "Les fiches clients sont sur ta clé WinPE (" + p.Drive + "), non chiffrée. Ne chiffre pas cette clé : elle ne démarrerait plus. "
                       + "Range plutôt les fiches sur une deuxième clé chiffrée avec BitLocker (bouton « Changer de dossier »).";
            return "Les fiches clients sont sur " + p.Drive + ", non chiffré : si tu perds la clé, n'importe qui peut lire les rapports (noms, PC, numéros de série). "
                   + (p.CanEncryptHere ? "Chiffre-la avec BitLocker To Go (bouton « Chiffrer »)." : "Le chiffrement d'une clé demande Windows Pro : fais-le depuis ton PC.");
        }
    }
}
