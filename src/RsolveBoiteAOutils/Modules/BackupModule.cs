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

        readonly Item[] Folders = BackupJob.StandardFolders.Select(f => new Item { Name = f.Name, RelPath = f.RelPath, On = f.On }).ToArray();

        readonly ScrollPage _page = new ScrollPage();
        readonly ComboBox _windows = new DarkCombo { DropDownStyle = ComboBoxStyle.DropDownList, Width = 320, BackColor = Theme.Surface2, ForeColor = Theme.Text, FlatStyle = FlatStyle.Flat };
        readonly FlowLayoutPanel _profiles = new FlowLayoutPanel { AutoSize = true, BackColor = System.Drawing.Color.Transparent, WrapContents = true };
        readonly CheckBox _browsers = Ui.Check("Profils des navigateurs : favoris, historique, extensions (Chrome, Edge, Firefox)", true);
        readonly CheckBox _wifi = Ui.Check("Réseaux Wi-Fi enregistrés (avec leurs mots de passe, en clair)", false);
        readonly CheckBox _apps = Ui.Check("Liste des logiciels installés (pour savoir quoi réinstaller)", true);
        readonly CheckBox _mail = Ui.Check("Messagerie et notes : fichiers Outlook (.pst), signatures Outlook, Thunderbird, Pense-bêtes", true);
        readonly CheckBox _others = Ui.Check("Autres dossiers trouvés hors des emplacements habituels (liste après « Calculer la taille »)", false);
        readonly Label _oneDriveNote = Ui.Label("", Theme.Body, Theme.Warning, true);
        readonly TextBox _dest = Ui.Input();
        readonly LogBox _console = Ui.Console();
        readonly Label _sizes = Ui.Muted("");
        readonly RButton _go = new RButton("Lancer la sauvegarde", true);
        readonly TextBox _restoreFrom = Ui.Input();
        readonly ComboBox _restoreTo = new DarkCombo { DropDownStyle = ComboBoxStyle.DropDownList, Width = 240, BackColor = Theme.Surface2, ForeColor = Theme.Text, FlatStyle = FlatStyle.Flat };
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
                                       + "Les fichiers ouverts sont copiés aussi (photo instantanée du disque), mais ferme Outlook et les navigateurs si tu peux. Chaque fichier est contrôlé après la copie. "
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
            dst.Controls.Add(Ui.Row(_dest, browse));
            dst.Controls.Add(_drives);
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

        readonly FlowLayoutPanel _drives = Ui.Row();

        /// <summary>Relu à chaque passage : le disque externe est souvent branché après l'ouverture de l'appli.</summary>
        public override void OnShow()
        {
            Ui.Empty(_drives);
            var sys = Root ?? "";
            foreach (var d in DriveInfo.GetDrives().Where(x => { try { return x.IsReady && (x.DriveType == DriveType.Removable || x.DriveType == DriveType.Fixed); } catch { return false; } })
                         // Ni WinPE lui-même, ni la partition qui fait démarrer la clé : la remplir l'empêcherait d'être mise à jour
                         .Where(x => !(Env.IsWinPE && x.Name.StartsWith("X", StringComparison.OrdinalIgnoreCase)) && SafeLabel(x) != "WINPE")
                         .OrderBy(x => string.Equals(x.Name, sys, StringComparison.OrdinalIgnoreCase)))
            {
                var name = SafeLabel(d);
                var b = new RButton(d.Name.TrimEnd('\\') + " " + (name.Length == 0 ? "" : name + " ") + "(" + Fmt.Size(d.AvailableFreeSpace) + " libres)");
                var root = d.RootDirectory.FullName;
                b.Click += (s, e) => _dest.Text = root;
                _drives.Controls.Add(b);
            }
        }

        public override void OnFirstShow()
        {
            foreach (var root in BackupJob.FindWindows()) _windows.Items.Add(root);
            if (_windows.Items.Count > 0) _windows.SelectedIndex = 0;
            if (Env.IsWinPE) { _wifi.Checked = false; _wifi.Enabled = false; }
        }

        string Root => _windows.SelectedItem as string;

        void LoadProfiles()
        {
            Ui.Empty(_profiles);
            _restoreTo.Items.Clear();
            if (Root == null) return;
            try
            {
                foreach (var name in BackupJob.ProfilesOf(Root))
                {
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
            var found = BackupJob.RedirectedOneDrives(Root, _profiles.Controls.OfType<CheckBox>().Select(c => c.Text));
            if (found.Count == 0) return;
            var box = Folders.First(f => f.RelPath == BackupJob.OneDriveRel).Box;
            if (box != null) box.Checked = true;
            _oneDriveNote.Text = "Bureau / Documents / Images redirigés dans OneDrive (" + string.Join(", ", found) + ") : la case OneDrive a été cochée pour ne pas les oublier.";
        }

        List<string> SelectedProfiles() => _profiles.Controls.OfType<CheckBox>().Where(c => c.Checked).Select(c => c.Text).ToList();

        void Browse(TextBox target)
        {
            var dir = PathPicker.Folder(FindForm(), "Choisir un dossier", target.Text);
            if (dir != null) target.Text = dir;
        }

        void Log(string s) => _console.Line(s);

        async Task MeasureAsync()
        {
            var profiles = SelectedProfiles();
            _sizes.Text = "Calcul…";
            var root = Root;
            if (root == null || profiles.Count == 0) { _sizes.Text = "Coche au moins un utilisateur."; return; }
            var job = NewJob(profiles, Path.GetTempPath());
            var moved = new List<string>();
            await Task.Run(() => job.Prepare(moved.Add));
            var total = job.Bytes;
            var unusual = await Task.Run(() => BackupJob.UnusualFolders(root, profiles).Select(u => (u.label, size: BackupJob.DirSize(u.path))).Where(u => u.size >= 10_000_000).ToList());
            var text = "Environ " + Fmt.Size(total, false) + " à copier pour " + profiles.Count + " utilisateur(s)." + (moved.Count > 0 ? "\n" + string.Join("\n", moved) : "");
            if (unusual.Count > 0)
                text += "\nÀ vérifier avec le client, hors des dossiers habituels" + (_others.Checked ? " (seront copiés)" : " (cocher « Autres dossiers » pour les copier)") + " : "
                        + string.Join(", ", unusual.Select(u => u.label + " (" + Fmt.Size(u.size, false) + ")")) + ".";
            _sizes.Text = text;
        }

        async Task BackupAsync()
        {
            if (_busy) return;
            if (Root == null) { DarkMessageBox.Show(FindForm(), "Aucun Windows trouvé.", "Rsolve"); return; }
            var dest = _dest.Text.Trim();
            if (dest.Length < 2 || !Directory.Exists(Path.GetPathRoot(dest))) { DarkMessageBox.Show(FindForm(), "Choisis un dossier de destination valide.", "Rsolve"); return; }
            if (string.Equals(Path.GetPathRoot(dest), Root, StringComparison.OrdinalIgnoreCase)
                && !Dialogs.Confirm(FindForm(), "La destination est sur le même disque que les données. Si tu réinstalles Windows en formatant ce disque, la sauvegarde sera perdue. Continuer ?", true))
                return;
            var profiles = SelectedProfiles();
            if (profiles.Count == 0) { DarkMessageBox.Show(FindForm(), "Coche au moins un utilisateur.", "Rsolve"); return; }

            var job = NewJob(profiles, dest);
            _busy = true;
            _go.Enabled = false;
            _console.Clear();
            try
            {
                Log("Calcul de la taille et de la place…");
                var problem = await Task.Run(() => job.Prepare(Log));
                if (problem != null)
                {
                    Log(problem);
                    DarkMessageBox.Show(FindForm(), problem, "Rsolve", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    return;
                }
                using (Operations.Begin("Sauvegarde des données"))
                    await job.RunAsync(Log);
                if (job.Missing.Count > 0)
                    DarkMessageBox.Show(FindForm(), job.Missing.Count + " fichier(s) n'ont pas pu être copiés. La liste est dans « Fichiers NON copiés.txt », dans le dossier de la sauvegarde.\n\nRegarde-la AVANT d'effacer quoi que ce soit.",
                        "Rsolve", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
            finally
            {
                _busy = false;
                _go.Enabled = true;
            }
        }

        BackupJob NewJob(List<string> profiles, string dest) => new BackupJob
        {
            Root = Root,
            Profiles = profiles,
            RelPaths = Folders.Where(x => x.Box.Checked).Select(x => x.RelPath).ToList(),
            Browsers = _browsers.Checked,
            Mail = _mail.Checked,
            Others = _others.Checked,
            Wifi = _wifi.Checked,
            Apps = _apps.Checked,
            Dest = dest,
        };

        async Task RestoreAsync()
        {
            if (_busy) return;
            var from = _restoreFrom.Text.Trim();
            var user = _restoreTo.SelectedItem as string;
            if (!Directory.Exists(from) || user == null) { DarkMessageBox.Show(FindForm(), "Choisis le dossier d'un utilisateur dans la sauvegarde et le compte de destination.", "Rsolve"); return; }
            // Accepte le dossier racine de la sauvegarde s'il ne contient qu'un utilisateur
            if (!Folders.Any(f => Directory.Exists(Path.Combine(from, f.Name))))
            {
                var subs = Directory.GetDirectories(from).Where(d => Folders.Any(f => Directory.Exists(Path.Combine(d, f.Name)))).ToList();
                if (subs.Count == 1) from = subs[0];
                else { DarkMessageBox.Show(FindForm(), "Choisis le dossier d'un utilisateur (celui qui contient Bureau, Documents…).", "Rsolve"); return; }
            }
            if (!Dialogs.Confirm(FindForm(), "Remettre les fichiers de " + from + " dans le compte " + user + " ?\nUn fichier du même nom n'est remplacé que si celui de la sauvegarde est plus récent.")) return;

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
                        var to = f.RelPath == BackupJob.OneDriveRel ? Path.Combine(Root, "Users", user, f.RelPath) : await Task.Run(() => BackupJob.RestoreTarget(Root, user, f.RelPath));
                        Log("— " + f.Name + " → " + to);
                        var code = await BackupJob.Robocopy(src, to, Log, "/XO");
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
