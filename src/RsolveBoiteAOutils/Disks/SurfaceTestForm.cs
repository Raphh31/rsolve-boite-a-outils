using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Rsolve.Core;
using Rsolve.UI;

namespace Rsolve.Disks
{
    /// <summary>
    /// Test de surface en LECTURE SEULE : lit tout le disque bloc par bloc et mesure le temps de réponse.
    /// Un bloc lent signale une zone fragile, un bloc illisible une zone abîmée. Rien n'est écrit.
    /// </summary>
    public class SurfaceTestForm : Form
    {
        const int Block = 1024 * 1024;   // 1 Mo par lecture
        const int Cells = 2400;

        // 0 = pas lu, 1 = rapide, 2 = correct, 3 = lent, 4 = très lent, 5 = illisible
        readonly byte[] _cells = new byte[Cells];
        readonly DiskInfo _disk;
        readonly SurfaceMap _map;
        readonly Label _stats = Ui.Label("", Theme.Body, Theme.Text, true);
        readonly Label _legend = Ui.Muted("");
        readonly RButton _start = new RButton("Lancer le test complet", true);
        readonly RButton _quick = new RButton("Test rapide (échantillon)");
        readonly RButton _stop = new RButton("Arrêter");
        readonly RButton _save = new RButton("Enregistrer le résultat");
        CancellationTokenSource _cts;
        long _read, _done, _total;
        int[] _counts = new int[6];
        double _worstMs;
        readonly Stopwatch _clock = new Stopwatch();
        bool _quickMode;
        string _summary = "";
        bool _logged;

        public SurfaceTestForm(DiskInfo d)
        {
            DarkWindows.Apply(this);
            _disk = d;
            Text = "Test de surface : " + d.Title;
            BackColor = Theme.Bg;
            ForeColor = Theme.Text;
            Font = Theme.Body;
            AutoScaleMode = AutoScaleMode.None;
            StartPosition = FormStartPosition.CenterParent;
            Size = Scaling.Window(980, 700);
            MinimumSize = Scaling.Window(760, 560);

            var page = new ScrollPage();
            page.Add(Ui.Label("Test de surface", Theme.H1));
            page.Add(Ui.Muted(d.Title + "  ·  " + d.SubTitle + "\nLecture seule : le test lit chaque zone du disque et mesure le temps de réponse. Rien n'est modifié. "
                              + "Un test complet dure de quelques minutes (SSD) à plusieurs heures (gros disque dur). Le PC reste utilisable mais ralenti."));
            page.Add(Ui.Row(_start, _quick, _stop, _save));
            _map = new SurfaceMap(_cells) { Height = 360, Anchor = AnchorStyles.Left | AnchorStyles.Right | AnchorStyles.Top };
            var mapCard = new Card();
            mapCard.Controls.Add(_map);
            mapCard.Controls.Add(_legend);
            page.Add(mapCard);
            var statCard = new Card("Résultat");
            statCard.Controls.Add(_stats);
            page.Add(statCard);
            Controls.Add(page);

            _legend.Text = "■ rapide (< 30 ms)   ■ correct (< 150 ms)   ■ lent (< 500 ms)   ■ très lent (> 500 ms)   ■ illisible";
            _stop.Enabled = false;
            _save.Enabled = false;
            _start.Click += (s, e) => Start(false);
            _quick.Click += (s, e) => Start(true);
            _stop.Click += (s, e) => _cts?.Cancel();
            _save.Click += (s, e) => Save();
            FormClosing += (s, e) => _cts?.Cancel();
            UpdateStats();
        }

        void Start(bool quick)
        {
            _logged = false;
            StartCore(quick);
        }

        void StartCore(bool quick)
        {
            _quickMode = quick;
            Array.Clear(_cells, 0, _cells.Length);
            _counts = new int[6];
            _read = _done = 0;
            _worstMs = 0;
            _start.Enabled = _quick.Enabled = _save.Enabled = false;
            _stop.Enabled = true;
            _cts = new CancellationTokenSource();
            var token = _cts.Token;
            var timer = new System.Windows.Forms.Timer { Interval = 300 };
            timer.Tick += (s, e) => { _map.Invalidate(); UpdateStats(); };
            timer.Start();
            _clock.Restart();

            Task.Run(() => Run(token)).ContinueWith(t =>
            {
                BeginInvoke(new Action(() =>
                {
                    timer.Stop();
                    _clock.Stop();
                    if (t.Exception != null) _summary = "Test interrompu : " + t.Exception.GetBaseException().Message;
                    _map.Invalidate();
                    UpdateStats(final: true);
                    _start.Enabled = _quick.Enabled = _save.Enabled = true;
                    _stop.Enabled = false;
                }));
            });
        }

