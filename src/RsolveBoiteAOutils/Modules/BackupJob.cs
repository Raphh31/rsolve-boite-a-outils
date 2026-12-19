using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Microsoft.Win32;
using Rsolve.Core;
using Rsolve.Disks;

namespace Rsolve.Modules
{
    /// <summary>
    /// Le moteur de la sauvegarde des données (sans interface) : utilisé par le module Sauvegarde et par
    /// le scénario « Avant réinstallation ». Copie avec robocopy, sans suivre les liens, sans télécharger
    /// les fichiers OneDrive « en ligne uniquement », sans jamais recopier la sauvegarde dans elle-même.
    /// </summary>
    public class BackupJob
    {
        /// <summary>Dossiers personnels : nom affiché (et nom dans la sauvegarde), chemin dans le profil, coché par défaut.</summary>
        public static readonly (string Name, string RelPath, bool On)[] StandardFolders =
        {
            ("Bureau", "Desktop", true),
            ("Documents", "Documents", true),
            ("Images", "Pictures", true),
            ("Musique", "Music", true),
            ("Vidéos", "Videos", true),
            ("Téléchargements", "Downloads", true),
            ("OneDrive (fichiers présents sur le PC)", "OneDrive", false),
        };

        public const string OneDriveRel = "OneDrive";

        static readonly string[] SkipProfiles = { "Public", "Default", "Default User", "All Users", "defaultuser0", "WDAGUtilityAccount" };

        /// <summary>Messagerie et notes : (dossier source relatif au profil, fichiers à prendre, dossier dans la sauvegarde).</summary>
        static readonly (string rel, string files, string dest)[] MailSources =
        {
            (@"AppData\Local\Microsoft\Outlook", "*.pst", @"Messagerie\Outlook"),
            (@"AppData\Roaming\Microsoft\Outlook", "*.pst", @"Messagerie\Outlook"),
            (@"AppData\Roaming\Microsoft\Signatures", null, @"Messagerie\Signatures Outlook"),
            (@"AppData\Roaming\Thunderbird", null, @"Messagerie\Thunderbird"),
            (@"AppData\Local\Packages\Microsoft.MicrosoftStickyNotes_8wekyb3d8bbwe\LocalState", null, "Pense-bêtes"),
        };

        // ---------- Réglages de la sauvegarde ----------

        public string Root;                                   // lecteur du Windows à sauvegarder (« C:\ »)
        public List<string> Profiles = new List<string>();    // comptes (noms de dossiers dans Users)
        public List<string> RelPaths = new List<string>();    // dossiers à copier (RelPath de StandardFolders)
        public bool Browsers = true, Mail = true, Others, Wifi, Apps = true;
        public string Dest;                                   // dossier choisi : la sauvegarde est créée dedans

        // ---------- Résultat ----------

        public string Target { get; private set; }
        public int Errors { get; private set; }
        public List<string> NotCopied { get; } = new List<string>();

