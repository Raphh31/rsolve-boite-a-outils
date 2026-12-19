using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;
using Rsolve.Core;
using Rsolve.Disks;
using Rsolve.UI;

namespace Rsolve.Modules
{
    /// <summary>
    /// Bilan express : tour complet du PC en un clic (vert / orange / rouge), fiche du PC avec ses passages
    /// précédents, et rapport d'intervention pour le client.
    /// </summary>
    public class SummaryModule : ModuleView
    {
        readonly ScrollPage _page = new ScrollPage();
        readonly VStack _results = new VStack { BackColor = Theme.Bg };
        readonly Label _headline = Ui.Label("", Theme.H2);
        readonly RButton _run = new RButton("Lancer le bilan", true);
        readonly RButton _export = new RButton("Créer le rapport d'intervention");
        readonly TextBox _client = Ui.Input();
        readonly TextBox _notes = new TextBox { Multiline = true, Height = 110, BackColor = Theme.Surface2, ForeColor = Theme.Text, BorderStyle = BorderStyle.FixedSingle, Font = Theme.Body, ScrollBars = ScrollBars.Vertical };
        readonly VStack _session = new VStack { BackColor = Theme.Surface };
        readonly Label _pcLabel = Ui.Label("Lecture du numéro de série…", Theme.Bold);
        readonly VStack _history = new VStack { BackColor = Theme.Surface };
        readonly Label _protection = Ui.Label("", Theme.Small, Theme.Muted, true);
        List<Check> _checks = new List<Check>();

        public override string Title => "Bilan";

        public SummaryModule()
        {
            Controls.Add(_page);
            _page.Add(Ui.Label("Bilan express", Theme.H1));
            _page.Add(Ui.Muted("Le tour complet du PC en une minute : disques, espace libre, Windows, sécurité, mises à jour, plantages. Le point de départ de chaque dépannage."));
            _page.Add(Ui.Row(_run));

            var pc = new Card("Ce PC", "Retrouvé par son numéro de série : les passages précédents et le nom du client reviennent tout seuls, même si Windows a été réinstallé.");
            pc.Controls.Add(_pcLabel);
            _client.Width = 320;
            pc.Controls.Add(Ui.Row(Ui.Label("Client :", Theme.Body, Theme.Muted), _client));
            pc.Controls.Add(_history);
            pc.Controls.Add(_protection);
            _page.Add(pc);

            _page.Add(_headline);
            _page.Add(_results);

            var session = new Card("Tests et opérations de la séance",
                "Rempli tout seul au fil de l'intervention (tests de surface, de vitesse, de chauffe, benchmark, pilotes, nettoyage, réparations, sauvegarde, scénarios) et repris dans le rapport.");
            session.Controls.Add(_session);
            _page.Add(session);
            InterventionLog.Changed += () => Safe(RefreshSession);
            RefreshSession();

            var report = new Card("Rapport d'intervention",
                "Un compte rendu propre à donner au client : état du PC, ce qui a été fait et ce qui s'est amélioré, tes conseils. Rangé dans la fiche du PC sur ta clé.");
            report.Controls.Add(Ui.Label("Ce qui a été fait et conseils (une ligne par point) :", Theme.Body, Theme.Muted));
            report.Controls.Add(_notes);
            report.Controls.Add(Ui.Row(_export));
            _page.Add(report);

            _client.TextChanged += (s, e) => Session.Client = _client.Text;
            _notes.TextChanged += (s, e) => Session.Notes = _notes.Text;
            Session.Changed += () => Safe(SyncFromSession);

            _run.Click += async (s, e) => await RunAsync();
            _export.Click += (s, e) => Export();
        }

        public override async void OnFirstShow()
        {
            await LoadPcAsync();
            await RunAsync();
        }

        void SyncFromSession()
        {
            if (_client.Text != Session.Client) _client.Text = Session.Client;
            if (_notes.Text != Session.Notes) _notes.Text = Session.Notes;
        }

