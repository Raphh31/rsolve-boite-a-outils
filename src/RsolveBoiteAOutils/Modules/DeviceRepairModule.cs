using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;
using Rsolve.Core;
using Rsolve.Disks;
using Rsolve.UI;
using RsolvePilotes.Services;

namespace Rsolve.Modules
{
    /// <summary>
    /// Périphérique disparu ou en panne (plus de son, plus de Wi-Fi, Bluetooth absent…) : diagnostic en clair
    /// puis réparation dans l'ordre d'un technicien, avec retour au pilote d'avant si besoin.
    /// </summary>
    public class DeviceRepairModule : ModuleView
    {
        public const string ModuleTitle = "Périphérique disparu";

        static DeviceRepairModule _instance;
        static DeviceKind? _pending;

        /// <summary>Ouvre l'écran sur une famille (depuis les modules Pilotes, Réparations, Bilan).</summary>
        public static void Request(DeviceKind kind)
        {
            _pending = kind;
            if (_instance != null) _instance.Choose(kind);
            MainForm.Current?.Open(ModuleTitle);
        }

        static readonly DeviceKind[] Kinds = { DeviceKind.Son, DeviceKind.Reseau, DeviceKind.Bluetooth, DeviceKind.Affichage, DeviceKind.Camera, DeviceKind.Saisie, DeviceKind.Tout };

        readonly ScrollPage _page = new ScrollPage();
        readonly Dictionary<DeviceKind, RButton> _choices = new Dictionary<DeviceKind, RButton>();
        readonly Label _headline = Ui.Label("", Theme.H2);
        readonly VStack _findings = new VStack { BackColor = Theme.Surface };
        readonly VStack _devices = new VStack { BackColor = Theme.Surface };
        readonly CheckBox _enable = Ui.Check("Réactiver les périphériques désactivés", true);
        readonly CheckBox _online = Ui.Check("Chercher un pilote sur internet s'il n'y en a aucun sur le PC", true);
        readonly CheckBox _rollback = Ui.Check("Remettre le pilote d'avant si ça ne suffit pas", true);
        readonly RButton _repair = new RButton("Réparer", true);
        readonly RButton _refresh = new RButton("Actualiser");
        readonly RButton _devmgmt = new RButton("Gestionnaire de périphériques");
        readonly TextBox _console = Ui.Console();
        readonly Card _more;
        DeviceKind _kind = DeviceKind.Son;
        bool _busy;

        public override string Title => ModuleTitle;
        public override bool WorksInWinPE => false;

        public DeviceRepairModule()
        {
            _instance = this;
            Controls.Add(_page);
            _page.Add(Ui.Label("Périphérique disparu ou en panne", Theme.H1));
            _page.Add(Ui.Muted("Plus de son, plus de Wi-Fi, Bluetooth absent après une mise à jour ? Choisis ce qui ne marche plus : l'outil cherche le matériel, "
                               + "explique ce qui cloche, puis répare dans l'ordre (services, réactivation, nouvelle détection, réinstallation, pilote manquant, pilote d'avant). "
                               + "Un point de restauration est créé avant."));

            var row = Ui.Row();
            foreach (var k in Kinds)
            {
                var kind = k;
                var b = new RButton(DeviceRules.Label(kind));
                b.Click += (s, e) => Choose(kind);
                _choices[kind] = b;
                row.Controls.Add(b);
            }
            _page.Add(row);

            var diag = new Card("Diagnostic");
            diag.Controls.Add(_headline);
            diag.Controls.Add(_findings);
            diag.Controls.Add(Ui.Label("Matériel concerné", Theme.Bold));
            diag.Controls.Add(_devices);
            _page.Add(diag);

            var act = new Card("Réparation", "Rien n'est supprimé : les pilotes restent sur le PC, et la réparation s'arrête dès que ça remarche.");
            act.Controls.Add(_enable);
            act.Controls.Add(_online);
            act.Controls.Add(_rollback);
            act.Controls.Add(Ui.Row(_repair, _refresh, _devmgmt));
            act.Controls.Add(_console);
            _page.Add(act);

            _more = new Card("Si ça ne suffit pas",
                "1. Redémarre le PC (une partie des pilotes ne se recharge qu'au démarrage).\n"
                + "2. Windows Update > Options avancées > Mises à jour facultatives > Mises à jour de pilotes : le pilote du fabricant y est souvent.\n"
                + "3. Site d'assistance du fabricant du PC, avec le modèle exact (module Système) : pack audio, Intel Smart Sound, Wi-Fi.\n"
                + "4. Matériel absent même dans le Gestionnaire de périphériques : vérifier qu'il n'est pas désactivé dans le BIOS (ou mode avion matériel pour le Wi-Fi).");
            _more.Visible = false;
            _page.Add(_more);

            _repair.Click += async (s, e) => await RepairAsync();
            _refresh.Click += async (s, e) => await DiagnoseAsync();
            _devmgmt.Click += (s, e) => Runner.Open(Runner.Sys("devmgmt.msc"));
        }

        public override void OnFirstShow()
        {
            Choose(_pending ?? DeviceKind.Son);
        }

        void Choose(DeviceKind kind)
        {
            _pending = null;
            _kind = kind;
            foreach (var kv in _choices) kv.Value.Primary = kv.Key == kind;
            _console.Clear();
            _more.Visible = false;
            _ = DiagnoseAsync();
        }

        void Log(string s) => Safe(() => _console.AppendText(s + Environment.NewLine));