        /// <summary>Lance la sauvegarde. Retourne vrai si elle a pu se faire (avec ou sans avertissements).</summary>
        public async Task<bool> RunAsync(Action<string> log)
        {
            Target = Path.Combine(Dest, "Sauvegarde_" + Env.SafeFileName(Env.IsWinPE || Environment.MachineName == "MINWINPC" ? "PC" : Environment.MachineName) + "_" + DateTime.Now.ToString("yyyy-MM-dd_HH-mm"));
            Errors = 0;
            try
            {
                Directory.CreateDirectory(Target);
                foreach (var p in Profiles)
                {
                    var profile = Path.Combine(Root, "Users", p);
                    var outDir = Path.Combine(Target, p);
                    foreach (var f in StandardFolders.Where(x => RelPaths.Contains(x.RelPath)))
                    {
                        foreach (var (src, name) in SourcesOf(f.Name, f.RelPath, profile))
                        {
                            if (!Directory.Exists(src)) continue;
                            log("— " + p + " : " + name);
                            var code = await Robocopy(src, Path.Combine(outDir, name), log, NotInto(Target));
                            if (code >= 8) { Errors++; log("  Certains fichiers n'ont pas pu être copiés (code " + code + ")."); }
                        }
                    }
                    if (Browsers) Errors += await BrowsersAsync(profile, Path.Combine(outDir, "Navigateurs"), log);
                    if (Mail)
                    {
                        foreach (var (rel, files, into) in MailSources)
                        {
                            var src = Path.Combine(profile, rel);
                            if (!Directory.Exists(src)) continue;
                            log("— " + p + " : " + into.Replace("\\", " / "));
                            var code = await RobocopyFiles(src, Path.Combine(outDir, into), files, log);
                            if (code >= 8) { Errors++; log("  Copie incomplète (code " + code + ") : Outlook ou Thunderbird est peut-être ouvert."); }
                        }
                    }
                }

                // Données rangées ailleurs que dans les dossiers habituels
                // (jamais le dossier de destination lui-même ni une ancienne sauvegarde : la copie tournerait en rond)
                var unusual = UnusualFolders(Root, Profiles)
                    .Where(u => !IsInside(Target, u.path) && !Path.GetFileName(u.path).StartsWith("Sauvegarde_", StringComparison.OrdinalIgnoreCase)).ToList();
                if (unusual.Count > 0 && Others)
                {
                    foreach (var (path, label) in unusual)
                    {
                        log("— Autre dossier : " + label);
                        var code = await Robocopy(path, Path.Combine(Target, "Autres dossiers", Env.SafeFileName(label)), log, NotInto(Target));
                        if (code >= 8) { Errors++; log("  Certains fichiers n'ont pas pu être copiés (code " + code + ")."); }
                    }
                }
                else if (unusual.Count > 0)
                {
                    NotCopied.AddRange(unusual.Select(u => u.label));
                    log("À vérifier avec le client, NON copiés (hors des dossiers habituels) : " + string.Join(", ", NotCopied) + ".");
                }
                if (Wifi && !Env.IsWinPE)
                {
                    var wifiDir = Path.Combine(Target, "Wi-Fi");
                    Directory.CreateDirectory(wifiDir);
                    log("— Réseaux Wi-Fi");
                    await Runner.RunAsync(Runner.Sys("netsh.exe"), "wlan export profile key=clear folder=\"" + wifiDir + "\"", log);
                }
                if (Apps && !Env.IsWinPE)
                {
                    File.WriteAllText(Path.Combine(Target, "Logiciels installés.txt"), InstalledAppsText(), new UTF8Encoding(true));
                    log("— Liste des logiciels enregistrée");
                }
                File.WriteAllText(Path.Combine(Target, "LISEZMOI.txt"),
                    "Sauvegarde Rsolve du " + DateTime.Now.ToString("dd/MM/yyyy HH:mm") + "\r\n" +
                    "Utilisateurs : " + string.Join(", ", Profiles) + "\r\n\r\n" +
                    "Pour remettre les fichiers : Rsolve Boîte à outils > Sauvegarde des données > Restaurer,\r\n" +
                    "en choisissant le dossier d'un utilisateur. Les réseaux Wi-Fi se réimportent avec :\r\n" +
                    "netsh wlan add profile filename=\"fichier.xml\"\r\n", new UTF8Encoding(true));
                log(Errors == 0 ? "Sauvegarde terminée sans erreur : " + Target : "Sauvegarde terminée avec " + Errors + " avertissement(s) : " + Target);
                InterventionLog.Add("Sauvegarde des données", Errors == 0 ? HealthLevel.Good : HealthLevel.Caution,
                    "Données de " + string.Join(", ", Profiles) + " sauvegardées dans " + Target + (Errors == 0 ? "." : " (" + Errors + " avertissement(s), quelques fichiers en cours d'utilisation non copiés)."));
                return true;
            }
            catch (Exception ex)
            {
                log("Erreur : " + ex.Message);
                return false;
            }
        }

        // ---------- Windows, profils, OneDrive ----------

        /// <summary>Lecteurs contenant un Windows (le Windows en cours d'abord, ou ceux trouvés depuis WinPE).</summary>
        public static List<string> FindWindows()
        {
            var list = new List<string>();
            foreach (var d in DriveInfo.GetDrives().Where(x => x.IsReady && x.DriveType == DriveType.Fixed))
            {
                var root = d.RootDirectory.FullName;
                if (Env.IsWinPE && root.StartsWith("X", StringComparison.OrdinalIgnoreCase)) continue;
                if (Directory.Exists(Path.Combine(root, "Users")) && Directory.Exists(Path.Combine(root, "Windows", "System32")))
                    list.Add(root);
            }
            var sys = Path.GetPathRoot(Environment.GetFolderPath(Environment.SpecialFolder.Windows));
            if (!Env.IsWinPE && list.Remove(sys)) list.Insert(0, sys);
            return list;
        }

