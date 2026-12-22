using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;
using Rsolve.UI;
using RsolvePilotes.Models;
using RsolvePilotes.Services;
using Runner = Rsolve.Core.Runner;

namespace Rsolve.Modules
{
    /// <summary>
    /// Pilotes : même moteur que Rsolve Pilotes (Windows Update, Catalogue Microsoft, pilotes manquants,
    /// vérification carte graphique et carte mère), dans la boîte à outils.
    /// </summary>
    public class DriversModule : ModuleView
    {
        readonly Engine _engine = new Engine();
        readonly ScrollPage _page = new ScrollPage();
        readonly Label _status = Ui.Label("Prêt", Theme.H2);
        readonly Label _detail = Ui.Muted("Clique sur « Analyser » pour chercher les pilotes à installer ou à mettre à jour.");
        readonly ProgressBar _busyBar = new ProgressBar { Style = ProgressBarStyle.Marquee, Height = 4, Visible = false, MarqueeAnimationSpeed = 30 };
        readonly RButton _analyse = new RButton("Analyser", true);
        readonly RButton _install = new RButton("Installer la sélection");
        readonly DataGridView _grid = Ui.Grid("Clique sur « Analyser » pour chercher les pilotes.");
        readonly VStack _checks = new VStack { BackColor = Theme.Bg };
        readonly LogBox _log = Ui.Console();
        List<DriverUpdateItem> _updates = new List<DriverUpdateItem>();
        List<InstalledDriver> _installed = new List<InstalledDriver>();
        readonly RButton _showIgnored = new RButton("Réafficher les ignorés");
        readonly DataGridView _installedGrid = Ui.Grid("Se remplit après l'analyse.");
        readonly TextBox _filter = Ui.Input();
        readonly RButton _versions = new RButton("Voir les autres versions");
        readonly DataGridView _historyGrid = Ui.Grid("Aucune installation pour l'instant.");
        readonly DataGridView _backupGrid = Ui.Grid("Aucune sauvegarde pour l'instant.");
        readonly Label _backupInfo = Ui.Muted("");

        public override string Title => "Pilotes";
        public override bool WorksInWinPE => false;

        /// <summary>Raccourci vers l'écran « Périphérique disparu » : un bouton par panne courante.</summary>
        internal static Card DeviceShortcuts()
        {
            var c = new Card("Un périphérique a disparu ?",
                "Plus de son, plus de Wi-Fi, Bluetooth absent après une mise à jour (de Windows ou de Rsolve) : diagnostic et réparation en un clic, avec retour au pilote d'avant si besoin.");
            var row = Ui.Row();
            foreach (var k in new[] { RsolvePilotes.Services.DeviceKind.Son, RsolvePilotes.Services.DeviceKind.Reseau, RsolvePilotes.Services.DeviceKind.Bluetooth,
                                      RsolvePilotes.Services.DeviceKind.Affichage, RsolvePilotes.Services.DeviceKind.Camera, RsolvePilotes.Services.DeviceKind.Tout })
            {
                var kind = k;
                var b = new RButton(kind == RsolvePilotes.Services.DeviceKind.Son ? "Plus de son" : RsolvePilotes.Services.DeviceRules.Label(kind), kind == RsolvePilotes.Services.DeviceKind.Son);
                b.Click += (s, e) => DeviceRepairModule.Request(kind);
                row.Controls.Add(b);
            }
            c.Controls.Add(row);
            return c;
        }

