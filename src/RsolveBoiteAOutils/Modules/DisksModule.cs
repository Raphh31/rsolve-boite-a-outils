using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;
using Rsolve.Core;
using Rsolve.Disks;
using Rsolve.UI;

namespace Rsolve.Modules
{
    /// <summary>Santé des disques façon Hard Disk Sentinel / CrystalDiskInfo.</summary>
    public class DisksModule : ModuleView
    {
        readonly FlowLayoutPanel _list = new FlowLayoutPanel();
        readonly ScrollPage _detail = new ScrollPage();
        readonly Label _status = Ui.Muted("Analyse des disques…");
        readonly RButton _refresh = new RButton("Actualiser");
        readonly RButton _report = new RButton("Exporter le rapport", true);
        List<DiskInfo> _disks = new List<DiskInfo>();
        DiskInfo _selected;

        public override string Title => "Disques";

        public DisksModule()
        {
            var left = new Panel { Dock = DockStyle.Left, Width = 300, BackColor = Theme.Bg, Padding = new Padding(16, 16, 8, 16) };
            var head = new VStack { Dock = DockStyle.Top, BackColor = Theme.Bg };
            head.Controls.Add(Ui.Label("Disques", Theme.H1));
            head.Controls.Add(_status);
            head.Controls.Add(Ui.Row(_refresh, _report));

            _list.Dock = DockStyle.Fill;
            _list.FlowDirection = FlowDirection.TopDown;
            _list.WrapContents = false;
            _list.AutoScroll = true;
            _list.BackColor = Theme.Bg;

            left.Controls.Add(_list);
            left.Controls.Add(head);

            Controls.Add(_detail);
            Controls.Add(left);

            _refresh.Click += async (s, e) => await LoadAsync();
            _report.Click += (s, e) => ExportReport();
            _report.Enabled = false;
        }

        public override async void OnFirstShow() => await LoadAsync();

        async Task LoadAsync()
        {
            _refresh.Enabled = false;
            _report.Enabled = false;
            _status.Text = "Lecture des données SMART…";
            Ui.Empty(_list);
            _detail.Clear();
            try
            {
                _disks = await Task.Run(() => DiskScanner.Scan(null));
            }
            catch (Exception ex)
            {
                _status.Text = "Lecture impossible : " + ex.Message;
                _refresh.Enabled = true;
                return;
            }

            var bad = _disks.Count(d => d.Level == HealthLevel.Bad);
            var caution = _disks.Count(d => d.Level == HealthLevel.Caution);
            var unknown = _disks.Count(d => d.Level == HealthLevel.Unknown);
            _status.Text = _disks.Count + " disque(s)" +
                           (bad > 0 ? " · " + bad + " en mauvais état" : "") +
                           (caution > 0 ? " · " + caution + " à surveiller" : "") +
                           (unknown > 0 ? " · " + unknown + " à la santé inconnue" : "") +
                           (bad == 0 && caution == 0 && unknown == 0 ? " · tout va bien" : "");

            foreach (var d in _disks)
            {
                var tile = new DiskTile(d) { Width = 268 };
                tile.Click += (s, e) => Show(d);
                foreach (Control c in tile.Controls) { c.Click += (s, e) => Show(d); c.Cursor = Cursors.Hand; }
                _list.Controls.Add(tile);
            }
            _refresh.Enabled = true;
            _report.Enabled = _disks.Count > 0;
            if (_disks.Count > 0) Show(_disks[0]);
        }

        void Show(DiskInfo d)
        {
            _selected = d;
            foreach (DiskTile t in _list.Controls) t.Selected = t.Disk == d;

            _detail.SuspendLayout();
            _detail.Clear();
            var color = Ui.LevelColor(d.Level);

            // En-tête : jauge + identité + chiffres clés
            var header = new Card();
            var top = new TableLayoutPanel { ColumnCount = 2, AutoSize = true, BackColor = Color.Transparent, Margin = new Padding(0) };
            top.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, Scaling.Px(160)));
            top.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            var gauge = new HealthGauge { Size = new Size(140, 140), Margin = new Padding(0, 4, 16, 4) };
            gauge.Set(d.Health, d.LevelText, color, d.Level == HealthLevel.Unknown && !d.HasSmart);
            top.Controls.Add(gauge, 0, 0);