        /// <summary>Comptes utilisateurs d'un Windows (ceux qui ont un profil complet, sans les comptes système).</summary>
        public static List<string> ProfilesOf(string root)
        {
            var list = new List<string>();
            foreach (var dir in Directory.GetDirectories(Path.Combine(root, "Users")))
            {
                var name = Path.GetFileName(dir);
                if (SkipProfiles.Contains(name, StringComparer.OrdinalIgnoreCase)) continue;
                if (!File.Exists(Path.Combine(dir, "NTUSER.DAT"))) continue;
                list.Add(name);
            }
            return list;
        }

        /// <summary>Dossiers OneDrive d'un profil : « OneDrive », « OneDrive - Personal », « OneDrive - Entreprise »…</summary>
        public static List<string> OneDriveDirs(string profile)
        {
            try
            {
                return Directory.GetDirectories(profile, "OneDrive*")
                    .Where(d => (new DirectoryInfo(d).Attributes & FileAttributes.ReparsePoint) == 0)
                    .OrderBy(d => d.Length).ToList();
            }
            catch { return new List<string>(); }
        }

        /// <summary>
        /// Windows 10/11 déplace souvent Bureau, Documents et Images dans OneDrive. Les fichiers du client sont
        /// alors dans Users\nom\OneDrive\Bureau et pas dans Users\nom\Desktop : sans OneDrive, ils seraient oubliés.
        /// Retourne les dossiers OneDrive concernés (« nom\OneDrive »).
        /// </summary>
        public static List<string> RedirectedOneDrives(string root, IEnumerable<string> profiles)
        {
            var found = new List<string>();
            foreach (var p in profiles)
                foreach (var od in OneDriveDirs(Path.Combine(root, "Users", p)))
                {
                    string[] subs;
                    try { subs = Directory.GetDirectories(od); } catch { continue; }
                    if (SafetyRules.HoldsRedirectedFolders(subs)) found.Add(p + @"\" + Path.GetFileName(od));
                }
            return found;
        }

        /// <summary>Sources d'un dossier coché pour un profil : le dossier lui-même, ou tous les dossiers OneDrive.</summary>
        public static List<(string src, string name)> SourcesOf(string name, string relPath, string profile)
        {
            if (relPath != OneDriveRel) return new List<(string, string)> { (Path.Combine(profile, relPath), name) };
            return OneDriveDirs(profile).Select(d =>
            {
                var n = Path.GetFileName(d);
                return (d, n.Equals("OneDrive", StringComparison.OrdinalIgnoreCase) ? name : n);
            }).ToList();
        }

        /// <summary>
        /// Dossiers qui peuvent contenir des données du client mais que la sauvegarde standard ne prend pas :
        /// dossiers perso à la racine du profil (Projets, Saved Games…) et à la racine du disque (C:\Photos…).
        /// </summary>
        public static List<(string path, string label)> UnusualFolders(string root, IEnumerable<string> profiles)
        {
            var list = new List<(string, string)>();
            if (root == null) return list;
            bool Usable(string d)
            {
                try
                {
                    var a = new DirectoryInfo(d).Attributes;
                    if ((a & FileAttributes.ReparsePoint) != 0 || ((a & FileAttributes.System) != 0 && (a & FileAttributes.Hidden) != 0)) return false;
                    return Directory.EnumerateFileSystemEntries(d).Any();
                }
                catch { return false; }
            }
            foreach (var p in profiles)
            {
                try
                {
                    foreach (var d in Directory.GetDirectories(Path.Combine(root, "Users", p)))
                        if (SafetyRules.IsUnusualProfileFolder(Path.GetFileName(d)) && Usable(d)) list.Add((d, p + @"\" + Path.GetFileName(d)));
                }
                catch { }
            }
            try
            {
                foreach (var d in Directory.GetDirectories(root))
                    if (SafetyRules.IsUnusualRootFolder(Path.GetFileName(d)) && Usable(d)) list.Add((d, "Racine " + Path.GetFileName(d)));
            }
            catch { }
            return list;
        }

        // ---------- Copie ----------

        public static long DirSize(string dir)
        {
            if (!Directory.Exists(dir)) return 0;
            long total = 0;
            var stack = new Stack<string>();
            stack.Push(dir);
            while (stack.Count > 0)
            {
                var d = stack.Pop();
                try
                {
                    // On ne suit pas les jonctions (ex. « Mes images » dans Documents)
                    if ((new DirectoryInfo(d).Attributes & FileAttributes.ReparsePoint) != 0 && d != dir) continue;
                    foreach (var f in Directory.GetFiles(d))
                        try
                        {
                            var fi = new FileInfo(f);
                            if ((fi.Attributes & FileAttributes.Offline) == 0) total += fi.Length;   // fichiers « en ligne uniquement » : pas sur le disque
                        }
                        catch { }
                    foreach (var s in Directory.GetDirectories(d)) stack.Push(s);
                }
                catch { }
            }
            return total;
        }

        /// <summary>Exclut le dossier de la sauvegarde : s'il est rangé dans un dossier copié, robocopy le recopierait dans lui-même.</summary>
        static string NotInto(string target) => "/XD " + SafetyRules.QuoteFolder(target);

        /// <summary>Vrai si path est dans folder (ou est folder).</summary>
        public static bool IsInside(string path, string folder)
        {
            var p = Path.GetFullPath(path).TrimEnd('\\') + "\\";
            var f = Path.GetFullPath(folder).TrimEnd('\\') + "\\";
            return p.StartsWith(f, StringComparison.OrdinalIgnoreCase);
        }

        public static Task<int> Robocopy(string from, string to, Action<string> log, params string[] extra)
            => RobocopyFiles(from, to, null, log, extra);

        /// <summary>
        /// Copie avec robocopy. files : filtre de fichiers (ex. « *.pst »), placé juste après les deux dossiers.
        /// /XA:O : les fichiers « en ligne uniquement » (OneDrive) ne sont pas téléchargés, ils sont déjà dans le cloud.
        /// </summary>
        public static Task<int> RobocopyFiles(string from, string to, string files, Action<string> log, params string[] extra)
        {
            var args = SafetyRules.QuoteFolder(from) + " " + SafetyRules.QuoteFolder(to) + (string.IsNullOrEmpty(files) ? "" : " " + files)
                       + " /E /R:1 /W:1 /XJ /XA:O /MT:8 /NP /NFL /NDL /XF desktop.ini thumbs.db ntuser.* " + string.Join(" ", extra);
            return Runner.RunAsync(Runner.Sys("robocopy.exe"), args, log);
        }

        /// <summary>Favoris et données de navigateur (Chrome, Edge, Firefox) : on copie les profils sans les caches.</summary>
        static async Task<int> BrowsersAsync(string profile, string outDir, Action<string> log)
        {
            int errors = 0;
            var sources = new[]
            {
                ("Chrome", Path.Combine(profile, @"AppData\Local\Google\Chrome\User Data")),
                ("Edge", Path.Combine(profile, @"AppData\Local\Microsoft\Edge\User Data")),
                ("Firefox", Path.Combine(profile, @"AppData\Roaming\Mozilla\Firefox")),
            };
            foreach (var (name, path) in sources)
            {
                if (!Directory.Exists(path)) continue;
                log("— Navigateur " + name);
                var code = await Robocopy(path, Path.Combine(outDir, name), log,
                    "/XD Cache \"Code Cache\" GPUCache \"Service Worker\" ShaderCache GrShaderCache cache2 \"Crashpad\" \"Safe Browsing\" \"optimization_guide_model_store\"");
                if (code >= 8) errors++;
            }
            return errors;
        }

        // ---------- Logiciels installés ----------

        /// <summary>Noms (et versions) des logiciels installés, triés, sans les composants système.</summary>
        public static List<string> InstalledApps()
        {
            var names = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var (hive, view) in new[] { (RegistryHive.LocalMachine, RegistryView.Registry64), (RegistryHive.LocalMachine, RegistryView.Registry32), (RegistryHive.CurrentUser, RegistryView.Default) })
            {
                try
                {
                    using (var root = RegistryKey.OpenBaseKey(hive, view))
                    using (var key = root.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Uninstall"))
                    {
                        if (key == null) continue;
                        foreach (var sub in key.GetSubKeyNames())
                            using (var k = key.OpenSubKey(sub))
                            {
                                var n = k?.GetValue("DisplayName") as string;
                                if (string.IsNullOrWhiteSpace(n) || k.GetValue("SystemComponent") is int sc && sc == 1) continue;
                                names.Add(n.Trim() + (k.GetValue("DisplayVersion") is string v ? "  (" + v + ")" : ""));
                            }
                    }
                }
                catch { }
            }
            return names.ToList();
        }

        public static string InstalledAppsText()
            => "Logiciels installés sur " + Environment.MachineName + " le " + DateTime.Now.ToString("dd/MM/yyyy") + "\r\n\r\n" + string.Join("\r\n", InstalledApps());
    }
}