        public DriversModule()
        {
            Controls.Add(_page);
            _page.Add(Ui.Label("Pilotes", Theme.H1));
            _page.Add(Ui.Muted("Pilotes officiels signés par Microsoft (Windows Update et Catalogue Microsoft), pilotes manquants, carte graphique et carte mère. "
                               + "Avant chaque installation : point de restauration et sauvegarde des pilotes remplacés."));

            var head = new Card();
            head.Controls.Add(_status);
            head.Controls.Add(_detail);
            head.Controls.Add(_busyBar);
            head.Controls.Add(Ui.Row(_analyse, _install, _showIgnored));
            _page.Add(head);
            _page.Add(DeviceShortcuts());

            var list = new Card("Mises à jour et pilotes manquants", "Coche ce que tu veux installer. Les lignes orange ne sont pas clairement plus récentes que l'installé : décochées par défaut.");
            _grid.ReadOnly = false;
            var check = new DataGridViewCheckBoxColumn { HeaderText = "", Width = 30, FillWeight = 20 };
            _grid.Columns.Add(check);
            _grid.Columns.Add("dev", "Périphérique");
            _grid.Columns.Add("src", "Source");
            _grid.Columns.Add("ver", "Versions");
            _grid.Columns.Add("state", "État");
            _grid.Columns[1].FillWeight = 200;
            _grid.Columns[2].FillWeight = 90;
            _grid.Columns[3].FillWeight = 170;
            _grid.Columns[4].FillWeight = 150;
            for (int i = 1; i < _grid.Columns.Count; i++) _grid.Columns[i].ReadOnly = true;
            _grid.CurrentCellDirtyStateChanged += (s, e) => { if (_grid.IsCurrentCellDirty) _grid.CommitEdit(DataGridViewDataErrorContexts.Commit); };
            _grid.CellValueChanged += (s, e) =>
            {
                if (e.RowIndex >= 0 && e.ColumnIndex == 0 && _grid.Rows[e.RowIndex].Tag is DriverUpdateItem u)
                    u.IsSelected = (bool)(_grid.Rows[e.RowIndex].Cells[0].Value ?? false);
            };
            list.Controls.Add(_grid);
            _page.Add(list);

            var hw = new Card("Carte graphique, chipset et carte mère");
            _checks.Controls.Add(Ui.Muted("Se remplit après l'analyse : version installée, dernière version et lien direct vers le fabricant."));
            hw.Controls.Add(_checks);
            _page.Add(hw);

            // ----- Revenir à une version précédente -----
            var rollback = new Card("Revenir à une version précédente",
                "Pilote récent qui pose problème (écran bleu, Wi-Fi qui décroche, son qui saute) ? Choisis le périphérique et installe une version plus ancienne du Catalogue Microsoft. La liste se remplit après l'analyse.");
            _filter.Width = 260;
            _filter.TextChanged += (s, e) => FillInstalled();
            rollback.Controls.Add(Ui.Row(Ui.Label("Filtrer", Theme.Body, Theme.Muted), _filter, _versions));
            _installedGrid.Columns.Add("dev", "Périphérique");
            _installedGrid.Columns.Add("ver", "Version installée");
            _installedGrid.Columns.Add("date", "Date");
            _installedGrid.Columns.Add("prov", "Éditeur");
            _installedGrid.Columns[0].FillWeight = 220;
            _installedGrid.CellDoubleClick += async (s, e) => { if (e.RowIndex >= 0) await ShowVersionsAsync(); };
            _versions.Click += async (s, e) => await ShowVersionsAsync();
            _versions.Enabled = false;
            _installedGrid.SelectionChanged += (s, e) => _versions.Enabled = SelectedInstalled() != null;
            rollback.Controls.Add(_installedGrid);
            _page.Add(rollback);

            // ----- Sauvegardes de pilotes -----
            var backups = new Card("Sauvegardes de pilotes",
                "Avant une réinstallation de Windows : sauvegarde tous les pilotes du PC sur la clé, puis réinjecte-les après (ou dans WinPE, module Outils WinPE). Les pilotes remplacés par une mise à jour sont aussi sauvegardés ici.");
            var exportAll = new RButton("Sauvegarder tous les pilotes", true);
            var restore = new RButton("Restaurer la sauvegarde choisie");
            var openFolder = new RButton("Ouvrir le dossier");
            exportAll.Click += async (s, e) => await ExportAllAsync();
            restore.Click += async (s, e) => await RestoreBackupAsync();
            openFolder.Click += (s, e) => Runner.Open(BackupService.Root);
            backups.Controls.Add(Ui.Row(exportAll, restore, openFolder));
            backups.Controls.Add(_backupInfo);
            _backupGrid.Columns.Add("name", "Sauvegarde");
            _backupGrid.Columns.Add("date", "Date");
            _backupGrid.Columns.Add("details", "Contenu");
            _backupGrid.Columns[0].FillWeight = 200;
            backups.Controls.Add(_backupGrid);
            _page.Add(backups);

            // ----- Historique -----
            var history = new Card("Historique des installations", "Gardé avec l'appli (sur la clé) : tu retrouves ce qui a été installé sur chaque PC.");
            _historyGrid.Columns.Add("date", "Date");
            _historyGrid.Columns.Add("pc", "PC");
            _historyGrid.Columns.Add("dev", "Périphérique");
            _historyGrid.Columns.Add("ver", "Versions");
            _historyGrid.Columns.Add("res", "Résultat");
            _historyGrid.Columns[2].FillWeight = 200;
            _historyGrid.Columns[3].FillWeight = 160;
            history.Controls.Add(_historyGrid);
            _page.Add(history);

            var log = new Card("Journal");
            log.Controls.Add(_log);
            _page.Add(log);

            _install.Enabled = false;
            _showIgnored.Visible = IgnoreService.Count > 0;
            _showIgnored.Click += async (s, e) =>
            {
                if (!Dialogs.Confirm(FindForm(), "Oublier les " + IgnoreService.Count + " pilote(s) ignoré(s) et relancer l'analyse ?")) return;
                IgnoreService.Clear();
                _showIgnored.Visible = false;
                await AnalyseAsync();
            };

            // Clic droit sur une mise à jour : l'ignorer
            var menu = Ui.Menu();
            var ignoreVersion = new ToolStripMenuItem("Ignorer cette version");
            var ignoreDevice = new ToolStripMenuItem("Ignorer ce périphérique (toutes les versions)");
            menu.Items.Add(ignoreVersion);
            menu.Items.Add(ignoreDevice);
            ignoreVersion.Click += (s, e) => IgnoreSelected(false);
            ignoreDevice.Click += (s, e) => IgnoreSelected(true);
            _grid.CellMouseDown += (s, e) =>
            {
                if (e.Button == MouseButtons.Right && e.RowIndex >= 0)
                {
                    _grid.ClearSelection();
                    _grid.Rows[e.RowIndex].Selected = true;
                }
            };
            _grid.ContextMenuStrip = menu;
            menu.Opening += (s, e) => e.Cancel = !(_grid.SelectedRows.Count > 0 && _grid.SelectedRows[0].Tag is DriverUpdateItem);

            _analyse.Click += async (s, e) => await AnalyseAsync();
            _install.Click += async (s, e) => await InstallAsync();
        }