            var id = new VStack { BackColor = Theme.Surface, Margin = new Padding(0), Dock = DockStyle.Fill };
            id.Controls.Add(Ui.Label(d.Title, Theme.H1));
            id.Controls.Add(Ui.Muted(d.SubTitle + "  ·  disque n° " + d.Number));
            id.Controls.Add(Ui.Muted("N° de série " + (string.IsNullOrEmpty(d.Serial) ? "?" : d.Serial) + "  ·  firmware " + (string.IsNullOrEmpty(d.Firmware) ? "?" : d.Firmware)
                                     + (string.IsNullOrEmpty(d.WindowsHealth) ? "" : "  ·  avis de Windows : " + d.WindowsHealth)));
            var metrics = new FlowLayoutPanel { AutoSize = true, BackColor = Color.Transparent, Margin = new Padding(0, 8, 0, 0), WrapContents = true };
            metrics.Controls.Add(Metric("Température", d.TemperatureC.HasValue ? d.TemperatureC + " °C" + (d.TemperatureMaxC.HasValue ? " (max " + d.TemperatureMaxC + ")" : "") : "?",
                d.TemperatureC >= (d.IsHdd ? 55 : 70) ? Theme.Warning : Theme.Text));
            metrics.Controls.Add(Metric("Utilisation", d.PowerOnHours.HasValue ? Fmt.Hours(d.PowerOnHours.Value) : "?"));
            metrics.Controls.Add(Metric("Allumages", d.PowerCycles.HasValue ? Fmt.Num(d.PowerCycles.Value) : "?"));
            if (d.IsSsd)
            {
                metrics.Controls.Add(Metric("Durée de vie restante", d.LifeLeft.HasValue ? d.LifeLeft + " %" : "?",
                    d.LifeLeft <= 30 ? Theme.Warning : Theme.Text));
                metrics.Controls.Add(Metric("Données écrites", d.BytesWritten.HasValue ? Fmt.Size(d.BytesWritten.Value) : "?"));
            }
            else
            {
                metrics.Controls.Add(Metric("Secteurs réalloués", d.Reallocated.HasValue ? Fmt.Num(d.Reallocated.Value) : "?",
                    d.Reallocated > 0 ? Theme.Warning : Theme.Text));
                metrics.Controls.Add(Metric("Secteurs instables", d.Pending.HasValue ? Fmt.Num(d.Pending.Value) : "?",
                    d.Pending > 0 ? Theme.Danger : Theme.Text));
            }
            id.Controls.Add(metrics);
            top.Controls.Add(id, 1, 0);
            header.Controls.Add(top);
            var surface = new RButton("Test de surface (lecture seule)");
            surface.Click += (s, e) => { using (var f = new SurfaceTestForm(d)) f.ShowDialog(FindForm()); };
            var speed = new RButton("Test de vitesse");
            speed.Enabled = d.Volumes.Any(v => !string.IsNullOrEmpty(v.Letter));
            speed.Click += (s, e) => { using (var f = new SpeedTestForm(d)) f.ShowDialog(FindForm()); };
            header.Controls.Add(Ui.Row(surface, speed));
            _detail.Add(header);

            // Diagnostic en clair
            var diag = new Card("Diagnostic");
            if (d.Problems.Count == 0 && d.Level != HealthLevel.Unknown)
                diag.Controls.Add(Ui.Label("Aucun problème détecté.", Theme.Body, Theme.Success));
            if (d.Trend.Length > 0 && !d.Problems.Any(p => p.Contains(d.Trend))) diag.Controls.Add(Ui.Label("•  " + d.Trend, Theme.Body, Theme.Muted, true));
            foreach (var p in d.Problems)
                diag.Controls.Add(Ui.Label("•  " + p, Theme.Body, d.Level == HealthLevel.Bad ? Theme.Danger : Theme.Warning, true));
            foreach (var a in d.Advice)
                diag.Controls.Add(Ui.Label("→  " + a, Theme.Body, Theme.Text, true));
            _detail.Add(diag);

            // Partitions et remplissage
            if (d.Volumes.Count > 0)
            {
                var vols = new Card("Partitions", "Lettres de lecteur présentes sur ce disque et leur remplissage.");
                foreach (var v in d.Volumes)
                {
                    var name = v.Letter + (string.IsNullOrEmpty(v.Label) ? "" : "  " + v.Label) + "  ·  " + v.FileSystem;
                    vols.Controls.Add(Ui.Label(name, Theme.Bold));
                    var bar = new FillBar { Height = 8, Margin = new Padding(0, 2, 0, 2) };
                    bar.Set(v.UsedRatio, v.UsedRatio > 0.9 ? Theme.Danger : v.UsedRatio > 0.8 ? Theme.Warning : Theme.Accent);
                    vols.Controls.Add(bar);
                    vols.Controls.Add(Ui.Muted(Fmt.Size(v.Size - v.Free) + " utilisés sur " + Fmt.Size(v.Size) + " · " + Fmt.Size(v.Free) + " libres"));
                }
                _detail.Add(vols);
            }

            // Données brutes
            if (d.Nvme != null) _detail.Add(NvmeCard(d.Nvme));
            if (d.Attributes != null) _detail.Add(SmartCard(d.Attributes));
            if (!d.HasSmart)
                _detail.Add(new Card("Données SMART", d.SmartError ?? "Non disponibles pour ce disque."));

