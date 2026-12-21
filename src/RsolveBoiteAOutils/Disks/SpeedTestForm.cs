using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Rsolve.Core;
using Rsolve.UI;

namespace Rsolve.Disks
{
    /// <summary>Fenêtre du test de vitesse.</summary>
    public class SpeedTestForm : Form
    {
        static readonly CultureInfo Fr = CultureInfo.GetCultureInfo("fr-FR");
        readonly DiskInfo _disk;
        readonly ComboBox _volume = Combo(160);
        readonly ComboBox _size = Combo(140);
        readonly ComboBox _duration = Combo(140);
        readonly RButton _start = new RButton("Lancer le test", true);
        readonly RButton _stop = new RButton("Arrêter");
        readonly RButton _copy = new RButton("Copier le résultat");
        readonly Label _status = Ui.Muted("");
        readonly Label _verdict = Ui.Label("", Theme.Body, Theme.Text, true);
        readonly DataGridView _grid = Ui.Grid();
        CancellationTokenSource _cts;
        List<SpeedLine> _lines;

        static readonly (string label, long bytes)[] Sizes = { ("256 Mo", 256L << 20), ("1 Go", 1L << 30), ("4 Go", 4L << 30) };
        static readonly (string label, int seconds)[] DurationsList = { ("3 s par test", 3), ("5 s par test", 5) };

        static ComboBox Combo(int width) => new DarkCombo
        {
            DropDownStyle = ComboBoxStyle.DropDownList,
            Width = width,
            BackColor = Theme.Surface2,
            ForeColor = Theme.Text,
            FlatStyle = FlatStyle.Flat,
            Font = Theme.Body,
        };

        public SpeedTestForm(DiskInfo d)
        {
            DarkWindows.Apply(this);
            _disk = d;
            Text = "Test de vitesse : " + d.Title;
            BackColor = Theme.Bg;
            ForeColor = Theme.Text;
            Font = Theme.Body;
            AutoScaleMode = AutoScaleMode.None;
            StartPosition = FormStartPosition.CenterParent;
            Size = Scaling.Window(860, 600);
            MinimumSize = Scaling.Window(700, 480);

            var page = new ScrollPage();
            page.Add(Ui.Label("Test de vitesse", Theme.H1));
            page.Add(Ui.Muted(d.Title + "  ·  " + d.SubTitle + "\nMesure le disque lui-même (sans le cache de Windows), sur un fichier temporaire caché qui est supprimé à la fin. " +
                              "Rien d'autre n'est touché. Les tests sont ceux de CrystalDiskMark."));

            foreach (var v in d.Volumes.Where(v => !string.IsNullOrEmpty(v.Letter)))
                _volume.Items.Add(v.Letter + "  (" + Fmt.Size(v.Free) + " libres)");
            if (_volume.Items.Count > 0) _volume.SelectedIndex = 0;
            foreach (var s in Sizes) _size.Items.Add(s.label);
            _size.SelectedIndex = d.IsRemovable || (d.Bus ?? "") == "USB" ? 0 : 1;
            foreach (var s in DurationsList) _duration.Items.Add(s.label);
            _duration.SelectedIndex = 1;

            page.Add(Ui.Row(Ui.Label("Lecteur", Theme.Body, Theme.Muted), _volume, Ui.Label("Taille", Theme.Body, Theme.Muted), _size, _duration));
            page.Add(Ui.Row(_start, _stop, _copy));
            page.Add(_status);

            _grid.Columns.Add("test", "Test");
            _grid.Columns.Add("read", "Lecture");
            _grid.Columns.Add("write", "Écriture");
            _grid.Columns.Add("iops", "Opérations/s (lect. / écr.)");
            _grid.Columns.Add("cdm", "Équivalent");
            _grid.Columns[0].FillWeight = 190;
            foreach (var t in SpeedTest.Tests) _grid.Rows.Add(t.name, "", "", "", t.shortName);
            Ui.Fill(_grid);
            var card = new Card("Résultat");
            card.Controls.Add(_grid);
            card.Controls.Add(_verdict);
            page.Add(card);
            Controls.Add(page);

            _stop.Enabled = false;
            _copy.Enabled = false;
            _start.Enabled = _volume.Items.Count > 0;
            if (_volume.Items.Count == 0) _status.Text = "Ce disque n'a pas de lecteur avec une lettre : impossible d'y créer le fichier de test.";
            _start.Click += async (s, e) => await StartAsync();
            _stop.Click += (s, e) => _cts?.Cancel();
            _copy.Click += (s, e) => Copy();
            FormClosing += (s, e) => _cts?.Cancel();
        }