        public override void OnFirstShow()
        {
            FillHistory();
            FillBackups();
        }

        void IgnoreSelected(bool wholeDevice)
        {
            if (_grid.SelectedRows.Count == 0 || !(_grid.SelectedRows[0].Tag is DriverUpdateItem u)) return;
            IgnoreService.Add(u, wholeDevice);
            _updates.Remove(u);
            if (wholeDevice) _updates.RemoveAll(x => x.IgnoreKey == u.IgnoreKey);
            Log((wholeDevice ? "Périphérique ignoré : " : "Version ignorée : ") + u.DisplayName + (wholeDevice ? "" : " " + u.NewVersion));
            FillGrid();
            _showIgnored.Visible = true;
        }

        InstalledDriver SelectedInstalled()
            => _installedGrid.SelectedRows.Count > 0 ? _installedGrid.SelectedRows[0].Tag as InstalledDriver : null;

        void FillInstalled()
        {
            var f = (_filter.Text ?? "").Trim();
            _installedGrid.Rows.Clear();
            foreach (var d in _installed.Where(d => d.CanListVersions)
                         .Where(d => f.Length == 0 || d.DeviceName.IndexOf(f, StringComparison.OrdinalIgnoreCase) >= 0 || d.Provider.IndexOf(f, StringComparison.OrdinalIgnoreCase) >= 0)
                         .OrderBy(d => d.DeviceName))
            {
                var i = _installedGrid.Rows.Add(d.DeviceName, d.Version, d.DateText, d.Provider);
                _installedGrid.Rows[i].Tag = d;
            }
            Ui.Fill(_installedGrid, 14);
        }

        async Task ShowVersionsAsync()
        {
            var d = SelectedInstalled();
            if (d == null) return;
            bool changed;
            using (var f = new DriverVersionsForm(d, _engine))
            {
                f.ShowDialog(FindForm());
                changed = f.Changed;
            }
            FillHistory();
            if (changed) await AnalyseAsync();
        }

        void FillHistory()
        {
            _historyGrid.Rows.Clear();
            foreach (var h in HistoryService.Load().Take(40))
            {
                var i = _historyGrid.Rows.Add(h.DateText, h.Computer, h.Device, h.VersionLine, h.Result);
                if (!h.Success) _historyGrid.Rows[i].DefaultCellStyle.ForeColor = Theme.Warning;
            }
            Ui.Fill(_historyGrid, 12);
        }

