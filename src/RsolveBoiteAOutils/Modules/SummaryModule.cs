using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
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
        readonly FillBar _progress = new FillBar { Height = 6, Margin = new Padding(0, 4, 0, 8), Visible = false };
        readonly RButton _run = new RButton("Lancer le bilan", true);
        readonly RButton _copy = new RButton("Copier le résumé");
        readonly RButton _export = new RButton("Créer le rapport d'intervention", true);
        readonly CheckBox _pdf = Ui.Check("Aussi en PDF (à envoyer par mail)");
        readonly RButton _tech = new RButton("Tes coordonnées…");
        readonly TextBox _client = Ui.Input("Nom du client");
        readonly TextBox _notes = Ui.Notes();
        readonly VStack _session = new VStack { BackColor = Theme.Surface };
        readonly Label _pcLabel = Ui.Label("Lecture du numéro de série…", Theme.Bold);
        readonly VStack _history = new VStack { BackColor = Theme.Surface };
        readonly Label _protection = Ui.Label("", Theme.Small, Theme.Muted, true);
        readonly Card _resumed = new Card("Intervention reprise") { Visible = false };
        readonly Label _resumedText = Ui.Label("", Theme.Body, Theme.Text, true);
        readonly RButton _newSession = new RButton("Nouvelle intervention");
        List<Check> _checks = new List<Check>();

        public override string Title => "Bilan";

        public SummaryModule()
        {
            Controls.Add(_page);
            _page.Add(Ui.Label("Bilan express", Theme.H1));
            _page.Add(Ui.Muted("Le tour complet du PC en une minute : disques, espace libre, Windows, sécurité, mises à jour, plantages. Le point de départ de chaque dépannage."));

            _resumed.Controls.Add(_resumedText);
            _resumed.Controls.Add(Ui.Row(_newSession));
            _page.Add(_resumed);

            _page.Add(Ui.Row(_run, _copy));

            var pc = new Card("Ce PC", "Retrouvé par son numéro de série : les passages précédents et le nom du client reviennent tout seuls, même si Windows a été réinstallé.");
            pc.Controls.Add(_pcLabel);
            _client.Width = 320;
            pc.Controls.Add(Ui.Row(Ui.Label("Client :", Theme.Body, Theme.Muted), _client));
            pc.Controls.Add(_history);
            pc.Controls.Add(_protection);
            _page.Add(pc);

            _page.Add(_headline);
            _page.Add(_progress);
            _page.Add(_results);

            var session = new Card("Tests et opérations de la séance",
                "Rempli tout seul au fil de l'intervention (tests, pilotes, nettoyage, réparations, sauvegarde, scénarios) et repris dans le rapport.");
            session.Controls.Add(_session);
            _page.Add(session);
            InterventionLog.Changed += OnLogChanged;
            RefreshSession();

            var report = new Card("Rapport d'intervention",
                "Un compte rendu propre à donner au client : état du PC, ce qui a été fait et ce qui s'est amélioré, tes conseils. Rangé dans la fiche du PC sur ta clé.");
            report.Controls.Add(Ui.Label("Ce qui a été fait et conseils (une ligne par point) :", Theme.Body, Theme.Muted));
            report.Controls.Add(_notes);
            _pdf.Checked = ReportSettings.Pdf;
            _pdf.Visible = !Env.IsWinPE;
            report.Controls.Add(Ui.Row(_export, _pdf, _tech));
            _page.Add(report);

            _client.TextChanged += (s, e) => Session.Client = _client.Text;
            _notes.TextChanged += (s, e) => Session.Notes = _notes.Text;
            Session.Changed += OnSessionChanged;
            Disposed += (s, e) => { InterventionLog.Changed -= OnLogChanged; Session.Changed -= OnSessionChanged; };

            _run.Click += async (s, e) => await RunAsync();
            _copy.Click += (s, e) => CopySummary();
            _copy.Enabled = false;
            _export.Click += (s, e) => Export();
            _pdf.CheckedChanged += (s, e) => ReportSettings.Pdf = _pdf.Checked;
            _tech.Click += (s, e) => ReportSettings.Edit(FindForm());
            _newSession.Click += async (s, e) =>
            {
                if (!Dialogs.Confirm(FindForm(), "Commencer une nouvelle intervention ?\n\nLes notes et les opérations de la précédente sont effacées de l'écran (les rapports déjà créés restent dans la fiche du PC).")) return;
                Session.Reset(keepClient: true);
                _resumed.Visible = false;
                await RunAsync();
            };
        }

        void OnLogChanged() => Safe(RefreshSession);
        void OnSessionChanged() => Safe(SyncFromSession);

        public override async void OnFirstShow()
        {
            var resumed = await Task.Run(() => Session.TryResume());
            if (resumed)
            {
                _resumedText.Text = "Commencée le " + Session.Started.ToString("dd/MM 'à' HH:mm") + ", enregistrée pour la dernière fois à " + Session.ResumedFrom.Value.ToString("HH:mm")
                                    + " : tes notes, les opérations faites et l'état du PC à ton arrivée sont toujours là.";
                _resumed.Visible = true;
                SyncFromSession();
            }
            await LoadPcAsync();
            await RunAsync();
        }

        void SyncFromSession()
        {
            if (_client.Text != Session.Client) _client.Text = Session.Client;
            // Une zone de texte de Windows écrit ses retours à la ligne en deux caractères
            if (_notes.Text.Replace("\r", "") != Session.Notes.Replace("\r", "")) _notes.Text = Session.Notes.Replace("\r", "").Replace("\n", Environment.NewLine);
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
            _protection.ForeColor = (protection.Encrypted == true || !protection.Removable) && !Env.DataIsVolatile && ClientFiles.MissingBaseDir == null ? Theme.Muted : Theme.Warning;
        }

        void ShowHistory(PcIdentity pc, List<ClientRules.Visit> history)
        {
            Ui.Empty(_history);
            if (history.Count == 0)
            {
                _history.Controls.Add(Ui.Muted("Premier passage sur ce PC."));
                return;
            }
            _history.Controls.Add(Ui.Label(history.Count == 1 ? "Déjà venu une fois :" : "Déjà venu " + history.Count + " fois :", Theme.Body, Theme.Muted));
            foreach (var v in history.Take(5))
            {
                var row = Ui.Row(new Pill(v.When.ToString("dd/MM/yyyy"), Theme.Accent, Pill.SoftOf(Theme.Accent)));
                var path = ClientFiles.ReportPath(pc, v);
                if (path != null && System.IO.File.Exists(path))
                {
                    var open = new RButton("Rapport");
                    open.Click += (s, e) => Runner.Open(path);
                    row.Controls.Add(open);
                }
                row.Controls.Add(Ui.Label((v.Client.Length > 0 ? v.Client + " · " : "") + v.Summary, Theme.Body, Theme.Text, true));
                _history.Controls.Add(row);
            }
        }

        async Task RunAsync()
        {
            _run.Enabled = _copy.Enabled = false;
            _headline.Text = "Bilan en cours…";
            _headline.ForeColor = Theme.Muted;
            _progress.Set(0.03, Theme.Accent);
            _progress.Visible = true;
            Ui.Empty(_results);
            try
            {
                string pcLine = "";
                _checks = await Task.Run(() => PcChecks.All(out pcLine, (done, total, soFar) => Safe(() =>
                {
                    if (!_progress.Visible) return;
                    _progress.Set((double)done / total, Theme.Accent);
                    var bad = soFar.Count(c => Check.Severity(c.Level) >= 2);
                    _headline.Text = "Bilan en cours… " + done + " / " + total + (bad > 0 ? " · déjà " + bad + " point(s) à regarder" : "");
                })));
                Session.SetChecks(_checks, pcLine);
                _progress.Visible = false;
                ShowResults(pcLine);
                _copy.Enabled = true;
            }
            catch (Exception ex)
            {
                _progress.Visible = false;
                _headline.Text = "Bilan interrompu : " + ex.GetBaseException().Message;
                _headline.ForeColor = Theme.Danger;
            }
            finally { _run.Enabled = true; }
        }

        void RefreshSession()
        {
            Ui.Empty(_session);
            _session.SuspendLayout();
            var items = InterventionLog.All();
            if (items.Count == 0) _session.Controls.Add(Ui.Muted("Rien pour l'instant."));
            foreach (var e in items)
            {
                var color = Ui.LevelColor(e.Level);
                var row = Ui.Row(new Pill(e.Time.Date == DateTime.Today ? e.Time.ToString("HH:mm") : e.Time.ToString("dd/MM HH:mm"), color, Pill.SoftOf(color)), Ui.Label(e.Area, Theme.Bold));
                _session.Controls.Add(row);
                _session.Controls.Add(Ui.Label(e.Text, Theme.Body, Theme.Text, true));
            }
            _session.ResumeLayout(true);
        }

        void ShowResults(string pcLine)
        {
            Ui.Empty(_results);
            _results.SuspendLayout();
            var bad = _checks.Count(c => c.Level == HealthLevel.Bad);
            var caution = _checks.Count(c => c.Level == HealthLevel.Caution);
            _headline.Text = Check.Headline(_checks);
            _headline.ForeColor = bad > 0 ? Theme.Danger : caution > 0 ? Theme.Warning : Theme.Success;
            _results.Controls.Add(Ui.Muted(pcLine));
            foreach (var c in _checks.Where(x => Check.Severity(x.Level) > 0).OrderByDescending(x => Check.Severity(x.Level)))
                _results.Controls.Add(Finding(c));

            // Ce qui va bien tient dans une seule carte : l'œil va directement aux problèmes
            var fine = _checks.Where(x => Check.Severity(x.Level) == 0).ToList();
            if (fine.Count > 0)
            {
                var card = new Card { Padding = new Padding(14, 8, 14, 8), Margin = new Padding(0, 0, 0, 10) };
                card.Controls.Add(Ui.Row(new Pill(fine.Count + " OK", Theme.Success, Pill.SoftOf(Theme.Success)), Ui.Label("Rien à signaler", Theme.Bold)));
                card.Controls.Add(Ui.KeyValues(fine.Select(c => new KeyValuePair<string, string>(c.Area, c.Text)), 190));
                _results.Controls.Add(card);
            }
            _results.ResumeLayout(true);
        }

        static Card Finding(Check c)
        {
            var color = Ui.LevelColor(c.Level);
            var card = new Card { Padding = new Padding(14, 8, 14, 8), Margin = new Padding(0, 0, 0, 6) };
            card.Controls.Add(Ui.Row(new Pill(Check.LabelOf(c.Level), color, Pill.SoftOf(color)), Ui.Label(c.Area, Theme.Bold)));
            card.Controls.Add(Ui.Label(c.Text, Theme.Body, Theme.Text, true));
            if (!string.IsNullOrEmpty(c.Advice)) card.Controls.Add(Ui.Muted("→ " + c.Advice));
            if (Check.FixFor(c, Env.IsWinPE) is var fix && fix.HasValue)
            {
                var (label, module, target) = fix.Value;
                var b = new RButton(label);
                b.Click += (s, e) => { if (module.StartsWith("ms-settings:")) Runner.Open(module); else MainForm.Current?.Open(module, target); };
                card.Controls.Add(Ui.Row(b));
            }
            return card;
        }

        /// <summary>Résumé en texte simple, à coller dans un ticket, un mail ou un SMS.</summary>
        void CopySummary()
        {
            var sb = new StringBuilder();
            sb.AppendLine("Bilan du " + (Session.LastCheckTime ?? DateTime.Now).ToString("dd/MM/yyyy HH:mm") + (Session.Client.Length > 0 ? " · " + Session.Client : ""));
            sb.AppendLine(Session.PcLine);
            if (ClientFiles.Current.Serial.Length > 0) sb.AppendLine("N° de série : " + ClientFiles.Current.Serial);
            sb.AppendLine().AppendLine(Check.Headline(_checks));
            foreach (var c in _checks.OrderByDescending(x => Check.Severity(x.Level)))
                sb.AppendLine("[" + Check.LabelOf(c.Level) + "] " + c.Area + " : " + c.Text);
            var done = InterventionLog.All();
            if (done.Count > 0)
            {
                sb.AppendLine().AppendLine("Opérations :");
                foreach (var e in done) sb.AppendLine("- " + e.Time.ToString("HH:mm") + " " + e.Area + " : " + e.Text);
            }
            if (Session.Notes.Trim().Length > 0) sb.AppendLine().AppendLine("Notes :").AppendLine(Session.Notes.Trim());
            try { Clipboard.SetText(sb.ToString()); _copy.Text = "Copié !"; } catch { _copy.Text = "Copie impossible"; }
            var t = new Timer { Interval = 1800 };
            t.Tick += (s, e) => { t.Dispose(); if (!IsDisposed) _copy.Text = "Copier le résumé"; };
            t.Start();
        }

        async void Export()
        {
            _export.Enabled = false;
            try
            {
                var file = await Task.Run(() => InterventionReport.Save());
                if (_pdf.Checked && !Env.IsWinPE)
                {
                    _export.Text = "Création du PDF…";
                    var pdf = await Task.Run(() => ReportSettings.ToPdf(file));
                    if (pdf != null) file = pdf;
                    else DarkMessageBox.Show(FindForm(), "PDF impossible (il faut Microsoft Edge ou Chrome) : le rapport s'ouvre en page web, « Imprimer » > « Enregistrer en PDF » marche aussi.", "Rsolve");
                }
                Runner.Open(file);
                await LoadPcAsync();
            }
            catch (Exception ex)
            {
                DarkMessageBox.Show(FindForm(), "Rapport impossible : " + ex.Message, "Rsolve", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
            finally { _export.Text = "Créer le rapport d'intervention"; _export.Enabled = true; }
        }
    }
}