        async Task LoadPcAsync()
        {
            var (pc, history, client, protection) = await Task.Run(() =>
            {
                var p = ClientFiles.Current;
                return (p, ClientFiles.History(p), Session.Client, ClientFiles.CheckProtection());
            });
            _pcLabel.Text = pc.Label;
            if (_client.Text.Length == 0 && client.Length > 0) _client.Text = client;
            ShowHistory(pc, history);
            _protection.Text = ClientFiles.Advice(protection);
            _protection.ForeColor = protection.Encrypted == true || !protection.Removable ? Theme.Muted : Theme.Warning;
        }

        void ShowHistory(PcIdentity pc, List<ClientRules.Visit> history)
        {
            _history.Controls.Clear();
            if (history.Count == 0)
            {
                _history.Controls.Add(Ui.Muted("Premier passage sur ce PC."));
                return;
            }
            _history.Controls.Add(Ui.Label(history.Count == 1 ? "Déjà venu une fois :" : "Déjà venu " + history.Count + " fois :", Theme.Body, Theme.Muted));
            foreach (var v in history.Take(5))
            {
                var row = Ui.Row(new Pill(v.When.ToString("dd/MM/yyyy"), Theme.Accent, Pill.SoftOf(Theme.Accent)),
                    Ui.Label((v.Client.Length > 0 ? v.Client + " · " : "") + v.Summary, Theme.Body, Theme.Text, true));
                var path = ClientFiles.ReportPath(pc, v);
                if (path != null && System.IO.File.Exists(path))
                {
                    var open = new RButton("Rapport");
                    open.Click += (s, e) => Runner.Open(path);
                    row.Controls.Add(open);
                }
                _history.Controls.Add(row);
            }
        }

        async Task RunAsync()
        {
            _run.Enabled = false;
            _headline.Text = "Bilan en cours…";
            _headline.ForeColor = Theme.Muted;
            _results.Controls.Clear();
            string pcLine = "";
            _checks = await Task.Run(() => PcChecks.All(out pcLine));
            Session.SetChecks(_checks, pcLine);
            ShowResults(pcLine);
            _run.Enabled = true;
        }

        void RefreshSession()
        {
            _session.SuspendLayout();
            _session.Controls.Clear();
            var items = InterventionLog.All();
            if (items.Count == 0) _session.Controls.Add(Ui.Muted("Rien pour l'instant."));
            foreach (var e in items)
            {
                var color = Ui.LevelColor(e.Level);
                var row = Ui.Row(new Pill(e.Time.ToString("HH:mm"), color, Pill.SoftOf(color)), Ui.Label(e.Area, Theme.Bold));
                _session.Controls.Add(row);
                _session.Controls.Add(Ui.Label(e.Text, Theme.Body, Theme.Text, true));
            }
            _session.ResumeLayout();
        }

        void ShowResults(string pcLine)
        {
            _results.Controls.Clear();
            var bad = _checks.Count(c => c.Level == HealthLevel.Bad);
            var caution = _checks.Count(c => c.Level == HealthLevel.Caution);
            _headline.Text = Check.Headline(_checks);
            _headline.ForeColor = bad > 0 ? Theme.Danger : caution > 0 ? Theme.Warning : Theme.Success;
            _results.Controls.Add(Ui.Muted(pcLine));
            foreach (var c in _checks.OrderByDescending(x => Check.Severity(x.Level)))
            {
                var color = Ui.LevelColor(c.Level);
                var card = new Card { Padding = new Padding(14, 8, 14, 8), Margin = new Padding(0, 0, 0, 6) };
                card.Controls.Add(Ui.Row(new Pill(Check.LabelOf(c.Level), color, Pill.SoftOf(color)), Ui.Label(c.Area, Theme.Bold)));
                card.Controls.Add(Ui.Label(c.Text, Theme.Body, Theme.Text, true));
                if (!string.IsNullOrEmpty(c.Advice)) card.Controls.Add(Ui.Muted("→ " + c.Advice));
                _results.Controls.Add(card);
            }
        }

        async void Export()
        {
            _export.Enabled = false;
            try
            {
                var file = await Task.Run(() => InterventionReport.Save());
                Runner.Open(file);
                await LoadPcAsync();
            }
            catch (Exception ex)
            {
                DarkMessageBox.Show(FindForm(), "Rapport impossible : " + ex.Message, "Rsolve", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
            finally { _export.Enabled = true; }
        }
    }
}
