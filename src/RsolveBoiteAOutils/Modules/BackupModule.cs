using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Win32;
using Rsolve.Core;
using Rsolve.Disks;
using Rsolve.UI;

namespace Rsolve.Modules
{
    /// <summary>
    /// Sauvegarde des données d'un client avant une réinstallation (et restauration après) :
    /// dossiers personnels, favoris des navigateurs, Wi-Fi, liste des logiciels. Marche aussi depuis WinPE.
    /// </summary>
    public class BackupModule : ModuleView
    {
        class Item
        {
            public string Name;           // nom affiché et nom du dossier dans la sauvegarde
            public string RelPath;        // chemin relatif au profil
            public bool On = true;
            public CheckBox Box;
        }

        static readonly Item[] Folders =
        {
            new Item { Name = "Bureau", RelPath = "Desktop" },
            new Item { Name = "Documents", RelPath = "Documents" },
            new Item { Name = "Images", RelPath = "Pictures" },
            new Item { Name = "Musique", RelPath = "Music" },
            new Item { Name = "Vidéos", RelPath = "Videos" },
            new Item { Name = "Téléchargements", RelPath = "Downloads" },
            new Item { Name = "OneDrive (fichiers présents sur le PC)", RelPath = "OneDrive", On = false },
        };

        static readonly string[] SkipProfiles = { "Public", "Default", "Default User", "All Users", "defaultuser0", "WDAGUtilityAccount" };