        void FillBackups()
        {
            _backupGrid.Rows.Clear();
            List<BackupEntry> list;
            try { list = BackupService.List(); } catch { list = new List<BackupEntry>(); }
            foreach (var b in list)
            {
                var i = _backupGrid.Rows.Add(b.Name, b.DateText, b.Details);
                _backupGrid.Rows[i].Tag = b;
            }
            _backupInfo.Text = "Dossier : " + BackupService.Root;
            Ui.Fill(_backupGrid, 8);
        }

        async Task ExportAllAsync()
        {
            Status("Sauvegarde de tous les pilotes…", "Export du magasin de pilotes (pilotes tiers uniquement), ça prend une à deux minutes.");
            _busyBar.Visible = true;
            try
            {
                var r = await Task.Run(() => BackupService.ExportAll());
                Status(r.Ok ? "Pilotes sauvegardés" : "Sauvegarde impossible", r.Message);
            }
            catch (Exception ex) { Status("Sauvegarde impossible", ex.Message); }
            finally { _busyBar.Visible = false; FillBackups(); }
        }

        async Task RestoreBackupAsync()
        {
            if (_backupGrid.SelectedRows.Count == 0 || !(_backupGrid.SelectedRows[0].Tag is BackupEntry b)) { Status("Choisis d'abord une sauvegarde dans la liste", ""); return; }
            if (!Dialogs.Confirm(FindForm(), "Installer les " + b.InfCount + " pilote(s) de la sauvegarde « " + b.Name + " » ?\nWindows choisit pour chaque périphérique le meilleur pilote disponible.")) return;
            Status("Restauration des pilotes…", b.Name);
            _busyBar.Visible = true;
            try
            {
                var r = await Task.Run(() => BackupService.Restore(b.Path));
                Status(r.Ok ? "Pilotes restaurés" : "Restauration incomplète", r.Message);
            }
            catch (Exception ex) { Status("Restauration impossible", ex.Message); }
            finally { _busyBar.Visible = false; }
        }

        void Log(string s) => _log.Line(DateTime.Now.ToString("HH:mm:ss") + "  " + s);

        void Status(string t, string d) => Safe(() =>
        {
            _status.Text = t;
            if (!string.IsNullOrEmpty(d)) _detail.Text = d;
            Log(t + (string.IsNullOrEmpty(d) ? "" : " - " + d));
        });

        async Task AnalyseAsync()
        {
            _analyse.Enabled = _install.Enabled = false;
            _busyBar.Visible = true;
            _grid.Rows.Clear();
            Ui.Empty(_checks);
            try
            {
                var r = await Task.Run(() => _engine.Analyse(Status, Log));
                _updates = r.Updates;
                _installed = r.Installed;
                FillGrid();
                FillInstalled();
                _showIgnored.Visible = IgnoreService.Count > 0;
                foreach (var c in r.Checks) _checks.Controls.Add(CheckCard(c));
                var todo = _updates.Count(u => u.IsSelected);
                var gpu = r.Checks.Count(c => c.Status == CheckStatus.Update);
                Status(todo + gpu == 0 ? "Tout est à jour" : (todo + gpu) + " mise(s) à jour trouvée(s)",
                    (todo > 0 ? todo + " installable(s) ici" : "Rien à installer ici") + (gpu > 0 ? " · " + gpu + " sur le site du fabricant" : "")
                    + (r.MissingCount > 0 ? " · " + r.MissingCount + " périphérique(s) sans pilote" : "") + (r.WuError != null ? " · " + r.WuError : ""));
            }
            catch (Exception ex) { Status("L'analyse a échoué", ex.Message); }
            finally
            {
                _busyBar.Visible = false;
                _analyse.Enabled = true;
                _install.Enabled = _updates.Any(u => !u.IsDone);
            }
        }

        void FillGrid()
        {
            _grid.Rows.Clear();
            foreach (var u in _updates)
            {
                var i = _grid.Rows.Add(u.IsSelected, u.DisplayName, u.Source, u.VersionLine, u.Status);
                _grid.Rows[i].Tag = u;
                if (!u.IsSafeForAuto) _grid.Rows[i].DefaultCellStyle.ForeColor = Theme.Warning;
                if (u.IsDone) _grid.Rows[i].DefaultCellStyle.ForeColor = Theme.Success;
            }
            if (_updates.Count == 0) _grid.Rows.Add(false, "Aucune mise à jour proposée", "", "", "");
            Ui.Fill(_grid, 30);
        }