        void Run(CancellationToken token)
        {
            long size = _disk.Size;
            long blocks = size / Block;
            if (blocks <= 0) return;
            // Test rapide : environ 4 000 lectures réparties sur tout le disque
            long step = _quickMode ? Math.Max(1, blocks / 4000) : 1;
            _total = (blocks + step - 1) / step;

            var buffer = Native.AllocAligned(Block);
            try
            {
                using (var h = Native.OpenRaw(_disk.Number, false))
                {
                    var sw = new Stopwatch();
                    for (long b = 0; b < blocks; b += step)
                    {
                        if (token.IsCancellationRequested) break;
                        byte state;
                        sw.Restart();
                        bool ok = Native.SetFilePointerEx(h, b * Block, out _, 0) && Native.ReadFile(h, buffer, Block, out var got, IntPtr.Zero) && got == Block;
                        if (!ok)
                        {
                            // Deuxième essai, pour ne pas classer illisible un simple hoquet
                            ok = Native.SetFilePointerEx(h, b * Block, out _, 0) && Native.ReadFile(h, buffer, Block, out got, IntPtr.Zero) && got == Block;
                        }
                        var ms = sw.Elapsed.TotalMilliseconds;
                        if (!ok) state = 5;
                        else if (ms < 30) state = 1;
                        else if (ms < 150) state = 2;
                        else if (ms < 500) state = 3;
                        else state = 4;
                        if (ok && ms > _worstMs) _worstMs = ms;

                        _counts[state]++;
                        _done++;
                        if (ok) _read += Block;
                        int cell = (int)(b * Cells / blocks);
                        if (cell >= Cells) cell = Cells - 1;
                        if (state > _cells[cell]) _cells[cell] = state;
                    }
                }
            }
            finally
            {
                Native.FreeAligned(buffer);
            }
        }

        void UpdateStats(bool final = false)
        {
            var secs = Math.Max(0.001, _clock.Elapsed.TotalSeconds);
            var speed = _read / secs / 1_000_000;
            var pct = _total > 0 ? 100.0 * _done / _total : 0;
            var eta = _done > 0 && _total > _done ? TimeSpan.FromSeconds(secs / _done * (_total - _done)) : TimeSpan.Zero;
            var sb = new StringBuilder();
            sb.AppendLine((_quickMode ? "Test rapide" : "Test complet") + " : " + pct.ToString("0.0") + " %"
                          + (eta > TimeSpan.Zero && !final ? "  ·  reste environ " + (eta.TotalHours >= 1 ? ((int)eta.TotalHours) + " h " : "") + eta.Minutes + " min" : ""));
            sb.AppendLine("Débit moyen : " + speed.ToString("0") + " Mo/s  ·  pire temps de réponse : " + _worstMs.ToString("0") + " ms");
            sb.AppendLine("Rapides : " + Fmt.Num(_counts[1]) + "  ·  corrects : " + Fmt.Num(_counts[2]) + "  ·  lents : " + Fmt.Num(_counts[3])
                          + "  ·  très lents : " + Fmt.Num(_counts[4]) + "  ·  illisibles : " + Fmt.Num(_counts[5]));
            if (final)
            {
                if (_counts[5] > 0)
                    _summary = "Des zones illisibles ont été trouvées : le disque est abîmé. Sauvegarde les données en priorité et prévois son remplacement.";
                else if (_counts[4] > 10 || _counts[3] > 200)
                    _summary = "Pas de zone illisible, mais beaucoup de zones lentes : le disque fatigue. Surveille-le et garde une sauvegarde à jour.";
                else if (_done > 0)
                    _summary = "Surface en bon état : aucune zone illisible.";
                sb.AppendLine();
                sb.Append(_summary);
                if (_done > 0 && !_logged)
                {
                    _logged = true;
                    InterventionLog.Add("Test de surface", _counts[5] > 0 ? HealthLevel.Bad : (_counts[4] > 10 || _counts[3] > 200) ? HealthLevel.Caution : HealthLevel.Good,
                        _disk.Title + " (" + (_quickMode ? "test rapide" : "test complet") + ", " + pct.ToString("0") + " % lu) : " + _summary);
                }
            }
            _stats.Text = sb.ToString();
        }

        void Save()
        {
            try
            {
                var file = Path.Combine(Env.DataDir("Rapports"), "Surface_" + Env.SafeFileName(_disk.Title) + "_" + DateTime.Now.ToString("yyyy-MM-dd_HH-mm") + ".png");
                using (var bmp = new Bitmap(Width, Height))
                {
                    DrawToBitmap(bmp, new Rectangle(0, 0, Width, Height));
                    bmp.Save(file, System.Drawing.Imaging.ImageFormat.Png);
                }
                Runner.Open(file);
            }
            catch (Exception ex) { DarkMessageBox.Show(this, "Enregistrement impossible : " + ex.Message, "Rsolve"); }
        }

        /// <summary>Grille de petites cases : chaque case représente une portion du disque.</summary>
        class SurfaceMap : Control
        {
            readonly byte[] _cells;
            static readonly Color[] Colors =
            {
                Theme.Surface2,
                Theme.Accent,
                Theme.Mix(Theme.Accent, Theme.Warning, 0.45),
                Theme.Warning,
                ColorTranslator.FromHtml("#F08A3C"),
                Theme.Danger,
            };

            public SurfaceMap(byte[] cells)
            {
                _cells = cells;
                SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            }

            protected override void OnPaint(PaintEventArgs e)
            {
                var g = e.Graphics;
                g.Clear(Parent?.BackColor ?? Theme.Surface);
                // Cases carrées qui remplissent la zone
                double area = (double)Width * Height / _cells.Length;
                int side = Math.Max(4, (int)Math.Floor(Math.Sqrt(area)));
                int cols = Math.Max(1, Width / side);
                var brushes = Colors.Select(c => new SolidBrush(c)).ToArray();
                try
                {
                    for (int i = 0; i < _cells.Length; i++)
                    {
                        int x = (i % cols) * side, y = (i / cols) * side;
                        if (y + side > Height) break;
                        g.FillRectangle(brushes[_cells[i]], x, y, side - 1, side - 1);
                    }
                }
                finally
                {
                    foreach (var b in brushes) b.Dispose();
                }
            }
        }
    }
}