        readonly ScrollPage _page = new ScrollPage();
        readonly ComboBox _windows = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 320, BackColor = Theme.Surface2, ForeColor = Theme.Text, FlatStyle = FlatStyle.Flat };
        readonly FlowLayoutPanel _profiles = new FlowLayoutPanel { AutoSize = true, BackColor = System.Drawing.Color.Transparent, WrapContents = true };
        readonly CheckBox _browsers = Ui.Check("Profils des navigateurs : favoris, historique, extensions (Chrome, Edge, Firefox)", true);
        readonly CheckBox _wifi = Ui.Check("Réseaux Wi-Fi enregistrés (avec leurs mots de passe, en clair)", false);
        readonly CheckBox _apps = Ui.Check("Liste des logiciels installés (pour savoir quoi réinstaller)", true);
        readonly CheckBox _mail = Ui.Check("Messagerie et notes : fichiers Outlook (.pst), signatures Outlook, Thunderbird, Pense-bêtes", true);
        readonly CheckBox _others = Ui.Check("Autres dossiers trouvés hors des emplacements habituels (liste après « Calculer la taille »)", false);
        readonly Label _oneDriveNote = Ui.Label("", Theme.Body, Theme.Warning, true);
        readonly TextBox _dest = Ui.Input();
        readonly TextBox _console = Ui.Console();
        readonly Label _sizes = Ui.Muted("");
        readonly RButton _go = new RButton("Lancer la sauvegarde", true);
        readonly TextBox _restoreFrom = Ui.Input();
        readonly ComboBox _restoreTo = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 240, BackColor = Theme.Surface2, ForeColor = Theme.Text, FlatStyle = FlatStyle.Flat };
        bool _busy;

        public override string Title => "Sauvegarde des données";

        public BackupModule()
        {
            Controls.Add(_page);
            _page.Add(Ui.Label("Sauvegarde des données", Theme.H1));
            _page.Add(Ui.Muted("Copie les données du client vers un disque externe avant une réinstallation, puis les remet en place après. Depuis WinPE, ça marche même si Windows ne démarre plus."));

            var src = new Card("1. Quel Windows et quels utilisateurs ?");
            src.Controls.Add(_windows);
            src.Controls.Add(_profiles);
            _page.Add(src);

            var what = new Card("2. Quoi sauvegarder ?");
            var row = new FlowLayoutPanel { AutoSize = true, BackColor = System.Drawing.Color.Transparent, WrapContents = true };
            foreach (var f in Folders)
            {
                f.Box = Ui.Check(f.Name, f.On);
                row.Controls.Add(f.Box);
            }
            what.Controls.Add(row);
            what.Controls.Add(_browsers);
            what.Controls.Add(_wifi);
            what.Controls.Add(_apps);
            what.Controls.Add(_mail);
            what.Controls.Add(_others);
            what.Controls.Add(_oneDriveNote);
            what.Controls.Add(Ui.Muted("Les mots de passe Wi-Fi sont écrits en clair dans la sauvegarde : coche seulement avec l'accord du client et garde le disque en lieu sûr. "
                                       + "Les mots de passe des navigateurs restent chiffrés : ils ne se récupèrent qu'avec la même session Windows ou via la synchronisation du compte Google / Microsoft / Firefox. "
                                       + "Ferme les navigateurs et Outlook avant de lancer : un fichier ouvert ne peut pas être copié. "
                                       + "OneDrive : seuls les fichiers présents sur le PC sont copiés (ceux « en ligne uniquement » sont déjà dans le cloud)."));
            what.Controls.Add(_sizes);
            var measure = new RButton("Calculer la taille");
            measure.Click += async (s, e) => await MeasureAsync();
            what.Controls.Add(Ui.Row(measure));
            _page.Add(what);

            var dst = new Card("3. Où ?", "Un disque externe ou une clé, assez grand. Un dossier au nom du PC et à la date est créé dedans.");
            _dest.Width = 360;
            var browse = new RButton("Parcourir");
            browse.Click += (s, e) => Browse(_dest);
            var drives = new FlowLayoutPanel { AutoSize = true, BackColor = System.Drawing.Color.Transparent };
            foreach (var d in DriveInfo.GetDrives().Where(x => x.IsReady && (x.DriveType == DriveType.Removable || x.DriveType == DriveType.Fixed)))
            {
                var label = d.Name.TrimEnd('\\') + " " + (string.IsNullOrEmpty(SafeLabel(d)) ? "" : SafeLabel(d) + " ") + "(" + Fmt.Size(d.AvailableFreeSpace) + " libres)";
                var b = new RButton(label);
                var root = d.RootDirectory.FullName;
                b.Click += (s, e) => _dest.Text = root;
                drives.Controls.Add(b);
            }
            dst.Controls.Add(Ui.Row(_dest, browse));
            dst.Controls.Add(drives);
            dst.Controls.Add(Ui.Row(_go));
            dst.Controls.Add(_console);
            _page.Add(dst);

            var restore = new Card("Restaurer une sauvegarde", "Après la réinstallation : choisis le dossier de sauvegarde d'un utilisateur et le compte où remettre ses fichiers.");
            _restoreFrom.Width = 360;
            var browse2 = new RButton("Parcourir");
            browse2.Click += (s, e) => Browse(_restoreFrom);
            var restoreGo = new RButton("Restaurer", true);
            restoreGo.Click += async (s, e) => await RestoreAsync();
            restore.Controls.Add(Ui.Row(Ui.Label("Sauvegarde :", Theme.Body, Theme.Muted), _restoreFrom, browse2));
            restore.Controls.Add(Ui.Row(Ui.Label("Vers le compte :", Theme.Body, Theme.Muted), _restoreTo, restoreGo));
            _page.Add(restore);

            _windows.SelectedIndexChanged += (s, e) => LoadProfiles();
            _go.Click += async (s, e) => await BackupAsync();
        }

        static string SafeLabel(DriveInfo d) { try { return d.VolumeLabel; } catch { return ""; } }

        public override void OnFirstShow()
        {
            foreach (var root in FindWindows()) _windows.Items.Add(root);
            if (_windows.Items.Count > 0) _windows.SelectedIndex = 0;
            if (Env.IsWinPE) { _wifi.Checked = false; _wifi.Enabled = false; }
        }

        /// <summary>Lecteurs contenant un Windows (le Windows en cours, ou ceux trouvés depuis WinPE).</summary>
        static List<string> FindWindows()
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

        string Root => _windows.SelectedItem as string;

        void LoadProfiles()
        {
            _profiles.Controls.Clear();
            _restoreTo.Items.Clear();
            if (Root == null) return;
            try
            {
                foreach (var dir in Directory.GetDirectories(Path.Combine(Root, "Users")))
                {
                    var name = Path.GetFileName(dir);
                    if (SkipProfiles.Contains(name, StringComparer.OrdinalIgnoreCase)) continue;
                    if (!File.Exists(Path.Combine(dir, "NTUSER.DAT"))) continue;
                    _profiles.Controls.Add(Ui.Check(name, true));
                    _restoreTo.Items.Add(name);
                }
            }
            catch (Exception ex) { _profiles.Controls.Add(Ui.Muted("Lecture des profils impossible : " + ex.Message)); }
            if (_restoreTo.Items.Count > 0) _restoreTo.SelectedIndex = 0;
            CheckOneDrive();
        }

        /// <summary>
        /// Windows 10/11 déplace souvent Bureau, Documents et Images dans OneDrive. Les fichiers du client sont
        /// alors dans Users\nom\OneDrive\Bureau et pas dans Users\nom\Desktop : sans OneDrive coché, ils seraient oubliés.
        /// </summary>
        void CheckOneDrive()
        {
            _oneDriveNote.Text = "";
            if (Root == null) return;
            var found = new List<string>();
            foreach (var p in _profiles.Controls.OfType<CheckBox>().Select(c => c.Text))
                foreach (var od in OneDriveDirs(Path.Combine(Root, "Users", p)))
                {
                    string[] subs;
                    try { subs = Directory.GetDirectories(od); } catch { continue; }
                    if (SafetyRules.HoldsRedirectedFolders(subs)) found.Add(p + @"\" + Path.GetFileName(od));
                }
            if (found.Count == 0) return;
            var box = Folders.First(f => f.RelPath == "OneDrive").Box;
            if (box != null) box.Checked = true;
            _oneDriveNote.Text = "Bureau / Documents / Images redirigés dans OneDrive (" + string.Join(", ", found) + ") : la case OneDrive a été cochée pour ne pas les oublier.";
        }

        /// <summary>Dossiers OneDrive d'un profil : « OneDrive », « OneDrive - Personal », « OneDrive - Entreprise »…</summary>
        static List<string> OneDriveDirs(string profile)
        {
            try
            {
                return Directory.GetDirectories(profile, "OneDrive*")
                    .Where(d => (new DirectoryInfo(d).Attributes & FileAttributes.ReparsePoint) == 0)
                    .OrderBy(d => d.Length).ToList();
            }
            catch { return new List<string>(); }
        }

        /// <summary>Sources d'un dossier coché pour un profil : le dossier lui-même, ou tous les dossiers OneDrive.</summary>
        static List<(string src, string name)> SourcesOf(Item f, string profile)
        {
            if (f.RelPath != "OneDrive") return new List<(string, string)> { (Path.Combine(profile, f.RelPath), f.Name) };
            return OneDriveDirs(profile).Select(d =>
            {
                var n = Path.GetFileName(d);
                return (d, n.Equals("OneDrive", StringComparison.OrdinalIgnoreCase) ? f.Name : n);
            }).ToList();
        }

        /// <summary>Messagerie et notes : (dossier source relatif au profil, fichiers à prendre, dossier dans la sauvegarde).</summary>
        static readonly (string rel, string files, string dest)[] MailSources =
        {
            (@"AppData\Local\Microsoft\Outlook", "*.pst", @"Messagerie\Outlook"),
            (@"AppData\Roaming\Microsoft\Outlook", "*.pst", @"Messagerie\Outlook"),
            (@"AppData\Roaming\Microsoft\Signatures", null, @"Messagerie\Signatures Outlook"),
            (@"AppData\Roaming\Thunderbird", null, @"Messagerie\Thunderbird"),
            (@"AppData\Local\Packages\Microsoft.MicrosoftStickyNotes_8wekyb3d8bbwe\LocalState", null, "Pense-bêtes"),
        };

        /// <summary>
        /// Dossiers qui peuvent contenir des données du client mais que la sauvegarde standard ne prend pas :
        /// dossiers perso à la racine du profil (Projets, Saved Games…) et à la racine du disque (C:\Photos…).
        /// </summary>
        List<(string path, string label)> UnusualFolders(IEnumerable<string> profiles)
        {
            var list = new List<(string, string)>();
            if (Root == null) return list;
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
                    foreach (var d in Directory.GetDirectories(Path.Combine(Root, "Users", p)))
                        if (SafetyRules.IsUnusualProfileFolder(Path.GetFileName(d)) && Usable(d)) list.Add((d, p + @"\" + Path.GetFileName(d)));
                }
                catch { }
            }
            try
            {
                foreach (var d in Directory.GetDirectories(Root))
                    if (SafetyRules.IsUnusualRootFolder(Path.GetFileName(d)) && Usable(d)) list.Add((d, "Racine " + Path.GetFileName(d)));
            }
            catch { }
            return list;
        }

        List<string> SelectedProfiles() => _profiles.Controls.OfType<CheckBox>().Where(c => c.Checked).Select(c => c.Text).ToList();

        void Browse(TextBox target)
        {
            try
            {
                using (var dlg = new FolderBrowserDialog { ShowNewFolderButton = true })
                    if (dlg.ShowDialog(FindForm()) == DialogResult.OK) target.Text = dlg.SelectedPath;
            }
            catch
            {
                var s = Dialogs.Text(FindForm(), "Dossier", "Chemin du dossier :", target.Text);
                if (s != null) target.Text = s;
            }
        }

        void Log(string s) => Safe(() => _console.AppendText(s + Environment.NewLine));

        async Task MeasureAsync()
        {
            var profiles = SelectedProfiles();
            var folders = Folders.Where(f => f.Box.Checked).ToList();
            _sizes.Text = "Calcul…";
            var root = Root;
            var total = await Task.Run(() =>
                profiles.Sum(p => folders.Sum(f => SourcesOf(f, Path.Combine(root, "Users", p)).Sum(x => DirSize(x.src)))));
            var unusual = await Task.Run(() => UnusualFolders(profiles).Select(u => (u.label, size: DirSize(u.path))).Where(u => u.size >= 10_000_000).ToList());
            var text = "Environ " + Fmt.Size(total, false) + " à copier pour " + profiles.Count + " utilisateur(s).";
            if (unusual.Count > 0)
                text += "\nÀ vérifier avec le client, hors des dossiers habituels" + (_others.Checked ? " (seront copiés)" : " (cocher « Autres dossiers » pour les copier)") + " : "
                        + string.Join(", ", unusual.Select(u => u.label + " (" + Fmt.Size(u.size, false) + ")")) + ".";
            _sizes.Text = text;
        }

        static long DirSize(string dir)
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
        static string NotInto(string target) => "/XD \"" + target.TrimEnd('\\') + "\"";

        /// <summary>Vrai si path est dans folder (ou est folder).</summary>
        static bool IsInside(string path, string folder)
        {
            var p = Path.GetFullPath(path).TrimEnd('\\') + "\\";
            var f = Path.GetFullPath(folder).TrimEnd('\\') + "\\";
            return p.StartsWith(f, StringComparison.OrdinalIgnoreCase);
        }

        static Task<int> Robocopy(string from, string to, Action<string> log, params string[] extra)
            => RobocopyFiles(from, to, null, log, extra);

        /// <summary>
        /// Copie avec robocopy. files : filtre de fichiers (ex. « *.pst »), placé juste après les deux dossiers.
        /// /XA:O : les fichiers « en ligne uniquement » (OneDrive) ne sont pas téléchargés, ils sont déjà dans le cloud.
        /// </summary>
        static Task<int> RobocopyFiles(string from, string to, string files, Action<string> log, params string[] extra)
        {
            var args = "\"" + from.TrimEnd('\\') + "\" \"" + to.TrimEnd('\\') + "\"" + (string.IsNullOrEmpty(files) ? "" : " " + files)
                       + " /E /R:1 /W:1 /XJ /XA:O /MT:8 /NP /NFL /NDL /XF desktop.ini thumbs.db ntuser.* " + string.Join(" ", extra);
            return Runner.RunAsync(Runner.Sys("robocopy.exe"), args, log);
        }

        async Task BackupAsync()
        {
            if (_busy) return;
            if (Root == null) { MessageBox.Show(FindForm(), "Aucun Windows trouvé.", "Rsolve"); return; }
            var dest = _dest.Text.Trim();
            if (dest.Length < 2 || !Directory.Exists(Path.GetPathRoot(dest))) { MessageBox.Show(FindForm(), "Choisis un dossier de destination valide.", "Rsolve"); return; }
            if (string.Equals(Path.GetPathRoot(dest), Root, StringComparison.OrdinalIgnoreCase)
                && !Dialogs.Confirm(FindForm(), "La destination est sur le même disque que les données. Si tu réinstalles Windows en formatant ce disque, la sauvegarde sera perdue. Continuer ?", true))
                return;
            var profiles = SelectedProfiles();
            if (profiles.Count == 0) { MessageBox.Show(FindForm(), "Coche au moins un utilisateur.", "Rsolve"); return; }

            _busy = true;
            _go.Enabled = false;
            _console.Clear();
            var op = Operations.Begin("Sauvegarde des données");
            var target = Path.Combine(dest, "Sauvegarde_" + Env.SafeFileName(Environment.MachineName == "MINWINPC" ? "PC" : Environment.MachineName) + "_" + DateTime.Now.ToString("yyyy-MM-dd_HH-mm"));
            int errors = 0;
            try
            {
                Directory.CreateDirectory(target);
                foreach (var p in profiles)
                {
                    var profile = Path.Combine(Root, "Users", p);
                    var outDir = Path.Combine(target, p);
                    foreach (var f in Folders.Where(x => x.Box.Checked))
                    {
                        foreach (var (src, name) in SourcesOf(f, profile))
                        {
                            if (!Directory.Exists(src)) continue;
                            Log("— " + p + " : " + name);
                            var code = await Robocopy(src, Path.Combine(outDir, name), Log, NotInto(target));
                            if (code >= 8) { errors++; Log("  Certains fichiers n'ont pas pu être copiés (code " + code + ")."); }
                        }
                    }
                    if (_browsers.Checked) errors += await BrowsersAsync(profile, Path.Combine(outDir, "Navigateurs"));
                    if (_mail.Checked)
                    {
                        foreach (var (rel, files, into) in MailSources)
                        {
                            var src = Path.Combine(profile, rel);
                            if (!Directory.Exists(src)) continue;
                            Log("— " + p + " : " + into.Replace("\\", " / "));
                            var code = await RobocopyFiles(src, Path.Combine(outDir, into), files, Log);
                            if (code >= 8) { errors++; Log("  Copie incomplète (code " + code + ") : Outlook ou Thunderbird est peut-être ouvert."); }
                        }
                    }
                }

                // Données rangées ailleurs que dans les dossiers habituels
                // (jamais le dossier de destination lui-même ni une ancienne sauvegarde : la copie tournerait en rond)
                var unusual = UnusualFolders(profiles)
                    .Where(u => !IsInside(target, u.path) && !Path.GetFileName(u.path).StartsWith("Sauvegarde_", StringComparison.OrdinalIgnoreCase)).ToList();
                if (unusual.Count > 0 && _others.Checked)
                {
                    foreach (var (path, label) in unusual)
                    {
                        Log("— Autre dossier : " + label);
                        var code = await Robocopy(path, Path.Combine(target, "Autres dossiers", Env.SafeFileName(label)), Log, NotInto(target));
                        if (code >= 8) { errors++; Log("  Certains fichiers n'ont pas pu être copiés (code " + code + ")."); }
                    }
                }
                else if (unusual.Count > 0)
                    Log("À vérifier avec le client, NON copiés (hors des dossiers habituels) : " + string.Join(", ", unusual.Select(u => u.label)) + ".");
                if (_wifi.Checked && !Env.IsWinPE)
                {
                    var wifiDir = Path.Combine(target, "Wi-Fi");
                    Directory.CreateDirectory(wifiDir);
                    Log("— Réseaux Wi-Fi");
                    await Runner.RunAsync(Runner.Sys("netsh.exe"), "wlan export profile key=clear folder=\"" + wifiDir + "\"", Log);
                }
                if (_apps.Checked && !Env.IsWinPE)
                {
                    File.WriteAllText(Path.Combine(target, "Logiciels installés.txt"), InstalledApps(), new UTF8Encoding(true));
                    Log("— Liste des logiciels enregistrée");
                }
                File.WriteAllText(Path.Combine(target, "LISEZMOI.txt"),
                    "Sauvegarde Rsolve du " + DateTime.Now.ToString("dd/MM/yyyy HH:mm") + "\r\n" +
                    "Utilisateurs : " + string.Join(", ", profiles) + "\r\n\r\n" +
                    "Pour remettre les fichiers : Rsolve Boîte à outils > Sauvegarde des données > Restaurer,\r\n" +
                    "en choisissant le dossier d'un utilisateur. Les réseaux Wi-Fi se réimportent avec :\r\n" +
                    "netsh wlan add profile filename=\"fichier.xml\"\r\n", new UTF8Encoding(true));
                Log(errors == 0 ? "Sauvegarde terminée sans erreur : " + target : "Sauvegarde terminée avec " + errors + " avertissement(s) : " + target);
                InterventionLog.Add("Sauvegarde des données", errors == 0 ? HealthLevel.Good : HealthLevel.Caution,
                    "Données de " + string.Join(", ", profiles) + " sauvegardées dans " + target + (errors == 0 ? "." : " (" + errors + " avertissement(s), quelques fichiers en cours d'utilisation non copiés)."));
            }
            catch (Exception ex) { Log("Erreur : " + ex.Message); }
            finally
            {
                op.Dispose();
                _busy = false;
                _go.Enabled = true;
            }
        }

        /// <summary>Favoris et données de navigateur (Chrome, Edge, Firefox) : on copie les profils sans les caches.</summary>
        async Task<int> BrowsersAsync(string profile, string outDir)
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
                Log("— Navigateur " + name);
                var code = await Robocopy(path, Path.Combine(outDir, name), Log,
                    "/XD Cache \"Code Cache\" GPUCache \"Service Worker\" ShaderCache GrShaderCache cache2 \"Crashpad\" \"Safe Browsing\" \"optimization_guide_model_store\"");
                if (code >= 8) errors++;
            }
            return errors;
        }

        static string InstalledApps()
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
            return "Logiciels installés sur " + Environment.MachineName + " le " + DateTime.Now.ToString("dd/MM/yyyy") + "\r\n\r\n" + string.Join("\r\n", names);
        }

        async Task RestoreAsync()
        {
            if (_busy) return;
            var from = _restoreFrom.Text.Trim();
            var user = _restoreTo.SelectedItem as string;
            if (!Directory.Exists(from) || user == null) { MessageBox.Show(FindForm(), "Choisis le dossier d'un utilisateur dans la sauvegarde et le compte de destination.", "Rsolve"); return; }
            // Accepte le dossier racine de la sauvegarde s'il ne contient qu'un utilisateur
            if (!Folders.Any(f => Directory.Exists(Path.Combine(from, f.Name))))
            {
                var subs = Directory.GetDirectories(from).Where(d => Folders.Any(f => Directory.Exists(Path.Combine(d, f.Name)))).ToList();
                if (subs.Count == 1) from = subs[0];
                else { MessageBox.Show(FindForm(), "Choisis le dossier d'un utilisateur (celui qui contient Bureau, Documents…).", "Rsolve"); return; }
            }
            var profile = Path.Combine(Root, "Users", user);
            if (!Dialogs.Confirm(FindForm(), "Remettre les fichiers de " + from + " dans le compte " + user + " ?\nLes fichiers existants du même nom seront remplacés par ceux de la sauvegarde s'ils sont plus anciens.")) return;

            _busy = true;
            _console.Clear();
            int errors = 0;
            try
            {
                using (Operations.Begin("Restauration des données"))
                {
                    foreach (var f in Folders)
                    {
                        var src = Path.Combine(from, f.Name);
                        if (!Directory.Exists(src)) continue;
                        Log("— " + f.Name);
                        var code = await Robocopy(src, Path.Combine(profile, f.RelPath), Log, "/XO");
                        if (code >= 8) { errors++; Log("  Certains fichiers n'ont pas pu être remis (code " + code + ")."); }
                    }
                }
                var nav = Path.Combine(from, "Navigateurs");
                if (Directory.Exists(nav))
                    Log("Les profils de navigateurs sont dans " + nav + " : remets-les après avoir lancé une première fois le navigateur, navigateur fermé.");
                foreach (var extra in new[] { "Messagerie", "Pense-bêtes" })
                    if (Directory.Exists(Path.Combine(from, extra)))
                        Log(extra + " : à remettre à la main depuis " + Path.Combine(from, extra) + " (Outlook : Fichier > Ouvrir > Fichier de données Outlook).");
                foreach (var od in Directory.GetDirectories(from, "OneDrive - *"))
                    Log(Path.GetFileName(od) + " : à remettre après avoir reconnecté OneDrive, depuis " + od + ".");
                Log(errors == 0 ? "Restauration terminée." : "Restauration terminée avec " + errors + " avertissement(s).");
                InterventionLog.Add("Restauration des données", errors == 0 ? HealthLevel.Good : HealthLevel.Caution, "Fichiers de " + Path.GetFileName(from) + " remis dans le compte " + user + ".");
            }
            catch (Exception ex) { Log("Erreur : " + ex.Message); }
            finally { _busy = false; }
        }
    }
}