        Card CheckCard(LinkCheckItem c)
        {
            var card = new Card { Padding = new Padding(14, 8, 14, 8) };
            var color = c.Status == CheckStatus.Update || c.Status == CheckStatus.Warning ? Theme.Warning
                : c.Status == CheckStatus.UpToDate ? Theme.Success : c.Status == CheckStatus.Error ? Theme.Danger : Theme.Muted;
            card.Controls.Add(Ui.Muted(c.Category));
            card.Controls.Add(Ui.Label(c.Name, Theme.Bold));
            card.Controls.Add(new Pill(c.StatusText, color, Pill.SoftOf(color)));
            if (!string.IsNullOrEmpty(c.VersionLine)) card.Controls.Add(Ui.Label(c.VersionLine, Theme.Body, Theme.Text, true));
            if (!string.IsNullOrEmpty(c.Note)) card.Controls.Add(Ui.Muted(c.Note));
            var buttons = new List<Control>();
            if (c.HasUrl) { var b = new RButton(c.UrlLabel); var url = c.Url; b.Click += (s, e) => Runner.Open(url); buttons.Add(b); }
            if (c.HasUrl2) { var b = new RButton(c.Url2Label); var url = c.Url2; b.Click += (s, e) => Runner.Open(url); buttons.Add(b); }
            if (buttons.Count > 0) card.Controls.Add(Ui.Row(buttons.ToArray()));
            return card;
        }

        async Task InstallAsync()
        {
            var selected = _updates.Where(u => u.IsSelected && !u.IsDone).ToList();
            if (selected.Count == 0) return;
            var sensitive = selected.Where(u => u.IsSensitive).ToList();
            var risky = selected.Count(u => !u.IsSafeForAuto && !u.IsSensitive);
            var question = "Installer " + selected.Count + " pilote(s) ?\nUn point de restauration et une sauvegarde des pilotes actuels sont faits avant. "
                           + "Après chaque installation, le périphérique est contrôlé : s'il ne marche plus, le pilote d'avant est remis tout seul."
                           + (risky > 0 ? "\n\nAttention : " + risky + " ne sont pas clairement plus récents que l'installé." : "");
            if (sensitive.Count > 0)
            {
                // Pilotes à risque cochés à la main : on dit pourquoi, et il faut le confirmer en plus
                question += "\n\nÀ RISQUE, cochés par toi :\n• " + string.Join("\n• ", sensitive.Select(u => u.DisplayName + " : " + u.Status));
                if (!Dialogs.Confirm(FindForm(), question, true)) return;
            }
            else if (!Dialogs.Confirm(FindForm(), question)) return;

            _analyse.Enabled = _install.Enabled = false;
            _busyBar.Visible = true;
            bool reboot = false;
            try
            {
                await Task.Run(() => _engine.PrepareSafety(selected, Status, Log, out _));
                int i = 0, ok = 0;
                foreach (var u in selected)
                {
                    i++;
                    Status("Installation " + i + "/" + selected.Count, u.DisplayName);
                    var item = u;
                    var outcome = await Task.Run(() => _engine.Install(item, st => Safe(() => { item.Status = st; FillGrid(); })));
                    u.Status = outcome.Message;
                    if (outcome.Success) { ok++; u.IsDone = true; u.IsSelected = false; }
                    if (outcome.RebootRequired) reboot = true;
                    Log(u.DisplayName + " : " + outcome.Message);
                    FillGrid();
                }
                Status("Installation terminée", ok + "/" + selected.Count + " installé(s)" + (reboot ? " · redémarrage nécessaire" : ""));
                if (ok > 0)
                    Rsolve.Core.InterventionLog.Add("Pilotes", ok == selected.Count ? Rsolve.Disks.HealthLevel.Good : Rsolve.Disks.HealthLevel.Caution,
                        ok + " pilote(s) mis à jour : " + string.Join(", ", selected.Where(u => u.IsDone).Select(u => u.DisplayName)) + (reboot ? " (redémarrage nécessaire)." : "."));
                FillHistory();
                FillBackups();
            }
            catch (Exception ex) { Status("Erreur pendant l'installation", ex.Message); }
            finally
            {
                _busyBar.Visible = false;
                _analyse.Enabled = true;
                _install.Enabled = _updates.Any(u => !u.IsDone);
            }
        }
    }
}
