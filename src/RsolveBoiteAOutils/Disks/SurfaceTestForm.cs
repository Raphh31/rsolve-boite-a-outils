using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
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

        // État de chaque case : voir SurfaceRules.StateOf
        readonly byte[] _cells = new byte[Cells];
        readonly DiskInfo _disk;
        readonly SurfaceMap _map;
        readonly Label _stats = Ui.Label("", Theme.Body, Theme.Text, true);
        readonly RButton _start = new RButton("Lancer le test complet", true);
        readonly RButton _quick = new RButton("Test rapide (échantillon)");
        readonly RButton _stop = new RButton("Arrêter");
        readonly RButton _save = new RButton("Enregistrer le résultat");
        CancellationTokenSource _cts;
        long _read, _done, _total;
        int[] _counts = new int[6];
        double _worstMs;
        readonly Stopwatch _clock = new Stopwatch();
        bool _quickMode, _again, _closed;
        bool _running;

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
            mapCard.Controls.Add(new Legend());
            page.Add(mapCard);
            var statCard = new Card("Résultat");
            statCard.Controls.Add(_stats);
            page.Add(statCard);
            Controls.Add(page);

            _stop.Enabled = false;
            _save.Enabled = false;
            _start.Click += (s, e) => Start(false);
            _quick.Click += (s, e) => Start(true);
            _stop.Click += (s, e) => _cts?.Cancel();
            _save.Click += (s, e) => Save();
            FormClosing += (s, e) =>
            {
                if (_running && !Dialogs.Confirm(this, "Le test est en cours. L'arrêter et fermer ?")) { e.Cancel = true; return; }
                _closed = true;
                _cts?.Cancel();
            };
            UpdateStats();
        }

        void Start(bool quick)
        {
            _quickMode = quick;
            Array.Clear(_cells, 0, _cells.Length);
            _counts = new int[6];
            _read = _done = 0;
            _worstMs = 0;
            _again = false;
            _running = true;
            _start.Enabled = _quick.Enabled = _save.Enabled = false;
            _stop.Enabled = true;
            _cts = new CancellationTokenSource();
            var token = _cts.Token;
            var timer = new System.Windows.Forms.Timer { Interval = 300 };
            timer.Tick += (s, e) => { _map.Invalidate(); UpdateStats(); };
            timer.Start();
            _clock.Restart();

            // Déclaré comme opération : le PC ne se met pas en veille au milieu d'un test de plusieurs heures
            var operation = Operations.Begin("Test de surface : " + _disk.Title);
            Task.Run(() => Run(token)).ContinueWith(t =>
            {
                operation.Dispose();
                timer.Dispose();
                _clock.Stop();
                _running = false;
                var error = t.Exception?.GetBaseException().Message;
                var summary = Conclude(error);
                if (_closed || IsDisposed) return;
                _map.Invalidate();
                UpdateStats(summary);
                _start.Enabled = _quick.Enabled = _save.Enabled = true;
                _stop.Enabled = false;
            }, TaskScheduler.FromCurrentSynchronizationContext());
        }

        /// <summary>Conclusion du test, notée au rapport (même si la fenêtre a été fermée avant la fin).</summary>
        string Conclude(string error)
        {
            var (level, text) = SurfaceRules.Verdict(_counts, _done, _total, _quickMode);
            if (error != null) text = "Test interrompu : " + error + (_done > 0 ? "\n" + text : "");
            if (_done > 0)
                InterventionLog.Add("Test de surface", level, _disk.Title + " (" + (_quickMode ? "test rapide" : "test complet") + ") : " + text.Replace("\n", " "));
            return text;
        }

        void Run(CancellationToken token)
        {
            long size = _disk.Size;
            long blocks = size / Block;
            if (blocks <= 0) return;
            // Test rapide : environ 4 000 lectures réparties sur tout le disque
            long step = _quickMode ? Math.Max(1, blocks / 4000) : 1;
            _total = (blocks + step - 1) / step;

            // Blocs lents : relus à la fin. Un disque en bon état peut avoir répondu lentement parce que Windows s'en servait à ce moment-là.
            var slow = new List<(long block, byte state)>();
            var solid = new byte[Cells];   // état de chaque case sans compter les blocs à relire
            int CellOf(long b) => (int)Math.Min(Cells - 1, b * Cells / blocks);

            var buffer = Native.AllocAligned(Block);
            try
            {
                using (var h = Native.OpenRaw(_disk.Number, false))
                {
                    var sw = new Stopwatch();
                    bool Read(long b, out double ms)
                    {
                        sw.Restart();
                        bool ok = Native.SetFilePointerEx(h, b * Block, out _, 0) && Native.ReadFile(h, buffer, Block, out var got, IntPtr.Zero) && got == Block;
                        var error = ok ? 0 : Marshal.GetLastWin32Error();
                        ms = sw.Elapsed.TotalMilliseconds;
                        if (SurfaceRules.IsGone(error)) throw new IOException("le disque ne répond plus (débranché ?)");
                        return ok;
                    }

                    for (long b = 0; b < blocks; b += step)
                    {
                        if (token.IsCancellationRequested) return;
                        var ok = Read(b, out var ms);
                        // Deuxième essai, pour ne pas classer illisible un simple hoquet
                        if (!ok) { ok = Read(b, out var ms2); ms += ms2; }
                        var state = SurfaceRules.StateOf(ok, ms);
                        if (ok && ms > _worstMs) _worstMs = ms;

                        _counts[state]++;
                        _done++;
                        if (ok) _read += Block;
                        var cell = CellOf(b);
                        if ((state == 3 || state == 4) && slow.Count < 3000) slow.Add((b, state));
                        else if (state > solid[cell]) solid[cell] = state;
                        if (state > _cells[cell]) _cells[cell] = state;
                    }

                    _again = slow.Count > 0;
                    foreach (var group in slow.GroupBy(x => CellOf(x.block)))
                    {
                        var worst = solid[group.Key];
                        foreach (var (b, first) in group)
                        {
                            if (token.IsCancellationRequested) return;
                            var second = SurfaceRules.StateOf(Read(b, out var ms), ms);
                            // Lent une seule fois : ce n'est pas le disque. Illisible maintenant : c'est le pire des deux qui compte.
                            var state = second == 5 ? second : Math.Min(first, second);
                            _counts[first]--;
                            _counts[state]++;
                            if (state > worst) worst = state;
                        }
                        _cells[group.Key] = worst;
                    }
                }
            }
            finally
            {
                Native.FreeAligned(buffer);
            }
        }

        void UpdateStats(string summary = null)
        {
            var secs = Math.Max(0.001, _clock.Elapsed.TotalSeconds);
            var speed = _read / secs / 1_000_000;
            var pct = _total > 0 ? 100.0 * _done / _total : 0;
            var eta = _done > 0 && _total > _done ? TimeSpan.FromSeconds(secs / _done * (_total - _done)) : TimeSpan.Zero;
            var sb = new StringBuilder();
            sb.AppendLine((_quickMode ? "Test rapide" : "Test complet") + " : " + pct.ToString("0.0") + " %"
                          + (_again && summary == null ? "  ·  relecture des zones lentes" : eta > TimeSpan.Zero && summary == null ? "  ·  reste environ " + (eta.TotalHours >= 1 ? ((int)eta.TotalHours) + " h " : "") + eta.Minutes + " min" : ""));
            sb.AppendLine("Débit moyen : " + speed.ToString("0") + " Mo/s  ·  pire temps de réponse : " + _worstMs.ToString("0") + " ms");
            sb.AppendLine("Rapides : " + Fmt.Num(_counts[1]) + "  ·  corrects : " + Fmt.Num(_counts[2]) + "  ·  lents : " + Fmt.Num(_counts[3])
                          + "  ·  très lents : " + Fmt.Num(_counts[4]) + "  ·  illisibles : " + Fmt.Num(_counts[5]));
            if (summary != null)
            {
                sb.AppendLine();
                sb.Append(summary);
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

        /// <summary>Légende de la grille, avec les vraies couleurs.</summary>
        class Legend : FlowLayoutPanel
        {
            public Legend()
            {
                AutoSize = true;
                WrapContents = true;
                BackColor = Color.Transparent;
                Margin = new Padding(0, 6, 0, 0);
                var texts = new[] { "rapide (moins de 30 ms)", "correct (moins de 150 ms)", "lent (moins de 500 ms)", "très lent", "illisible" };
                for (int i = 0; i < texts.Length; i++)
                {
                    Controls.Add(new Panel { Size = new Size(11, 11), BackColor = SurfaceMap.Colors[i + 1], Margin = new Padding(0, 5, 6, 0) });
                    var l = Ui.Muted(texts[i]);
                    l.Margin = new Padding(0, 2, 16, 0);
                    Controls.Add(l);
                }
            }
        }

        /// <summary>Grille de petites cases : chaque case représente une portion du disque.</summary>
        class SurfaceMap : Control
        {
            readonly byte[] _cells;
            internal static readonly Color[] Colors =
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