        async Task StartAsync()
        {
            var vol = _disk.Volumes.Where(v => !string.IsNullOrEmpty(v.Letter)).ElementAt(_volume.SelectedIndex);
            var size = Sizes[_size.SelectedIndex].bytes;
            var seconds = DurationsList[_duration.SelectedIndex].seconds;
            if (vol.Free < size + (512L << 20))
            {
                _status.Text = "Pas assez de place libre sur " + vol.Letter + " (il faut " + Fmt.Size(size + (512L << 20)) + ").";
                return;
            }
            _cts = new CancellationTokenSource();
            _start.Enabled = false;
            _stop.Enabled = true;
            _copy.Enabled = false;
            _verdict.Text = "";
            for (int i = 0; i < _grid.Rows.Count; i++) { _grid.Rows[i].Cells[1].Value = ""; _grid.Rows[i].Cells[2].Value = ""; _grid.Rows[i].Cells[3].Value = ""; }
            var token = _cts.Token;
            try
            {
                _lines = await Task.Run(() => SpeedTest.Run(vol.Letter, size, seconds,
                    (text, p) => BeginInvoke((Action)(() => _status.Text = text)),
                    line => BeginInvoke((Action)(() => ShowLine(line))), token));
                var (level, text) = SpeedTest.Verdict(_disk, _lines);
                _verdict.Text = text;
                InterventionLog.Add("Test de vitesse", level, _disk.Title + " : " + MB(_lines[0].ReadMBps) + " en lecture, " + MB(_lines[0].WriteMBps) + " en écriture (séquentiel). " + text);
                _verdict.ForeColor = Ui.LevelColor(level) == Theme.Muted ? Theme.Text : Ui.LevelColor(level);
                _status.Text = "Test terminé, fichier temporaire supprimé.";
                _copy.Enabled = true;
            }
            catch (OperationCanceledException)
            {
                _status.Text = "Test arrêté, fichier temporaire supprimé.";
            }
            catch (Exception ex)
            {
                _status.Text = "Test impossible : " + ex.Message;
            }
            finally
            {
                _start.Enabled = true;
                _stop.Enabled = false;
            }
        }

        static string MB(double v) => double.IsNaN(v) ? "" : v.ToString(v >= 100 ? "0" : "0.0", Fr) + " Mo/s";

        void ShowLine(SpeedLine l)
        {
            var i = Array.FindIndex(SpeedTest.Tests, t => t.shortName == l.Short);
            if (i < 0 || i >= _grid.Rows.Count) return;
            _grid.Rows[i].Cells[1].Value = MB(l.ReadMBps);
            _grid.Rows[i].Cells[2].Value = MB(l.WriteMBps);
            _grid.Rows[i].Cells[3].Value = l.ReadIops.ToString("#,0", Fr) + (double.IsNaN(l.WriteMBps) ? "" : " / " + l.WriteIops.ToString("#,0", Fr));
        }

        void Copy()
        {
            if (_lines == null) return;
            var sb = new StringBuilder();
            sb.AppendLine("Test de vitesse Rsolve : " + _disk.Title + " (" + _disk.SubTitle + ")");
            foreach (var l in _lines)
                sb.AppendLine(l.Short.PadRight(10) + "  lecture " + MB(l.ReadMBps).PadLeft(12) + "   écriture " + MB(l.WriteMBps).PadLeft(12));
            sb.AppendLine(_verdict.Text);
            try { Clipboard.SetText(sb.ToString()); _status.Text = "Résultat copié."; } catch { }
        }
    }
}