        async Task DiagnoseAsync()
        {
            if (_busy) return;
            _busy = true;
            SetButtons(false);
            _headline.Text = "Recherche du matériel…";
            _headline.ForeColor = Theme.Muted;
            _findings.Controls.Clear();
            _devices.Controls.Clear();
            var kind = _kind;
            try
            {
                var dg = await Task.Run(() => DeviceRepairService.Diagnose(kind));
                if (kind == _kind) Show(dg);
            }
            catch (Exception ex) { _headline.Text = "Lecture impossible : " + ex.Message; }
            finally { _busy = false; SetButtons(true); }
        }

        void SetButtons(bool on)
        {
            _repair.Enabled = on;
            _refresh.Enabled = on;
            foreach (var b in _choices.Values) b.Enabled = on;
        }

        void Show(DeviceDiagnosis dg)
        {
            _findings.SuspendLayout();
            _devices.SuspendLayout();
            _findings.Controls.Clear();
            _devices.Controls.Clear();
            _headline.Text = dg.Ok ? DeviceRules.Label(dg.Kind) + " : tout fonctionne" : DeviceRules.Label(dg.Kind) + " : problème trouvé";
            _headline.ForeColor = dg.Ok ? Theme.Success : Theme.Warning;
            foreach (var f in dg.Findings)
                _findings.Controls.Add(Ui.Label("• " + f, Theme.Body, Theme.Text, true));

            var shown = dg.Devices.Where(d => dg.Kind != DeviceKind.Tout || !d.Working).ToList();
            if (shown.Count == 0) _devices.Controls.Add(Ui.Muted(dg.Kind == DeviceKind.Tout ? "Aucun périphérique en panne ni disparu." : "Aucun périphérique de cette famille détecté."));
            foreach (var d in shown)
            {
                var level = d.Working ? HealthLevel.Good : d.Missing || d.Problem == 28 ? HealthLevel.Bad : HealthLevel.Caution;
                var color = Ui.LevelColor(level);
                var head = Ui.Row(new Pill(d.Working ? "OK" : d.Missing ? "Disparu" : d.Problem == 22 ? "Désactivé" : "En panne", color, Pill.SoftOf(color)),
                    Ui.Label(d.Name, Theme.Bold));
                _devices.Controls.Add(head);
                var info = d.StateText + (d.DriverText.Length > 0 ? " · pilote " + d.DriverText : "") + (d.UsesWindowsDriver ? " (pilote de Windows)" : "");
                _devices.Controls.Add(Ui.Muted(info));
                if (d.RsolveChange != null)
                    _devices.Controls.Add(Ui.Muted("Rsolve a installé un pilote le " + d.RsolveChange.DateText + " (" + d.RsolveChange.VersionLine + ")."));
                if (d.Previous != null)
                {
                    var dev = d;
                    var back = new RButton((d.UsesWindowsDriver ? "Remettre le pilote du fabricant " : "Remettre la version d'avant ") + d.Previous.Version);
                    back.Click += async (s, e) => await RollBackAsync(dev);
                    _devices.Controls.Add(Ui.Row(back));
                }
            }
            _enable.Visible = dg.Devices.Any(d => d.Present && d.Problem == 22);
            _enable.Checked = dg.Kind != DeviceKind.Tout;
            _findings.ResumeLayout();
            _devices.ResumeLayout();
        }

        async Task RepairAsync()
        {
            if (_busy) return;
            var running = Operations.Current();
            if (running.Length > 0) { DarkMessageBox.Show(FindForm(), "Opération en cours : " + string.Join(", ", running) + ".", "Rsolve"); return; }
            _busy = true;
            SetButtons(false);
            _console.Clear();
            var kind = _kind;
            var opt = new RepairOptions { EnableDisabled = _enable.Visible && _enable.Checked, AllowOnline = _online.Checked, AllowRollback = _rollback.Checked };
            DeviceDiagnosis after = null;
            try
            {
                using (Operations.Begin("Réparation : " + DeviceRules.Label(kind)))
                    after = await Task.Run(() => DeviceRepairService.Repair(kind, opt, Log));
                InterventionLog.Add("Périphérique : " + DeviceRules.Label(kind), after.Ok ? HealthLevel.Good : HealthLevel.Caution,
                    after.Ok ? "Réparé, tout fonctionne." : "Réparation tentée, reste à voir : " + string.Join(" ", after.Findings.Take(2)));
            }
            catch (Exception ex) { Log("Erreur : " + ex.Message); }
            finally { _busy = false; SetButtons(true); }
            if (after != null)
            {
                Show(after);
                _more.Visible = !after.Ok;
            }
        }

        async Task RollBackAsync(DeviceState d)
        {
            if (_busy) return;
            if (!Dialogs.Confirm(FindForm(), "Remettre sur « " + d.Name + " » le pilote " + d.Previous.Text + " (encore présent sur le PC) ?\n\nUn point de restauration est créé avant."))
                return;
            _busy = true;
            SetButtons(false);
            _console.Clear();
            string err = null;
            try
            {
                using (Operations.Begin("Pilote d'avant"))
                    err = await Task.Run(() =>
                    {
                        Log(RsolvePilotes.Services.BackupService.CreateRestorePoint("Rsolve - avant retour au pilote d'avant").Message);
                        var e = DeviceRepairService.RollBack(d, Log);
                        DeviceRepairService.Rescan();
                        return e;
                    });
                Log(err == null ? "Fait." : "Pas fait : " + err);
                InterventionLog.Add("Pilotes", err == null ? HealthLevel.Good : HealthLevel.Caution,
                    "« " + d.Name + " » : " + (err == null ? "pilote d'avant remis (" + d.Previous.Text + ")." : "retour au pilote d'avant impossible (" + err + ")."));
            }
            finally { _busy = false; SetButtons(true); }
            await DiagnoseAsync();
        }
    }
}