            _detail.ResumeLayout();
            _detail.Body.PerformLayout();
        }

        static Control Metric(string label, string value, Color? color = null)
        {
            var box = new VStack { BackColor = Theme.Surface2, Padding = new Padding(10, 6, 10, 6), Margin = new Padding(0, 0, 8, 8), Width = 150, AutoHeight = true };
            box.Controls.Add(Ui.Label(label, Theme.Small, Theme.Muted));
            box.Controls.Add(Ui.Label(value, Theme.Bold, color ?? Theme.Text));
            return box;
        }

        static Card NvmeCard(NvmeHealth n)
        {
            var c = new Card("Journal de santé NVMe", "Valeurs transmises directement par le SSD.");
            c.Controls.Add(Ui.KeyValues(new[]
            {
                KV("Avertissement critique", n.CriticalWarning == 0 ? "Aucun" : "0x" + n.CriticalWarning.ToString("X2")),
                KV("Température", n.TemperatureC + " °C"),
                KV("Réserve disponible", n.AvailableSpare + " % (seuil " + n.SpareThreshold + " %)"),
                KV("Usure", n.PercentageUsed + " %"),
                KV("Données lues", Fmt.Size(n.BytesRead)),
                KV("Données écrites", Fmt.Size(n.BytesWritten)),
                KV("Heures d'utilisation", Fmt.Num((long)n.PowerOnHours)),
                KV("Allumages", Fmt.Num((long)n.PowerCycles)),
                KV("Coupures de courant brutales", Fmt.Num((long)n.UnsafeShutdowns)),
                KV("Erreurs d'intégrité", Fmt.Num((long)n.MediaErrors)),
                KV("Entrées du journal d'erreurs", Fmt.Num((long)n.ErrorLogEntries)),
                KV("Temps en température d'alerte", Fmt.Num(n.WarningTempMinutes) + " min"),
                KV("Temps en température critique", Fmt.Num(n.CriticalTempMinutes) + " min"),
            }));
            return c;
        }

        static KeyValuePair<string, string> KV(string k, string v) => new KeyValuePair<string, string>(k, v);

        static Card SmartCard(List<SmartAttribute> attrs)
        {
            var c = new Card("Attributs SMART", "Actuel, Pire et Seuil sont des notes du fabricant (plus c'est haut, mieux c'est). La valeur brute est le compteur réel.");
            var g = Ui.Grid();
            g.Columns.Add("id", "ID");
            g.Columns.Add("name", "Attribut");
            g.Columns.Add("cur", "Actuel");
            g.Columns.Add("worst", "Pire");
            g.Columns.Add("thr", "Seuil");
            g.Columns.Add("raw", "Valeur brute");
            g.Columns[0].FillWeight = 30;
            g.Columns[1].FillWeight = 220;
            g.Columns[2].FillWeight = 50;
            g.Columns[3].FillWeight = 50;
            g.Columns[4].FillWeight = 50;
            g.Columns[5].FillWeight = 110;
            foreach (var a in attrs)
            {
                var i = g.Rows.Add(a.IdHex, a.Name, a.Current, a.Worst, a.Threshold, Fmt.Num(a.Raw));
                if (a.BelowThreshold) g.Rows[i].DefaultCellStyle.ForeColor = Theme.Danger;
                else if (a.IsCritical && a.Raw > 0) g.Rows[i].DefaultCellStyle.ForeColor = Theme.Warning;
            }
            Ui.Fill(g, 60);
            c.Controls.Add(g);
            return c;
        }

        void ExportReport()
        {
            try
            {
                var file = DiskReport.Export(_disks);
                Runner.Open(file);
            }
            catch (Exception ex)
            {
                DarkMessageBox.Show("Rapport impossible : " + ex.Message, "Rsolve", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }

        /// <summary>Tuile d'un disque dans la liste de gauche.</summary>
        class DiskTile : Card
        {
            public readonly DiskInfo Disk;
            bool _selected;

            public DiskTile(DiskInfo d)
            {
                Disk = d;
                Cursor = Cursors.Hand;
                Margin = new Padding(0, 0, 0, 8);
                Padding = new Padding(12, 10, 12, 10);
                var color = Ui.LevelColor(d.Level);
                Controls.Add(Ui.Label(d.Title, Theme.Bold));
                Controls.Add(Ui.Muted(d.SubTitle));
                var health = d.Level == HealthLevel.Unknown && !d.HasSmart ? "Santé inconnue" : d.Health + " %  ·  " + d.LevelText;
                Controls.Add(new Pill(health, color, Pill.SoftOf(color)) { Margin = new Padding(0, 4, 0, 0) });
            }

            public bool Selected
            {
                get => _selected;
                set { _selected = value; BorderColor = value ? Theme.Accent : Theme.Line; BackColor = value ? Theme.Surface2 : Theme.Surface; Invalidate(true); }
            }
        }
    }
}
