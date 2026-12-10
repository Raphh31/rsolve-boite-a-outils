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
        readonly DataGridView _grid = Ui.Grid();
        readonly VStack _checks = new VStack { BackColor = Theme.Bg };
        readonly TextBox _log = Ui.Console();
        List<DriverUpdateItem> _updates = new List<DriverUpdateItem>();

        public override string Title => "Pilotes";
        public override bool WorksInWinPE => false;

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
            head.Controls.Add(Ui.Row(_analyse, _install));
            _page.Add(head);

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
            hw.Controls.Add(_checks);
            _page.Add(hw);

            var log = new Card("Journal");
            log.Controls.Add(_log);
            _page.Add(log);

            _install.Enabled = false;
            _analyse.Click += async (s, e) => await AnalyseAsync();
            _install.Click += async (s, e) => await InstallAsync();
        }

        void Log(string s) => Safe(() => _log.AppendText(DateTime.Now.ToString("HH:mm:ss") + "  " + s + Environment.NewLine));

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
            _checks.Controls.Clear();
            try
            {
                var r = await Task.Run(() => _engine.Analyse(Status, Log));
                _updates = r.Updates;
                FillGrid();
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
            var risky = selected.Count(u => !u.IsSafeForAuto);
            if (!Dialogs.Confirm(FindForm(), "Installer " + selected.Count + " pilote(s) ?\nUn point de restauration et une sauvegarde des pilotes actuels sont faits avant."
                                            + (risky > 0 ? "\n\nAttention : " + risky + " ne sont pas clairement plus récents que l'installé." : ""))) return;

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
