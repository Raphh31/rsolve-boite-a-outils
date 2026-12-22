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

        /// <summary>Fichiers qui manquent dans la copie après contrôle (chemins d'origine).</summary>
        public List<string> Missing { get; } = new List<string>();
        /// <summary>Taille à copier, calculée par Prepare().</summary>
        public long Bytes { get; private set; }

        /// <summary>Un dossier à copier : d'où, vers où (relatif à la sauvegarde), et quels fichiers.</summary>
        class Copy
        {
            public string From, To, Files, Title;
            public bool Browser;     // caches exclus, pas de contrôle fichier par fichier
        }

        List<Copy> _plan;

        /// <summary>
        /// Prépare la liste des copies et calcule la taille. Retourne un message si la destination ne convient pas
        /// (pas assez de place, fichiers de plus de 4 Go vers une clé FAT32), null si tout va bien.
        /// </summary>
        public string Prepare(Action<string> log)
        {
            _plan = new List<Copy>();
            foreach (var p in Profiles)
            {
                var profile = Path.Combine(Root, "Users", p);
                var known = KnownFolders.Of(Root, p);
                foreach (var f in StandardFolders.Where(x => RelPaths.Contains(x.RelPath)))
                {
                    var sources = SourcesOf(f.Name, f.RelPath, profile).Where(x => Directory.Exists(x.src)).ToList();
                    // Dossier déplacé (D:\Documents, OneDrive\Bureau) : c'est là que sont les vrais fichiers
                    if (known.TryGetValue(f.RelPath, out var real) && Directory.Exists(real) && !sources.Any(x => Same(x.src, real)))
                    {
                        var viaOneDrive = RelPaths.Contains(OneDriveRel) && OneDriveDirs(profile).Any(od => IsInside(real, od));
                        if (!viaOneDrive)
                        {
                            log?.Invoke(p + " : « " + f.Name + " » est dans " + real + ", copié depuis là.");
                            sources.Add((real, f.Name));
                        }
                    }
                    foreach (var (src, name) in sources) _plan.Add(new Copy { From = src, To = Path.Combine(p, name), Title = p + " : " + name });
                }
                if (Browsers)
                    foreach (var (name, path) in BrowserProfiles(profile))
                        _plan.Add(new Copy { From = path, To = Path.Combine(p, "Navigateurs", name), Title = p + " : navigateur " + name, Browser = true });
                if (Mail)
                    foreach (var (rel, files, into) in MailSources)
                        if (Directory.Exists(Path.Combine(profile, rel)))
                            _plan.Add(new Copy { From = Path.Combine(profile, rel), To = Path.Combine(p, into), Files = files, Title = p + " : " + into.Replace("\\", " / ") });
            }
            // Données rangées ailleurs que dans les dossiers habituels
            // (jamais le dossier de destination lui-même ni une ancienne sauvegarde : la copie tournerait en rond)
            var unusual = UnusualFolders(Root, Profiles)
                .Where(u => !IsInside(Dest, u.path) && !Path.GetFileName(u.path).StartsWith("Sauvegarde_", StringComparison.OrdinalIgnoreCase)
                            && !_plan.Any(c => Same(c.From, u.path))).ToList();
            if (Others) foreach (var (path, label) in unusual) _plan.Add(new Copy { From = path, To = Path.Combine("Autres dossiers", Env.SafeFileName(label)), Title = "Autre dossier : " + label });
            else NotCopied.AddRange(unusual.Select(u => u.label));

            string big = null;
            Bytes = 0;
            foreach (var c in _plan)
                foreach (var f in FilesOf(c.From, c))
                {
                    Bytes += f.Length;
                    if (f.Length >= 4294967295L && big == null) big = f.FullName;
                }
            try
            {
                var d = new DriveInfo(Path.GetPathRoot(Path.GetFullPath(Dest)));
                // 2 % de marge : tables du système de fichiers et arrondi des petits fichiers
                if (d.AvailableFreeSpace < Bytes * 1.02 + 50_000_000)
                    return "Il faut environ " + Fmt.Size(Bytes) + " et " + d.Name.TrimEnd('\\') + " n'a que " + Fmt.Size(d.AvailableFreeSpace) + " libres.";
                if (big != null && d.DriveFormat.StartsWith("FAT", StringComparison.OrdinalIgnoreCase))
                    return d.Name.TrimEnd('\\') + " est en FAT32 et ne peut pas recevoir un fichier de plus de 4 Go (" + Path.GetFileName(big) + "). Choisis un disque en NTFS ou exFAT.";
            }
            catch (ArgumentException) { }   // dossier réseau : place inconnue
            return null;
        }

        static bool Same(string a, string b) => string.Equals(Path.GetFullPath(a).TrimEnd('\\'), Path.GetFullPath(b).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase);

        static readonly HashSet<string> Caches = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        { "Cache", "Code Cache", "GPUCache", "Service Worker", "ShaderCache", "GrShaderCache", "cache2", "Crashpad", "Safe Browsing", "optimization_guide_model_store" };

        /// <summary>Fichiers que robocopy doit copier pour cet élément (mêmes règles que ses options).</summary>
        IEnumerable<FileInfo> FilesOf(string from, Copy c)
        {
            var stack = new Stack<string>();
            stack.Push(from);
            var target = Target != null ? Path.GetFullPath(Target) : null;
            while (stack.Count > 0)
            {
                var dir = stack.Pop();
                FileSystemInfo[] items;
                try { items = new DirectoryInfo(Long(dir)).GetFileSystemInfos(); } catch { continue; }
                foreach (var i in items)
                {
                    if (i is DirectoryInfo)
                    {
                        if ((i.Attributes & FileAttributes.ReparsePoint) != 0 && i.Name.IndexOf("OneDrive", StringComparison.OrdinalIgnoreCase) < 0 && !InCloud(i.Attributes)) continue;
                        if (c.Browser && Caches.Contains(i.Name)) continue;
                        var full = Path.Combine(dir, i.Name);
                        if (target != null && Same(full, target)) continue;
                        stack.Push(full);
                        continue;
                    }
                    var f = (FileInfo)i;
                    if ((f.Attributes & (FileAttributes.Offline | (FileAttributes)0x400000)) != 0) continue;   // « en ligne uniquement »
                    if (c.Files != null && !f.Name.EndsWith(c.Files.TrimStart('*'), StringComparison.OrdinalIgnoreCase)) continue;
                    var n = f.Name.ToLowerInvariant();
                    if (n == "desktop.ini" || n == "thumbs.db" || n.StartsWith("ntuser.")) continue;
                    yield return f;
                }
            }
        }

        static bool InCloud(FileAttributes a) => (a & (FileAttributes)0x180000) != 0;   // PINNED ou UNPINNED

        static string Long(string p) => p.Length > 2 && p[1] == ':' ? @"\\?\" + p : p;

        /// <summary>Lance la sauvegarde. Retourne vrai si elle a pu se faire (avec ou sans avertissements).</summary>
        public async Task<bool> RunAsync(Action<string> log)
        {
            Errors = 0;
            Snapshot photo = null;
            try
            {
                if (_plan == null)
                {
                    log("Calcul de la taille…");
                    var problem = await Task.Run(() => Prepare(log));
                    if (problem != null) { log(problem); Report(false, problem); return false; }
                }
                Target = Path.Combine(Dest, "Sauvegarde_" + Env.SafeFileName(Env.IsWinPE || Environment.MachineName == "MINWINPC" ? "PC" : Environment.MachineName) + "_" + DateTime.Now.ToString("yyyy-MM-dd_HH-mm"));
                Directory.CreateDirectory(Target);
                log("À copier : environ " + Fmt.Size(Bytes) + ".");

                if (!Env.IsWinPE)
                {
                    string why = null;
                    photo = await Task.Run(() => Snapshot.TryCreate(Root, out why));
                    log(photo != null ? "Photo instantanée du disque faite : les fichiers ouverts seront copiés aussi."
                        : "Pas de photo instantanée (" + why + ") : les fichiers ouverts ne pourront pas être copiés, ferme les logiciels.");
                }

                foreach (var c in _plan)
                {
                    log("— " + c.Title);
                    var from = photo?.Map(c.From) ?? c.From;
                    var to = Path.Combine(Target, c.To);
                    var extra = c.Browser ? "/XD " + string.Join(" ", Caches.Select(x => x.Contains(" ") ? "\"" + x + "\"" : x)) : NotInto(photo?.Map(Target) ?? Target);
                    var code = await RobocopyFiles(from, to, c.Files, log, extra);
                    if (code >= 8 && c.Browser) { Errors++; log("  Copie incomplète : le navigateur est peut-être ouvert."); }
                    if (c.Browser) continue;
                    // Le code de robocopy ne suffit pas : on vérifie que chaque fichier est là, avec la bonne taille
                    var lost = await Task.Run(() => FilesOf(from, c).Where(f =>
                    {
                        var rel = f.FullName.Replace(@"\\?\", "").Substring(from.TrimEnd('\\').Length).TrimStart('\\');
                        var copy = new FileInfo(Long(Path.Combine(to, rel)));
                        return !copy.Exists || copy.Length != f.Length;
                    }).Select(f => Path.Combine(c.From, f.FullName.Replace(@"\\?\", "").Substring(from.TrimEnd('\\').Length).TrimStart('\\'))).ToList());
                    if (lost.Count > 0) { Errors++; Missing.AddRange(lost); log("  " + lost.Count + " fichier(s) non copié(s) : " + string.Join(", ", lost.Take(3).Select(Path.GetFileName)) + (lost.Count > 3 ? "…" : "")); }
                }
                if (NotCopied.Count > 0)
                    log("À vérifier avec le client, NON copiés (hors des dossiers habituels) : " + string.Join(", ", NotCopied) + ".");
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
                if (Missing.Count > 0) File.WriteAllLines(Path.Combine(Target, "Fichiers NON copiés.txt"), Missing, new UTF8Encoding(true));
                File.WriteAllText(Path.Combine(Target, "LISEZMOI.txt"),
                    "Sauvegarde Rsolve du " + DateTime.Now.ToString("dd/MM/yyyy HH:mm") + "\r\n" +
                    "Utilisateurs : " + string.Join(", ", Profiles) + "\r\n" +
                    (Missing.Count == 0 ? "Contrôle : tous les fichiers sont là, avec la bonne taille.\r\n\r\n" : "Contrôle : " + Missing.Count + " fichier(s) manquant(s), liste dans « Fichiers NON copiés.txt ».\r\n\r\n") +
                    "Pour remettre les fichiers : Rsolve Boîte à outils > Sauvegarde des données > Restaurer,\r\n" +
                    "en choisissant le dossier d'un utilisateur. Les réseaux Wi-Fi se réimportent avec :\r\n" +
                    "netsh wlan add profile filename=\"fichier.xml\"\r\n", new UTF8Encoding(true));
                log(Errors == 0 ? "Sauvegarde terminée, chaque fichier contrôlé : " + Target : "Sauvegarde terminée avec " + Errors + " avertissement(s) : " + Target);
                Report(true, "Données de " + string.Join(", ", Profiles) + " (" + Fmt.Size(Bytes) + ") sauvegardées dans " + Target
                    + (Errors == 0 ? ", copie contrôlée." : ". " + (Missing.Count > 0 ? Missing.Count + " fichier(s) non copié(s), liste dans le dossier." : Errors + " avertissement(s).")));
                return true;
            }
            catch (Exception ex)
            {
                log("Erreur : " + ex.Message);
                Report(false, "Sauvegarde interrompue : " + ex.Message);
                return false;
            }
            finally { if (photo != null) await Task.Run(() => photo.Dispose()); }
        }

        void Report(bool done, string text) => InterventionLog.Add("Sauvegarde des données", !done ? HealthLevel.Bad : Errors == 0 ? HealthLevel.Good : HealthLevel.Caution, text);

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
                // Sans NTUSER.DAT, c'est souvent un compte abîmé (disque mourant) : ses fichiers comptent autant que les autres
                if (!File.Exists(Path.Combine(dir, "NTUSER.DAT")) && !new[] { "Desktop", "Documents", "Pictures" }.Any(d => Directory.Exists(Path.Combine(dir, d)))) continue;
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

        /// <summary>Profils des navigateurs présents (favoris, historique, extensions).</summary>
        static IEnumerable<(string name, string path)> BrowserProfiles(string profile)
            => new[]
            {
                ("Chrome", Path.Combine(profile, @"AppData\Local\Google\Chrome\User Data")),
                ("Edge", Path.Combine(profile, @"AppData\Local\Microsoft\Edge\User Data")),
                ("Firefox", Path.Combine(profile, @"AppData\Roaming\Mozilla\Firefox")),
            }.Where(x => Directory.Exists(x.Item2));

        // ---------- Restauration ----------

        /// <summary>
        /// Où remettre un dossier : l'emplacement réel du compte (Windows 11 met souvent le Bureau dans OneDrive), sinon
        /// le dossier d'origine du profil.
        /// </summary>
        public static string RestoreTarget(string root, string user, string relPath)
            => KnownFolders.Of(root, user).TryGetValue(relPath, out var real) ? real : Path.Combine(root, "Users", user, relPath);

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
